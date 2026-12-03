<#
.SYNOPSIS
    Creates a verified PostgreSQL backup with configurable retention.
#>
[CmdletBinding()]
param(
    [string]$DatabaseName = "gamingcafe_gcms",
    [string]$PgUser = "postgres",
    [string]$BackupDir = (Join-Path $env:ProgramData "GamingCafe\Backups"),
    [int]$RetentionDays = 14,
    [string]$PgBinDir = "C:\Program Files\PostgreSQL\18\bin"
)

Set-StrictMode -Version Latest
$ErrorActionPreference = "Stop"

$pgDump = Join-Path $PgBinDir "pg_dump.exe"
if (-not (Test-Path $pgDump)) {
    throw "pg_dump.exe not found at $pgDump. Pass -PgBinDir with the installed PostgreSQL bin path."
}

New-Item -ItemType Directory -Path $BackupDir -Force | Out-Null
$timestamp = Get-Date -Format "yyyyMMdd_HHmmss"
$outFile = Join-Path $BackupDir "${DatabaseName}_${timestamp}.dump"

& $pgDump -U $PgUser -F c -b -v -f $outFile $DatabaseName
if ($LASTEXITCODE -ne 0 -or -not (Test-Path $outFile) -or (Get-Item $outFile).Length -eq 0) {
    throw "PostgreSQL backup failed or produced an empty file: $outFile"
}

$hash = (Get-FileHash $outFile -Algorithm SHA256).Hash
"$hash  $(Split-Path -Leaf $outFile)" | Set-Content -Path "$outFile.sha256" -Encoding ASCII
Write-Host "[OK] Backup created and verified: $outFile ($((Get-Item $outFile).Length) bytes)" -ForegroundColor Green

# Enforce retention policy
$cutoff = (Get-Date).AddDays(-$RetentionDays)
Get-ChildItem -Path $BackupDir -Filter "${DatabaseName}_*.dump*" | Where-Object { $_.LastWriteTime -lt $cutoff } | Remove-Item -Force
