<#
.SYNOPSIS
    Restores a verified PostgreSQL backup archive into a target database.
#>
[CmdletBinding()]
param(
    [Parameter(Mandatory = $true)]
    [string]$BackupFile,
    [string]$DatabaseName = "gamingcafe_gcms",
    [string]$PgUser = "postgres",
    [string]$PgBinDir = "C:\Program Files\PostgreSQL\18\bin",
    [switch]$Force
)

Set-StrictMode -Version Latest
$ErrorActionPreference = "Stop"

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

if (-not $Force) {
    $confirm = Read-Host "Type RESTORE to overwrite database '$DatabaseName' from '$BackupFile'"
    if ($confirm -ne "RESTORE") {
        Write-Host "Restore cancelled." -ForegroundColor Yellow
        exit 0
    }
}

$pgRestore = Join-Path $PgBinDir "pg_restore.exe"
if (-not (Test-Path $pgRestore)) { throw "pg_restore.exe not found at $pgRestore" }

& $pgRestore -U $PgUser -d $DatabaseName --clean --if-exists -v $BackupFile
if ($LASTEXITCODE -ne 0) { throw "pg_restore failed with exit code $LASTEXITCODE" }

Write-Host "[OK] Database '$DatabaseName' restored successfully from $BackupFile." -ForegroundColor Green
