<#
.SYNOPSIS
    Applies the packaged EF Core migration bundle only when an operator explicitly invokes it.
.DESCRIPTION
    This script does not run during installation or service startup. It targets the configured
    production connection only after the operator has backed it up and reviewed the target.
#>
[CmdletBinding()]
param(
    [Parameter(Mandatory = $true)]
    [string]$ConnectionString
)

Set-StrictMode -Version Latest
$ErrorActionPreference = "Stop"

$serverDir = Split-Path -Parent $PSScriptRoot
$bundle = Join-Path $serverDir "GamingCafe.Migrations.exe"
if (-not (Test-Path -LiteralPath $bundle)) { throw "Migration bundle not found: $bundle" }

Write-Host "Applying Gaming Cafe EF migrations to the explicitly supplied database target." -ForegroundColor Yellow
& $bundle --connection $ConnectionString
if ($LASTEXITCODE -ne 0) { throw "Migration bundle failed with exit code $LASTEXITCODE." }
Write-Host "[OK] Migrations completed. Provision the initial administrator next." -ForegroundColor Green
