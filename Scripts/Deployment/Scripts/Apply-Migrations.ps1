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
    [string]$PsqlPath = "psql",
    # After a successful migration, create/refresh the least-privilege runtime role (see Grant-ApplicationRole.ps1).
    # Opt-in so an upgrade never changes who can connect unless the operator asks for it.
    [switch]$GrantApplicationRole,
    [string]$ApplicationRole = "gcms_app"
)

Set-StrictMode -Version Latest
$ErrorActionPreference = "Stop"

. (Join-Path $PSScriptRoot "DatabaseTargetGuard.ps1")

$safeDb = Assert-SafeDatabaseName -DatabaseName $ExpectedDatabase -AllowSourceDatabase:$AllowSourceDatabase
if ($GrantApplicationRole) {
    # Checked before the database is contacted and before any schema change: a mistyped role name must not leave
    # migrations applied and the runtime role missing.
    if ($ApplicationRole -notmatch '^[A-Za-z_][A-Za-z0-9_]{0,62}$') { throw "Invalid -ApplicationRole '$ApplicationRole'." }
    $loginBuilder = ConvertFrom-DatabaseConnectionString -ConnectionString $ConnectionString
    $migrationLogin = if ($loginBuilder.ContainsKey('Username')) { [string]$loginBuilder['Username'] } else { '' }
    if ($ApplicationRole -ceq $migrationLogin) { throw "-ApplicationRole must differ from the migration login '$migrationLogin': the runtime role must not be the role that owns the schema." }
}
$redacted = Set-ValidatedMigrationEnvironment -ConnectionString $ConnectionString -ExpectedDatabase $safeDb -AllowSourceDatabase:$AllowSourceDatabase
$identity = Assert-PostgresConnectionTarget -ConnectionString $ConnectionString -ExpectedDatabase $safeDb -PsqlPath $PsqlPath -AllowSourceDatabase:$AllowSourceDatabase

$serverDir = Split-Path -Parent $PSScriptRoot
$bundle = Join-Path $serverDir "GamingCafe.Migrations.exe"
if (-not (Test-Path -LiteralPath $bundle)) { throw "Migration bundle not found: $bundle" }

Write-Host "Applying Gaming Cafe EF migrations to verified target '$($identity.Database)' on $($identity.Host):$($identity.Port) as $($identity.Username) ($redacted)." -ForegroundColor Yellow
& $bundle --connection $env:GAMINGCAFE_MIGRATIONS_CONNECTION
if ($LASTEXITCODE -ne 0) { throw "Migration bundle failed with exit code $LASTEXITCODE." }
Write-Host "[OK] Migrations completed for '$($identity.Database)'." -ForegroundColor Green

if ($GrantApplicationRole) {
    # Same verified target and credentials as the migration, applied through process-scoped PG* variables that are restored afterwards.
    $connection = ConvertFrom-DatabaseConnectionString -ConnectionString $ConnectionString
    $priorPassword = $env:PGPASSWORD
    try {
        if ($connection.ContainsKey('Password')) { $env:PGPASSWORD = [string]$connection['Password'] }
        # Port comes from the connection string that the guard already matched against the server (the server-reported port is empty on a socket).
        $grantPort = if ($connection.ContainsKey('Port')) { [int]$connection['Port'] } else { 5432 }
        $grantArguments = @{
            DatabaseName = $identity.Database; AppRole = $ApplicationRole; AdminUser = $identity.Username
            DbHost = $identity.Host; DbPort = $grantPort
        }
        $psqlCommand = Get-Command -Name $PsqlPath -CommandType Application -ErrorAction SilentlyContinue | Select-Object -First 1
        if ($psqlCommand) { $grantArguments.PgBinDir = Split-Path -Parent $psqlCommand.Source }
        & (Join-Path $PSScriptRoot "Grant-ApplicationRole.ps1") @grantArguments
    }
    finally {
        if ($null -eq $priorPassword) { Remove-Item Env:PGPASSWORD -ErrorAction SilentlyContinue } else { $env:PGPASSWORD = $priorPassword }
    }
    Write-Host "Set or rotate the password of '$ApplicationRole' from your secret store (psql: \password $ApplicationRole), then put it in the server configuration." -ForegroundColor Yellow
}
Write-Host "Provision the initial administrator next."
