<#
.SYNOPSIS
    Creates a verified PostgreSQL backup with configurable retention.
#>
[CmdletBinding()]
param(
    [Parameter(Mandatory = $true)]
    [string]$DatabaseName,
    [string]$PgUser = "postgres",
    [string]$BackupDir = (Join-Path $env:ProgramData "GamingCafe\Backups"),
    [int]$RetentionDays = 14,
    [string]$PgBinDir = "C:\Program Files\PostgreSQL\18\bin"
)

Set-StrictMode -Version Latest
$ErrorActionPreference = "Stop"

. (Join-Path $PSScriptRoot "DatabaseTargetGuard.ps1")
$safeDb = Assert-SafeDatabaseName -DatabaseName $DatabaseName -AllowSourceDatabase

$pgDump = Join-Path $PgBinDir "pg_dump.exe"
if (-not (Test-Path $pgDump)) {
    throw "pg_dump.exe not found at $pgDump. Pass -PgBinDir with the installed PostgreSQL bin path."
}
$psql = Join-Path $PgBinDir "psql.exe"
if (Test-Path $psql) {
    $actualDb = [string](& $psql -X -w -At -v ON_ERROR_STOP=1 -U $PgUser -d $safeDb -c "SELECT current_database();")
    if ($LASTEXITCODE -ne 0 -or $actualDb.Trim() -cne $safeDb) {
        throw "PostgreSQL current_database() verification failed for backup target '$safeDb'."
    }
}

New-Item -ItemType Directory -Path $BackupDir -Force | Out-Null
$timestamp = Get-Date -Format "yyyyMMdd_HHmmss"
$outFile = Join-Path $BackupDir "${safeDb}_${timestamp}.dump"

& $pgDump -U $PgUser -F c -b -v -f $outFile $safeDb
if ($LASTEXITCODE -ne 0 -or -not (Test-Path $outFile) -or (Get-Item $outFile).Length -eq 0) {
    throw "PostgreSQL backup failed or produced an empty file: $outFile"
}

$hash = (Get-FileHash $outFile -Algorithm SHA256).Hash
"$hash  $(Split-Path -Leaf $outFile)" | Set-Content -Path "$outFile.sha256" -Encoding ASCII
Write-Host "[OK] Backup created and verified: $outFile ($((Get-Item $outFile).Length) bytes)" -ForegroundColor Green

# Enforce retention policy
$cutoff = (Get-Date).AddDays(-$RetentionDays)
Get-ChildItem -Path $BackupDir -Filter "${safeDb}_*.dump*" | Where-Object { $_.LastWriteTime -lt $cutoff } | Remove-Item -Force
