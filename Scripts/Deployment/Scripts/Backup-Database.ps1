<#
.SYNOPSIS
    Creates a verified PostgreSQL backup with configurable retention.

.DESCRIPTION
    Takes a custom-format pg_dump of the database, writes a SHA-256 file next to it, proves the archive is
    readable with pg_restore --list, exports cluster roles (without passwords) so they can be recreated on a new
    server, and removes backups older than the retention period. File names use UTC.

    Passwords are never accepted on the command line: use a pgpass file or PGPASSWORD set by the operator.
#>
[CmdletBinding()]
param(
    [Parameter(Mandatory = $true)]
    [string]$DatabaseName,
    [string]$PgUser = "postgres",
    [string]$DbHost = "localhost",
    [int]$DbPort = 5432,
    [string]$BackupDir = (Join-Path $env:ProgramData "GamingCafe\Backups"),
    [int]$RetentionDays = 14,
    [string]$PgBinDir = "",
    [switch]$SkipGlobals
)

Set-StrictMode -Version Latest
$ErrorActionPreference = "Stop"

function Resolve-PgBinDir([string]$requested) {
    if ($requested) { return $requested }
    $found = Get-ChildItem "$env:ProgramFiles\PostgreSQL\*\bin\pg_dump.exe" -ErrorAction SilentlyContinue |
        Sort-Object { [int]($_.Directory.Parent.Name -replace '\D', '') } -Descending | Select-Object -First 1
    if (-not $found) { throw "No PostgreSQL installation found under $env:ProgramFiles\PostgreSQL. Pass -PgBinDir." }
    return $found.DirectoryName
}

# Native tools write progress to stderr; never let that be mistaken for a PowerShell error.
function Invoke-PgTool([string]$exe, [string[]]$arguments) {
    $previous = $ErrorActionPreference
    $ErrorActionPreference = "Continue"
    try { $output = & $exe @arguments 2>&1 | ForEach-Object { "$_" } }
    finally { $ErrorActionPreference = $previous }
    return [pscustomobject]@{ ExitCode = $LASTEXITCODE; Output = @($output) }
}

. (Join-Path $PSScriptRoot "DatabaseTargetGuard.ps1")
# Validates the name (letters, digits, underscore). Backing up the operational database is allowed.
$DatabaseName = Assert-SafeDatabaseName -DatabaseName $DatabaseName -AllowSourceDatabase
$PgBinDir = Resolve-PgBinDir $PgBinDir
$pgDump = Join-Path $PgBinDir "pg_dump.exe"
$pgRestore = Join-Path $PgBinDir "pg_restore.exe"
$pgDumpAll = Join-Path $PgBinDir "pg_dumpall.exe"
foreach ($tool in @($pgDump, $pgRestore)) {
    if (-not (Test-Path $tool)) { throw "$(Split-Path -Leaf $tool) not found in $PgBinDir. Pass -PgBinDir with the installed PostgreSQL bin path." }
}
$psql = Join-Path $PgBinDir "psql.exe"
if (Test-Path $psql) {
    # Same host, port and login as pg_dump below, so the check describes the database that is about to be dumped.
    $actualDb = [string](& $psql -X -w -At -v ON_ERROR_STOP=1 -h $DbHost -p $DbPort -U $PgUser -d $DatabaseName -c "SELECT current_database();")
    if ($LASTEXITCODE -ne 0 -or $actualDb.Trim() -cne $DatabaseName) {
        throw "PostgreSQL current_database() verification failed for backup target '$DatabaseName' on ${DbHost}:$DbPort."
    }
}

New-Item -ItemType Directory -Path $BackupDir -Force | Out-Null
$timestamp = [DateTime]::UtcNow.ToString("yyyyMMddTHHmmssZ")
$outFile = Join-Path $BackupDir "${DatabaseName}_${timestamp}.dump"
$connection = @('-h', $DbHost, '-p', "$DbPort", '-U', $PgUser)

Write-Host "Backing up '$DatabaseName' on ${DbHost}:$DbPort using $PgBinDir"
$started = [DateTime]::UtcNow
$dump = Invoke-PgTool $pgDump ($connection + @('-d', $DatabaseName, '-F', 'c', '-b', '-v', '-f', $outFile))
$dump.Output | Set-Content -Path "$outFile.log" -Encoding UTF8
if ($dump.ExitCode -ne 0 -or -not (Test-Path $outFile) -or (Get-Item $outFile).Length -eq 0) {
    throw "PostgreSQL backup failed (exit $($dump.ExitCode)) or produced an empty file: $outFile. See $outFile.log"
}
$finished = [DateTime]::UtcNow

$list = Invoke-PgTool $pgRestore @('--list', $outFile)
$tocLines = @($list.Output | Where-Object { $_ -match '^\d+;' })
$dataEntries = @($tocLines | Where-Object { $_ -match ' TABLE DATA ' }).Count
if ($list.ExitCode -ne 0 -or $tocLines.Count -eq 0) {
    throw "Backup archive is not readable by pg_restore --list (exit $($list.ExitCode)): $outFile"
}

$hash = (Get-FileHash $outFile -Algorithm SHA256).Hash
"$hash  $(Split-Path -Leaf $outFile)" | Set-Content -Path "$outFile.sha256" -Encoding ASCII

if (-not $SkipGlobals) {
    $globalsFile = Join-Path $BackupDir "${DatabaseName}_${timestamp}.globals.sql"
    $globals = Invoke-PgTool $pgDumpAll ($connection + @('--globals-only', '--no-role-passwords', '-f', $globalsFile))
    if ($globals.ExitCode -eq 0) {
        Write-Host "[OK] Cluster roles exported without passwords: $globalsFile" -ForegroundColor Green
    } else {
        Write-Warning "Role export failed (exit $($globals.ExitCode)); the database backup is still valid. Roles must be recreated manually on a new server."
    }
}

Write-Host ("[OK] Backup created and verified: {0} ({1} bytes, {2} TOC entries, {3} TABLE DATA entries, {4:N1}s, UTC {5:o})" -f `
    $outFile, (Get-Item $outFile).Length, $tocLines.Count, $dataEntries, ($finished - $started).TotalSeconds, $started) -ForegroundColor Green
Write-Host "[OK] SHA-256 $hash" -ForegroundColor Green

# Enforce retention policy (only this database's backup artefacts in the backup directory)
$cutoff = (Get-Date).AddDays(-$RetentionDays)
Get-ChildItem -Path $BackupDir -File | Where-Object {
    $_.Name -like "${DatabaseName}_*" -and $_.Name -match '\.(dump|dump\.sha256|dump\.log|globals\.sql)$' -and $_.LastWriteTime -lt $cutoff
} | Remove-Item -Force
