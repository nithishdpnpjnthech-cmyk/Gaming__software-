<#
.SYNOPSIS
    Restores a verified PostgreSQL backup archive into a target database.

.DESCRIPTION
    By default the archive is restored into a NEW database, which this script creates. It refuses to run if that
    database already exists, so a restore can never silently overwrite the operational database. Replacing an
    existing database requires -ReplaceExistingDatabase and a typed confirmation (or -Force).

    Before restoring, the script requires a matching SHA-256 file and checks that pg_restore --list can read the
    archive. The restore runs in a single transaction, so a failure leaves no half-restored schema.

    For a restore onto a new server, first apply the "<db>_<timestamp>.globals.sql" file written by
    Backup-Database.ps1 and then set role passwords from the secret store.

    Passwords are never accepted on the command line: use a pgpass file or PGPASSWORD set by the operator.
#>
[CmdletBinding()]
param(
    [Parameter(Mandatory = $true)]
    [string]$BackupFile,
    [Parameter(Mandatory = $true)]
    [string]$DatabaseName,
    [string]$PgUser = "postgres",
    [string]$DbHost = "localhost",
    [int]$DbPort = 5432,
    [string]$PgBinDir = "",
    [string]$Encoding = "UTF8",
    [switch]$ReplaceExistingDatabase,
    [switch]$SkipChecksumVerification,
    [switch]$AllowSourceDatabase,
    [switch]$Force
)

Set-StrictMode -Version Latest
$ErrorActionPreference = "Stop"

function Resolve-PgBinDir([string]$requested) {
    if ($requested) { return $requested }
    $found = Get-ChildItem "$env:ProgramFiles\PostgreSQL\*\bin\pg_restore.exe" -ErrorAction SilentlyContinue |
        Sort-Object { [int]($_.Directory.Parent.Name -replace '\D', '') } -Descending | Select-Object -First 1
    if (-not $found) { throw "No PostgreSQL installation found under $env:ProgramFiles\PostgreSQL. Pass -PgBinDir." }
    return $found.DirectoryName
}

function Invoke-PgTool([string]$exe, [string[]]$arguments) {
    $previous = $ErrorActionPreference
    $ErrorActionPreference = "Continue"
    try { $output = & $exe @arguments 2>&1 | ForEach-Object { "$_" } }
    finally { $ErrorActionPreference = $previous }
    return [pscustomobject]@{ ExitCode = $LASTEXITCODE; Output = @($output) }
}

if ($DatabaseName -notmatch '^[A-Za-z_][A-Za-z0-9_]{0,62}$') { throw "Invalid database name: '$DatabaseName'" }
if (-not (Test-Path $BackupFile)) { throw "Backup file not found: $BackupFile" }
$BackupFile = (Resolve-Path $BackupFile).Path

# 1. Integrity: checksum is mandatory unless explicitly skipped.
$shaFile = "$BackupFile.sha256"
if (Test-Path $shaFile) {
    $expected = (Get-Content $shaFile -Raw).Split(" ")[0].Trim()
    $actual = (Get-FileHash $BackupFile -Algorithm SHA256).Hash
    if ($expected -ne $actual) {
        throw "Checksum mismatch for $BackupFile! Expected $expected, got $actual."
    }
    Write-Host "[OK] SHA-256 checksum verified." -ForegroundColor Green
} elseif ($SkipChecksumVerification) {
    Write-Warning "No checksum file found and -SkipChecksumVerification was given: archive integrity is NOT verified."
} else {
    throw "Checksum file not found: $shaFile. Restore refused. Use -SkipChecksumVerification only if the archive was verified another way."
}

. (Join-Path $PSScriptRoot "DatabaseTargetGuard.ps1")
# Validates the name and refuses the protected source database unless -AllowSourceDatabase is given.
$DatabaseName = Assert-SafeDatabaseName -DatabaseName $DatabaseName -AllowSourceDatabase:$AllowSourceDatabase
$PgBinDir = Resolve-PgBinDir $PgBinDir
$pgRestore = Join-Path $PgBinDir "pg_restore.exe"
$psql = Join-Path $PgBinDir "psql.exe"
$createdb = Join-Path $PgBinDir "createdb.exe"
foreach ($tool in @($pgRestore, $psql, $createdb)) {
    if (-not (Test-Path $tool)) { throw "$(Split-Path -Leaf $tool) not found in $PgBinDir" }
}
$connection = @('-h', $DbHost, '-p', "$DbPort", '-U', $PgUser)

