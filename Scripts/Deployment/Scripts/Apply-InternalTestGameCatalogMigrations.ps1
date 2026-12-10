<#
.SYNOPSIS
Applies only the two reviewed game-catalog migrations for internal testing.

.DESCRIPTION
This Windows PowerShell 5.1-compatible script does not configure PostgreSQL,
restart services, install GamingCafeServer, or rebuild any artifact. It uses
the immutable SQL files from GamingCafe-Production-20261209-111621 and aborts
unless the database's only pending compiled migrations are exactly:

  20261209100000_ApprovedGameLaunchCatalog
  20261209110000_GameCatalogArtwork

Before an operational change it verifies gcms_app access, confirms there are
no created/active/paused sessions, validates any existing protected archive,
creates a new verified protected backup, restores that backup to a new
isolated database, rehearses both exact SQL files there, and compares
privacy-preserving data fingerprints. Passwords are prompted locally and are
only placed in the child-process environment for the duration of each
PostgreSQL command; they are never written to output or command arguments.

This script intentionally preserves the existing PostgreSQL transport policy.
It neither changes TLS settings nor supplies a TLS bypass.
#>
[CmdletBinding()]
param(
    [string]$ReleaseRoot,
    [string]$DatabaseName = 'gamingcafe_gcms',
    [string]$DatabaseHost = 'localhost',
    [ValidateRange(1,65535)][int]$DatabasePort = 5432,
    [string]$ApplicationDbUser = 'gcms_app',
    [string]$MaintenanceDbUser = 'postgres',
    [string]$PostgresBinDirectory = 'C:\Program Files\PostgreSQL\18\bin',
    [string]$BackupDirectory = 'C:\ProgramData\GamingCafe\Backups'
)

Set-StrictMode -Version Latest
$ErrorActionPreference = 'Stop'

$script:ApprovedMigrationIds = @(
    '20261209100000_ApprovedGameLaunchCatalog',
    '20261209110000_GameCatalogArtwork'
)

function Write-Step {
    param([Parameter(Mandatory=$true)][string]$Message)
    Write-Host "`n== $Message ==" -ForegroundColor Cyan
}

function Confirm-Exact {
    param([Parameter(Mandatory=$true)][string]$Phrase, [Parameter(Mandatory=$true)][string]$Prompt)
    $response = Read-Host "$Prompt Type exactly: $Phrase"
    if ($response -cne $Phrase) { throw "Confirmation was not received; required phrase: $Phrase" }
}

function Convert-SecureStringToPlainText {
    param([Parameter(Mandatory=$true)][Security.SecureString]$SecureValue)
    $bstr = [Runtime.InteropServices.Marshal]::SecureStringToBSTR($SecureValue)
    try { return [Runtime.InteropServices.Marshal]::PtrToStringBSTR($bstr) }
    finally { [Runtime.InteropServices.Marshal]::ZeroFreeBSTR($bstr) }
}

function Get-LocalPassword {
    param([Parameter(Mandatory=$true)][string]$UserName, [Parameter(Mandatory=$true)][string]$Purpose)
    $secure = Read-Host "Enter PostgreSQL password for '$UserName' ($Purpose)" -AsSecureString
    $plain = Convert-SecureStringToPlainText -SecureValue $secure
    if ([string]::IsNullOrWhiteSpace($plain)) { throw "A non-empty password is required for '$UserName'." }
    return $plain
}

