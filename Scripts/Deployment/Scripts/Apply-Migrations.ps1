<#
.SYNOPSIS
    Applies the packaged EF Core migration bundle only when an operator explicitly invokes it.
.DESCRIPTION
    Fail-closed migration wrapper: requires an explicit connection string and expected database name,
    verifies PostgreSQL target identity with SELECT current_database(), never falls back to app settings,
    and avoids exposing passwords in logs or command output.
#>
[CmdletBinding()]
param(
    [Parameter(Mandatory = $true)]
    [string]$ConnectionString,
    [Parameter(Mandatory = $true)]
    [string]$ExpectedDatabase,
    [switch]$AllowSourceDatabase,
    [string]$PsqlPath = "psql"
)

Set-StrictMode -Version Latest
$ErrorActionPreference = "Stop"

. (Join-Path $PSScriptRoot "DatabaseTargetGuard.ps1")

$safeDb = Assert-SafeDatabaseName -DatabaseName $ExpectedDatabase -AllowSourceDatabase:$AllowSourceDatabase
$redacted = Set-ValidatedMigrationEnvironment -ConnectionString $ConnectionString -ExpectedDatabase $safeDb -AllowSourceDatabase:$AllowSourceDatabase
$identity = Assert-PostgresConnectionTarget -ConnectionString $ConnectionString -ExpectedDatabase $safeDb -PsqlPath $PsqlPath -AllowSourceDatabase:$AllowSourceDatabase

$serverDir = Split-Path -Parent $PSScriptRoot
$bundle = Join-Path $serverDir "GamingCafe.Migrations.exe"
if (-not (Test-Path -LiteralPath $bundle)) { throw "Migration bundle not found: $bundle" }

Write-Host "Applying Gaming Cafe EF migrations to verified target '$($identity.Database)' on $($identity.Host):$($identity.Port) as $($identity.Username) ($redacted)." -ForegroundColor Yellow
& $bundle --connection $env:GAMINGCAFE_MIGRATIONS_CONNECTION
if ($LASTEXITCODE -ne 0) { throw "Migration bundle failed with exit code $LASTEXITCODE." }
Write-Host "[OK] Migrations completed for '$($identity.Database)'. Provision the initial administrator next." -ForegroundColor Green