# 2. Readability: pg_restore must be able to list the archive.
$list = Invoke-PgTool $pgRestore @('--list', $BackupFile)
if ($list.ExitCode -ne 0 -or @($list.Output | Where-Object { $_ -match '^\d+;' }).Count -eq 0) {
    throw "Backup archive is not readable by pg_restore --list: $BackupFile"
}
Write-Host "[OK] Archive readable by pg_restore --list." -ForegroundColor Green

# 3. Target: new database by default; replacing an existing one must be explicit.
$exists = Invoke-PgTool $psql ($connection + @('-X', '-A', '-t', '-d', 'postgres', '-c', "SELECT 1 FROM pg_database WHERE datname = '$DatabaseName'"))
if ($exists.ExitCode -ne 0) { throw "Cannot query the server: $($exists.Output -join ' ')" }
$targetExists = (@($exists.Output) -join '').Trim() -eq '1'

$restoreArgs = $connection + @('-d', $DatabaseName, '--single-transaction', '-v')
if ($targetExists) {
    if (-not $ReplaceExistingDatabase) {
        throw "Database '$DatabaseName' already exists. Restore refused: restore into a new database name, or pass -ReplaceExistingDatabase to overwrite it deliberately."
    }
    if (-not $Force) {
        $confirm = Read-Host "Type RESTORE to OVERWRITE existing database '$DatabaseName' on ${DbHost}:$DbPort from '$BackupFile'"
        if ($confirm -ne "RESTORE") {
            Write-Host "Restore cancelled." -ForegroundColor Yellow
            exit 0
        }
    }
    $restoreArgs += @('--clean', '--if-exists')
    Write-Host "Replacing existing database '$DatabaseName' (single transaction)." -ForegroundColor Yellow
} else {
    $create = Invoke-PgTool $createdb ($connection + @('-T', 'template0', '-E', $Encoding, $DatabaseName))
    if ($create.ExitCode -ne 0) { throw "createdb failed: $($create.Output -join ' ')" }
    Write-Host "[OK] Created new empty database '$DatabaseName'." -ForegroundColor Green
}

# 4. Restore (atomic).
$started = [DateTime]::UtcNow
$restore = Invoke-PgTool $pgRestore ($restoreArgs + @($BackupFile))
$logFile = Join-Path (Split-Path -Parent $BackupFile) ("restore_{0}_{1}.log" -f $DatabaseName, $started.ToString("yyyyMMddTHHmmssZ"))
$restore.Output | Set-Content -Path $logFile -Encoding UTF8
if ($restore.ExitCode -ne 0) { throw "pg_restore failed with exit code $($restore.ExitCode); nothing was committed. See $logFile" }
$seconds = ([DateTime]::UtcNow - $started).TotalSeconds

# 5. Post-restore summary.
# (SQL goes through a file: Windows PowerShell 5.1 does not pass embedded double quotes to native programs intact.)
$summarySql = [IO.Path]::GetTempFileName()
Set-Content -Path $summarySql -Encoding ASCII -Value @'
SELECT (SELECT count(*) FROM information_schema.tables WHERE table_schema = 'public' AND table_type = 'BASE TABLE')
    || ' tables; latest migration '
    || (SELECT coalesce(max("MigrationId"), '(none)') FROM "__EFMigrationsHistory");
'@
try { $summary = Invoke-PgTool $psql ($connection + @('-X', '-A', '-t', '-d', $DatabaseName, '-f', $summarySql)) }
finally { Remove-Item $summarySql -Force -ErrorAction SilentlyContinue }
Write-Host ("[OK] Database '{0}' restored successfully from {1} in {2:N1}s ({3}). Log: {4}" -f $DatabaseName, $BackupFile, $seconds, ((@($summary.Output) -join '').Trim()), $logFile) -ForegroundColor Green