function ConvertTo-WindowsArgumentString {
    param([Parameter(Mandatory=$true)][AllowEmptyCollection()][string[]]$Arguments)
    $quoted = foreach ($arg in $Arguments) {
        if ($null -eq $arg -or $arg.Length -eq 0) {
            '""'
            continue
        }
        if ($arg -notmatch '[\s"]') {
            $arg
            continue
        }
        $sb = New-Object System.Text.StringBuilder
        [void]$sb.Append('"')
        $backslashCount = 0
        foreach ($ch in $arg.ToCharArray()) {
            if ($ch -eq '\') {
                $backslashCount++
            }
            elseif ($ch -eq '"') {
                if ($backslashCount -gt 0) {
                    [void]$sb.Append('\', $backslashCount * 2)
                    $backslashCount = 0
                }
                [void]$sb.Append('\"')
            }
            else {
                if ($backslashCount -gt 0) {
                    [void]$sb.Append('\', $backslashCount)
                    $backslashCount = 0
                }
                [void]$sb.Append($ch)
            }
        }
        if ($backslashCount -gt 0) {
            [void]$sb.Append('\', $backslashCount * 2)
        }
        [void]$sb.Append('"')
        $sb.ToString()
    }
    return ($quoted -join ' ')
}

function Invoke-ProcessTool {
    param(
        [Parameter(Mandatory=$true)][string]$Executable,
        [Parameter(Mandatory=$true)][AllowEmptyCollection()][string[]]$Arguments,
        [Parameter(Mandatory=$true)][string]$FailureMessage,
        [string]$StandardInput = $null,
        [hashtable]$EnvironmentVariables = $null
    )
    $utf8NoBom = New-Object System.Text.UTF8Encoding($false)
    $psi = New-Object System.Diagnostics.ProcessStartInfo
    $psi.FileName = $Executable
    $psi.Arguments = ConvertTo-WindowsArgumentString -Arguments $Arguments
    $psi.UseShellExecute = $false
    $psi.CreateNoWindow = $true
    $psi.RedirectStandardOutput = $true
    $psi.RedirectStandardError = $true
    $psi.StandardOutputEncoding = $utf8NoBom
    $psi.StandardErrorEncoding = $utf8NoBom
    if ($null -ne $StandardInput) {
        $psi.RedirectStandardInput = $true
    }
    if ($null -ne $EnvironmentVariables) {
        foreach ($entry in $EnvironmentVariables.GetEnumerator()) {
            $psi.EnvironmentVariables[[string]$entry.Key] = [string]$entry.Value
        }
    }

    $process = New-Object System.Diagnostics.Process
    $process.StartInfo = $psi
    try {
        [void]$process.Start()
        $stdoutTask = $process.StandardOutput.ReadToEndAsync()
        $stderrTask = $process.StandardError.ReadToEndAsync()
        if ($null -ne $StandardInput) {
            $writer = New-Object System.IO.StreamWriter($process.StandardInput.BaseStream, $utf8NoBom)
            $writer.Write($StandardInput)
            $writer.Dispose()
        }
        $process.WaitForExit()
        $stdout = $stdoutTask.GetAwaiter().GetResult()
        $stderr = $stderrTask.GetAwaiter().GetResult()
        $exitCode = $process.ExitCode
        if ($exitCode -ne 0) {
            $detail = @($stderr, $stdout) | ForEach-Object { ([string]$_).Trim() } | Where-Object { $_.Length -gt 0 }
            throw "$FailureMessage (exit code $exitCode). $($detail -join ' | ')"
        }
        return @($stdout -split "\r?\n" | ForEach-Object { $_.Trim() } | Where-Object { $_.Length -gt 0 })
    }
    finally {
        $process.Dispose()
    }
}

function Invoke-PostgresTool {
    param(
        [Parameter(Mandatory=$true)][string]$Executable,
        [Parameter(Mandatory=$true)][string[]]$Arguments,
        [Parameter(Mandatory=$true)][string]$Password,
        [Parameter(Mandatory=$true)][string]$FailureMessage,
        [string]$StandardInput = $null
    )
    return @(Invoke-ProcessTool -Executable $Executable -Arguments $Arguments -FailureMessage $FailureMessage -StandardInput $StandardInput -EnvironmentVariables @{ PGPASSWORD = $Password })
}

function Invoke-PsqlQuery {
    param(
        [Parameter(Mandatory=$true)][string]$PsqlPath,
        [Parameter(Mandatory=$true)][string]$TargetDatabase,
        [Parameter(Mandatory=$true)][string]$UserName,
        [Parameter(Mandatory=$true)][string]$Password,
        [Parameter(Mandatory=$true)][string]$Sql
    )
    return @(Invoke-PostgresTool -Executable $PsqlPath -Password $Password -FailureMessage "PostgreSQL query failed for '$TargetDatabase'" -StandardInput $Sql -Arguments @(
        '-X','-w','-A','-t','-q','-v','ON_ERROR_STOP=1','-P','pager=off','-h',$DatabaseHost,'-p',([string]$DatabasePort),'-U',$UserName,'-d',$TargetDatabase
    ))
}

function Get-PsqlScalar {
    <#
    Requires exactly one non-empty stdout record from a read-only scalar query.
    This prevents a psql notice, stderr record, trailing blank line, or an
    accidental multi-row result from being silently mistaken for authorization.
    #>
    param(
        [Parameter(Mandatory=$true)][string]$PsqlPath,
        [Parameter(Mandatory=$true)][string]$TargetDatabase,
        [Parameter(Mandatory=$true)][string]$UserName,
        [Parameter(Mandatory=$true)][string]$Password,
        [Parameter(Mandatory=$true)][string]$Sql,
        [Parameter(Mandatory=$true)][string]$Purpose
    )
    $records = @(Invoke-PsqlQuery -PsqlPath $PsqlPath -TargetDatabase $TargetDatabase -UserName $UserName -Password $Password -Sql $Sql |
        ForEach-Object { ([string]$_).Trim() } |
        Where-Object { $_.Length -gt 0 })
    if ($records.Count -ne 1) { throw "Expected exactly one PostgreSQL scalar record for $Purpose; received $($records.Count)." }
    return [string]$records[0]
}

function Invoke-PsqlFile {
    param(
        [Parameter(Mandatory=$true)][string]$PsqlPath,
        [Parameter(Mandatory=$true)][string]$TargetDatabase,
        [Parameter(Mandatory=$true)][string]$UserName,
        [Parameter(Mandatory=$true)][string]$Password,
        [Parameter(Mandatory=$true)][string]$SqlFile
    )
    Invoke-PostgresTool -Executable $PsqlPath -Password $Password -FailureMessage "Migration SQL failed for '$TargetDatabase'" -Arguments @(
        '-X','-w','-q','-v','ON_ERROR_STOP=1','-P','pager=off','-h',$DatabaseHost,'-p',([string]$DatabasePort),'-U',$UserName,'-d',$TargetDatabase,'-f',$SqlFile
    ) | Out-Null
}

function Test-ReleaseFileHash {
    param([Parameter(Mandatory=$true)][string]$Root, [Parameter(Mandatory=$true)][string]$RelativePath)
    $manifest = Join-Path $Root 'SHA256SUMS.txt'
    if (-not (Test-Path -LiteralPath $manifest -PathType Leaf)) { throw "Release hash manifest is missing: $manifest" }
    $manifestRelativePath = $RelativePath.Replace('\','/')
    $entry = @(Get-Content -LiteralPath $manifest | Where-Object {
        $tokens = $_.Trim() -split '\s+', 2
        $tokens.Count -eq 2 -and $tokens[1].Trim().TrimStart('*') -eq $manifestRelativePath
    })
    if ($entry.Count -ne 1) { throw "Release hash manifest has no unique entry for '$RelativePath'." }
    $parts = $entry[0].Trim() -split '\s+', 2
    $file = Join-Path $Root $RelativePath
    if (-not (Test-Path -LiteralPath $file -PathType Leaf)) { throw "Release file is missing: $file" }
    if ((Get-FileHash -LiteralPath $file -Algorithm SHA256).Hash -cne $parts[0].Trim().ToUpperInvariant()) { throw "Release hash mismatch: $RelativePath" }
}

function Get-CompiledMigrationIds {
    param([Parameter(Mandatory=$true)][string]$ProjectRoot)
    $apiProject = Join-Path $ProjectRoot 'Backend\GamingCafe.Api.csproj'
    if (-not (Test-Path -LiteralPath $apiProject -PathType Leaf)) { throw "Backend project is missing: $apiProject" }
    # --no-connect uses this deliberately non-routable design-time value and never opens it.
    $stdoutLines = @(Invoke-ProcessTool -Executable 'dotnet' -FailureMessage 'Could not enumerate compiled EF migrations without building' -EnvironmentVariables @{
        GAMINGCAFE_MIGRATIONS_CONNECTION = 'Host=127.0.0.1;Port=1;Database=design_time_only;Username=design_time_only;Password=not-a-real-password'
    } -Arguments @(
        'ef','migrations','list','--no-build','--no-connect','--json','--project',$apiProject,'--startup-project',$apiProject,'--framework','net10.0','--configuration','Debug','--no-color'
    ))
    $rawJson = $stdoutLines -join [Environment]::NewLine
    $startIndex = $rawJson.IndexOf('[')
    $endIndex = $rawJson.LastIndexOf(']')
    if ($startIndex -lt 0 -or $endIndex -lt $startIndex) { throw "Unexpected non-JSON output from dotnet ef migrations list." }
    $parsedJson = $rawJson.Substring($startIndex, ($endIndex - $startIndex) + 1) | ConvertFrom-Json
    $ids = @($parsedJson | ForEach-Object { [string]$_.id } | Where-Object { $_ })
    if ($ids.Count -eq 0) { throw 'The compiled EF migration list is empty.' }
    return $ids
}

function Get-DataSnapshot {
    param([string]$PsqlPath, [string]$TargetDatabase, [string]$UserName, [string]$Password)
    # Full fingerprints cover established business data. The catalog tables
    # touched by these migrations use a stable primary-key identity fingerprint
    # because adding nullable columns must not itself appear as an application-data change.
    $fullTables = @('customers','devices','gaming_sessions','session_invoices','session_payments','session_rates','roles','permissions')
    $statements = New-Object 'System.Collections.Generic.List[string]'
    foreach ($table in $fullTables) {
        [void]$statements.Add("SELECT '$table|full|' || count(*) || '|' || COALESCE(md5(string_agg(md5(row_to_json(t)::text), '' ORDER BY id::text)), 'empty') FROM $table t;")
    }
    [void]$statements.Add("SELECT 'games|identity|' || count(*) || '|' || COALESCE(md5(string_agg(id::text, '' ORDER BY id::text)), 'empty') FROM games t;")
    [void]$statements.Add("SELECT 'game_devices|identity|' || count(*) || '|' || COALESCE(md5(string_agg(game_id::text || ':' || device_id::text, '' ORDER BY game_id::text, device_id::text)), 'empty') FROM game_devices t;")
    [void]$statements.Add("SELECT 'device_commands|identity|' || count(*) || '|' || COALESCE(md5(string_agg(id::text, '' ORDER BY id::text)), 'empty') FROM device_commands t;")
    [void]$statements.Add("SELECT 'gaming_sessions|state|' || session_status || '|' || count(*) FROM gaming_sessions GROUP BY session_status ORDER BY session_status;")
    return @(Invoke-PsqlQuery -PsqlPath $PsqlPath -TargetDatabase $TargetDatabase -UserName $UserName -Password $Password -Sql ($statements.ToArray() -join [Environment]::NewLine) | Sort-Object)
}

function Assert-SnapshotMatches {
    param(
        [Parameter(Mandatory=$true)][AllowEmptyCollection()][string[]]$Expected,
        [Parameter(Mandatory=$true)][AllowEmptyCollection()][string[]]$Actual,
        [Parameter(Mandatory=$true)][string]$Stage
    )
    $difference = Compare-Object -ReferenceObject @($Expected) -DifferenceObject @($Actual)
    if ($difference) { throw "Data-preservation verification failed at $Stage. No further operational action will be taken." }
}

function Assert-NoLiveSessions {
    param([string]$PsqlPath, [string]$TargetDatabase, [string]$UserName, [string]$Password)
    $raw = Get-PsqlScalar -PsqlPath $PsqlPath -TargetDatabase $TargetDatabase -UserName $UserName -Password $Password -Sql "SELECT count(*) FROM gaming_sessions WHERE session_status IN ('CREATED','ACTIVE','PAUSED');" -Purpose 'live-session count'
    $count = [int]::Parse($raw, [Globalization.CultureInfo]::InvariantCulture)
    if ($count -ne 0) { throw "Refusing migration: $count created, active, or paused session(s) exist." }
}

function New-VerifiedBackup {
    param([string]$PgDumpPath, [string]$PgRestorePath, [string]$UserName, [string]$Password)
    New-Item -ItemType Directory -Path $BackupDirectory -Force | Out-Null
    $stamp = Get-Date -Format 'yyyyMMdd_HHmmss'
    $file = Join-Path $BackupDirectory "${DatabaseName}_before_game_catalog_${stamp}.dump"
    if (Test-Path -LiteralPath $file) { throw "Refusing to overwrite backup: $file" }
    Invoke-PostgresTool -Executable $PgDumpPath -Password $Password -FailureMessage 'Protected database backup failed' -Arguments @(
        '-h',$DatabaseHost,'-p',([string]$DatabasePort),'-U',$UserName,'-F','c','-b','--no-owner','--no-privileges','-f',$file,$DatabaseName
    ) | Out-Null
    if (-not (Test-Path -LiteralPath $file -PathType Leaf) -or (Get-Item -LiteralPath $file).Length -eq 0) { throw "Backup was not created correctly: $file" }
    Invoke-ProcessTool -Executable $PgRestorePath -FailureMessage "Backup archive listing failed: $file" -Arguments @('-l', $file) | Out-Null
    $hash = (Get-FileHash -LiteralPath $file -Algorithm SHA256).Hash
    "$hash  $(Split-Path -Leaf $file)" | Set-Content -LiteralPath "$file.sha256" -Encoding ASCII
    $acl = Get-Acl -LiteralPath $file
    if (@($acl.Access | Where-Object { $_.AccessControlType -eq 'Allow' -and $_.IdentityReference.Value -match '(^|\\)(Everyone|Users)$' -and $_.FileSystemRights.ToString() -match 'Write|FullControl|Modify' }).Count) {
        throw "New backup is not protected from broad write access: $file"
    }
    Write-Host "[OK] Fresh protected backup verified: $file" -ForegroundColor Green
    return $file
}

function Restore-IsolatedDatabase {
    param([string]$PsqlPath, [string]$PgRestorePath, [string]$UserName, [string]$Password, [string]$BackupFile, [string]$TargetDatabase)
    if ($TargetDatabase -notmatch '^[A-Za-z0-9_]+$') { throw "Unsafe rehearsal database name: $TargetDatabase" }
    Invoke-PsqlQuery -PsqlPath $PsqlPath -TargetDatabase 'postgres' -UserName $UserName -Password $Password -Sql "CREATE DATABASE `"$TargetDatabase`";" | Out-Null
    Invoke-PostgresTool -Executable $PgRestorePath -Password $Password -FailureMessage "Restore into isolated database '$TargetDatabase' failed" -Arguments @(
        '--exit-on-error','--no-owner','--no-privileges','-h',$DatabaseHost,'-p',([string]$DatabasePort),'-U',$UserName,'-d',$TargetDatabase,$BackupFile
    ) | Out-Null
    Write-Host "[OK] Restored isolated rehearsal database: $TargetDatabase" -ForegroundColor Green
}

function Get-MigrationHistory {
    param([string]$PsqlPath, [string]$TargetDatabase, [string]$UserName, [string]$Password)
    return @(Invoke-PsqlQuery -PsqlPath $PsqlPath -TargetDatabase $TargetDatabase -UserName $UserName -Password $Password -Sql 'SELECT "MigrationId" FROM "__EFMigrationsHistory" ORDER BY "MigrationId";')
}

try {
    $projectRoot = Split-Path -Parent (Split-Path -Parent (Split-Path -Parent $PSScriptRoot))
    if ([string]::IsNullOrWhiteSpace($ReleaseRoot)) { $ReleaseRoot = Join-Path $projectRoot 'Release\GamingCafe-Production-20261209-111621' }
    $ReleaseRoot = (Resolve-Path -LiteralPath $ReleaseRoot).Path
    $psql = Join-Path $PostgresBinDirectory 'psql.exe'
    $pgDump = Join-Path $PostgresBinDirectory 'pg_dump.exe'
    $pgRestore = Join-Path $PostgresBinDirectory 'pg_restore.exe'
    foreach ($tool in @($psql,$pgDump,$pgRestore)) { if (-not (Test-Path -LiteralPath $tool -PathType Leaf)) { throw "Required PostgreSQL tool is missing: $tool" } }
    if ($DatabaseName -cne 'gamingcafe_gcms') { throw "This script is restricted to the approved operational database 'gamingcafe_gcms'." }
    foreach ($relative in @('Server\Database\Scripts\20_approved_game_launch_catalog.sql','Server\Database\Scripts\21_game_catalog_artwork.sql')) { Test-ReleaseFileHash -Root $ReleaseRoot -RelativePath $relative }
    $migration20 = Join-Path $ReleaseRoot 'Server\Database\Scripts\20_approved_game_launch_catalog.sql'
    $migration21 = Join-Path $ReleaseRoot 'Server\Database\Scripts\21_game_catalog_artwork.sql'

    Write-Step 'Compiled release and operational database verification'
    $compiledMigrationIds = @(Get-CompiledMigrationIds -ProjectRoot $projectRoot)
    if (Compare-Object -ReferenceObject $script:ApprovedMigrationIds -DifferenceObject @($compiledMigrationIds | Where-Object { $_ -in $script:ApprovedMigrationIds })) {
        throw 'The locally compiled backend does not contain exactly the two approved migration IDs. Rebuild is intentionally not attempted.'
    }
    $maintenancePassword = Get-LocalPassword -UserName $MaintenanceDbUser -Purpose 'backup, rehearsal, and approved migration execution'
    $applicationPassword = Get-LocalPassword -UserName $ApplicationDbUser -Purpose 'application-role verification'
    $identity = Get-PsqlScalar -PsqlPath $psql -TargetDatabase $DatabaseName -UserName $MaintenanceDbUser -Password $maintenancePassword -Sql "SELECT current_database() || '|' || current_user || '|' || session_user || '|' || COALESCE((SELECT ssl::text FROM pg_stat_ssl WHERE pid = pg_backend_pid()), 'false');" -Purpose 'operational database identity'
    $identityParts = @($identity.Split('|'))
    if ($identityParts.Count -ne 4 -or $identityParts[0] -cne $DatabaseName -or $identityParts[1] -cne $MaintenanceDbUser -or $identityParts[2] -cne $MaintenanceDbUser) {
        throw "Operational database identity verification failed: $identity"
    }
    $maintenanceSuperuser = (Get-PsqlScalar -PsqlPath $psql -TargetDatabase $DatabaseName -UserName $MaintenanceDbUser -Password $maintenancePassword -Sql "SELECT CASE WHEN COALESCE((SELECT rolsuper FROM pg_roles WHERE rolname = current_user LIMIT 1), false) THEN '1' ELSE '0' END;" -Purpose 'maintenance-superuser authorization').Trim()
    if ($maintenanceSuperuser -cne '1') { throw "Maintenance user '$MaintenanceDbUser' is not a PostgreSQL superuser; it cannot safely perform the reviewed schema change." }
    $applicationIdentity = Get-PsqlScalar -PsqlPath $psql -TargetDatabase $DatabaseName -UserName $ApplicationDbUser -Password $applicationPassword -Sql "SELECT current_database() || '|' || current_user || '|' || session_user;" -Purpose 'gcms_app identity'
    if ($applicationIdentity -cne "$DatabaseName|$ApplicationDbUser|$ApplicationDbUser") { throw "gcms_app identity verification failed: $applicationIdentity" }
    $escapedAppUser = $ApplicationDbUser.Replace("'", "''")
    $permissionHeader = (Get-PsqlScalar -PsqlPath $psql -TargetDatabase $DatabaseName -UserName $MaintenanceDbUser -Password $maintenancePassword -Sql "SELECT CASE WHEN has_database_privilege('$escapedAppUser', current_database(), 'CONNECT') AND has_schema_privilege('$escapedAppUser', 'public', 'USAGE') THEN '1' ELSE '0' END;" -Purpose 'gcms_app database and schema permissions').Trim()
    if ($permissionHeader -cne '1') { throw 'gcms_app does not have required CONNECT and public-schema USAGE permissions.' }
    $permissionSql = "WITH expected(name) AS (VALUES ('customers'),('devices'),('gaming_sessions'),('session_invoices'),('session_payments'),('session_rates'),('roles'),('permissions'),('games'),('game_devices'),('device_commands')) SELECT name || '|' || CASE WHEN has_table_privilege('$escapedAppUser', format('public.%I', name), 'SELECT,INSERT,UPDATE,DELETE') THEN '1' ELSE '0' END FROM expected ORDER BY name;"
    $permissionRows = @(Invoke-PsqlQuery -PsqlPath $psql -TargetDatabase $DatabaseName -UserName $MaintenanceDbUser -Password $maintenancePassword -Sql $permissionSql)
    if ($permissionRows.Count -ne 11) { throw "Expected 11 permission check rows for '$ApplicationDbUser'; received $($permissionRows.Count)." }
    $failedPermissions = @($permissionRows | Where-Object { $_ -notmatch '\|1$' })
    if ($failedPermissions.Count) { throw "gcms_app is missing required DML permissions: $($failedPermissions -join ', ')" }
    $history = @(Get-MigrationHistory -PsqlPath $psql -TargetDatabase $DatabaseName -UserName $MaintenanceDbUser -Password $maintenancePassword)
    $unknownApplied = @($history | Where-Object { $_ -notin $compiledMigrationIds })
    if ($unknownApplied.Count) { throw "Database migration history includes migrations absent from the compiled backend: $($unknownApplied -join ', ')" }
    $pending = @($compiledMigrationIds | Where-Object { $_ -notin $history })
    if (Compare-Object -ReferenceObject $script:ApprovedMigrationIds -DifferenceObject @($pending)) { throw "Refusing operation: the pending migration set is not exactly the two approved IDs. Actual: $($pending -join ', ')" }
    Assert-NoLiveSessions -PsqlPath $psql -TargetDatabase $DatabaseName -UserName $MaintenanceDbUser -Password $maintenancePassword
    Write-Host "[OK] Target, gcms_app permissions, and exact pending migration set verified. PostgreSQL reported TLS in use: $($identityParts[3])." -ForegroundColor Green

    Write-Step 'Protected backup and isolated rehearsal'
    $existingBackups = @(Get-ChildItem -LiteralPath $BackupDirectory -File -Filter 'gamingcafe_gcms_*.dump' -ErrorAction SilentlyContinue | Sort-Object LastWriteTime -Descending)
    if ($existingBackups.Count) {
        Invoke-ProcessTool -Executable $pgRestore -FailureMessage "Existing protected backup archive is invalid: $($existingBackups[0].FullName)" -Arguments @('-l', $existingBackups[0].FullName) | Out-Null
        Write-Host "[OK] Existing protected backup archive remains readable: $($existingBackups[0].Name)" -ForegroundColor Green
    }
    $beforeSnapshot = @(Get-DataSnapshot -PsqlPath $psql -TargetDatabase $DatabaseName -UserName $MaintenanceDbUser -Password $maintenancePassword)
    $backupFile = New-VerifiedBackup -PgDumpPath $pgDump -PgRestorePath $pgRestore -UserName $MaintenanceDbUser -Password $maintenancePassword
    $rehearsalDatabase = 'gcms_catalog_rehearsal_' + (Get-Date -Format 'yyyyMMdd_HHmmss')
    Restore-IsolatedDatabase -PsqlPath $psql -PgRestorePath $pgRestore -UserName $MaintenanceDbUser -Password $maintenancePassword -BackupFile $backupFile -TargetDatabase $rehearsalDatabase
    $restoredSnapshot = @(Get-DataSnapshot -PsqlPath $psql -TargetDatabase $rehearsalDatabase -UserName $MaintenanceDbUser -Password $maintenancePassword)
    Assert-SnapshotMatches -Expected $beforeSnapshot -Actual $restoredSnapshot -Stage 'backup restore'
    Invoke-PsqlFile -PsqlPath $psql -TargetDatabase $rehearsalDatabase -UserName $MaintenanceDbUser -Password $maintenancePassword -SqlFile $migration20
    Invoke-PsqlFile -PsqlPath $psql -TargetDatabase $rehearsalDatabase -UserName $MaintenanceDbUser -Password $maintenancePassword -SqlFile $migration21
    $rehearsalHistory = @(Get-MigrationHistory -PsqlPath $psql -TargetDatabase $rehearsalDatabase -UserName $MaintenanceDbUser -Password $maintenancePassword)
    if (@($script:ApprovedMigrationIds | Where-Object { $_ -notin $rehearsalHistory }).Count) { throw 'Isolated rehearsal did not record both approved migrations.' }
    $postRehearsalSnapshot = @(Get-DataSnapshot -PsqlPath $psql -TargetDatabase $rehearsalDatabase -UserName $MaintenanceDbUser -Password $maintenancePassword)
    Assert-SnapshotMatches -Expected $restoredSnapshot -Actual $postRehearsalSnapshot -Stage 'isolated migration rehearsal'
    Write-Host "[OK] Isolated rehearsal passed and preserved existing application data: $rehearsalDatabase" -ForegroundColor Green

    Write-Step 'Operational application of exactly two migrations'
    $currentHistory = @(Get-MigrationHistory -PsqlPath $psql -TargetDatabase $DatabaseName -UserName $MaintenanceDbUser -Password $maintenancePassword)
    $currentPending = @($compiledMigrationIds | Where-Object { $_ -notin $currentHistory })
    if (Compare-Object -ReferenceObject $script:ApprovedMigrationIds -DifferenceObject @($currentPending)) { throw 'Operational migration history changed during rehearsal. No migration was applied.' }
    $currentSnapshot = @(Get-DataSnapshot -PsqlPath $psql -TargetDatabase $DatabaseName -UserName $MaintenanceDbUser -Password $maintenancePassword)
    Assert-SnapshotMatches -Expected $beforeSnapshot -Actual $currentSnapshot -Stage 'pre-operational recheck'
    Assert-NoLiveSessions -PsqlPath $psql -TargetDatabase $DatabaseName -UserName $MaintenanceDbUser -Password $maintenancePassword
    Confirm-Exact -Phrase 'APPLY EXACT TWO GAME CATALOG MIGRATIONS' -Prompt "This applies only $($script:ApprovedMigrationIds -join ' and ') to '$DatabaseName'."
    Invoke-PsqlFile -PsqlPath $psql -TargetDatabase $DatabaseName -UserName $MaintenanceDbUser -Password $maintenancePassword -SqlFile $migration20
    Invoke-PsqlFile -PsqlPath $psql -TargetDatabase $DatabaseName -UserName $MaintenanceDbUser -Password $maintenancePassword -SqlFile $migration21
    $finalHistory = @(Get-MigrationHistory -PsqlPath $psql -TargetDatabase $DatabaseName -UserName $MaintenanceDbUser -Password $maintenancePassword)
    if (@($script:ApprovedMigrationIds | Where-Object { $_ -notin $finalHistory }).Count) { throw 'One or both approved migrations are absent from operational migration history after execution.' }
    $finalPending = @($compiledMigrationIds | Where-Object { $_ -notin $finalHistory })
    if ($finalPending.Count) { throw "Unexpected pending compiled migrations remain: $($finalPending -join ', ')" }
    $finalSnapshot = @(Get-DataSnapshot -PsqlPath $psql -TargetDatabase $DatabaseName -UserName $MaintenanceDbUser -Password $maintenancePassword)
    Assert-SnapshotMatches -Expected $currentSnapshot -Actual $finalSnapshot -Stage 'post-operational migration'
    Write-Host "[COMPLETE] Only the two approved migrations were applied. Start the backend manually with dotnet run --no-launch-profile." -ForegroundColor Green
}
finally {
    Remove-Variable maintenancePassword,applicationPassword -ErrorAction SilentlyContinue
}
