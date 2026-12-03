<#
.SYNOPSIS
    Restores a verified PostgreSQL backup archive into an explicit target database.
#>
[CmdletBinding()]
param(
    [Parameter(Mandatory = $true)]
    [string]$BackupFile,
    [Parameter(Mandatory = $true)]
    [string]$DatabaseName,
    [string]$PgUser = "postgres",
    [string]$PgBinDir = "C:\Program Files\PostgreSQL\18\bin",
    [switch]$AllowSourceDatabase,
    [switch]$Force
)

Set-StrictMode -Version Latest
$ErrorActionPreference = "Stop"

. (Join-Path $PSScriptRoot "DatabaseTargetGuard.ps1")
$safeDb = Assert-SafeDatabaseName -DatabaseName $DatabaseName -AllowSourceDatabase:$AllowSourceDatabase

if (-not (Test-Path $BackupFile)) { throw "Backup file not found: $BackupFile" }

$shaFile = "$BackupFile.sha256"
if (Test-Path $shaFile) {
    $expected = (Get-Content $shaFile -Raw).Split(" ")[0].Trim()
    $actual = (Get-FileHash $BackupFile -Algorithm SHA256).Hash
    if ($expected -ne $actual) {
        throw "Checksum mismatch for $BackupFile! Expected $expected, got $actual."
    }
    Write-Host "[OK] SHA-256 checksum verified." -ForegroundColor Green
}

$psql = Join-Path $PgBinDir "psql.exe"
if (Test-Path $psql) {
    $actualDb = [string](& $psql -X -w -At -v ON_ERROR_STOP=1 -U $PgUser -d $safeDb -c "SELECT current_database();")
    if ($LASTEXITCODE -ne 0 -or $actualDb.Trim() -cne $safeDb) {
        throw "PostgreSQL current_database() verification failed for restore target '$safeDb'."
    }
}

if (-not $Force) {
    $confirm = Read-Host "Type RESTORE to overwrite database '$safeDb' from '$BackupFile'"
    if ($confirm -ne "RESTORE") {
        Write-Host "Restore cancelled." -ForegroundColor Yellow
        exit 0
    }
}

$pgRestore = Join-Path $PgBinDir "pg_restore.exe"
if (-not (Test-Path $pgRestore)) { throw "pg_restore.exe not found at $pgRestore" }

& $pgRestore -U $PgUser -d $safeDb --clean --if-exists -v $BackupFile
if ($LASTEXITCODE -ne 0) { throw "pg_restore failed with exit code $LASTEXITCODE" }

Write-Host "[OK] Database '$safeDb' restored successfully from $BackupFile." -ForegroundColor Green
