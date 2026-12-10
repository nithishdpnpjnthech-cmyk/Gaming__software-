$ErrorActionPreference = 'Stop'
. (Join-Path $PSScriptRoot '..\Deployment\Scripts\DatabaseTargetGuard.ps1')

function Expect-Failure([scriptblock]$Action, [string]$Name) {
    $failed = $false
    try { & $Action | Out-Null } catch { $failed = $true }
    if (-not $failed) { throw "Expected failure: $Name" }
    Write-Host "PASS $Name"
}

$base = 'Host=localhost;Port=5432;Database=gamingcafe_gcms;Username=postgres;Password=super-secret-pwd'

# 1. Missing database name
Expect-Failure { Assert-SafeDatabaseName -DatabaseName $null } 'missing database name'

# 2. Empty database name
Expect-Failure { Assert-SafeDatabaseName -DatabaseName '   ' } 'empty database name'

# 3. Source database supplied as isolated target
Expect-Failure { Assert-SafeDatabaseName -DatabaseName 'gamingcafe_gcms' } 'source database rejected by Assert-SafeDatabaseName'
Expect-Failure { New-ValidatedDatabaseConnectionString -BaseConnectionString $base -TargetDatabase 'gamingcafe_gcms' } 'source database rejected by New-ValidatedDatabaseConnectionString'

# 4. Unexpected connection string fallback (null/empty base connection string)
Expect-Failure { New-ValidatedDatabaseConnectionString -BaseConnectionString $null -TargetDatabase 'k01_isolated_test' } 'null base connection string rejected'
Expect-Failure { New-ValidatedDatabaseConnectionString -BaseConnectionString '' -TargetDatabase 'k01_isolated_test' } 'empty base connection string rejected'

# 5. Incorrect database target vs expected
$isolatedConn = New-ValidatedDatabaseConnectionString -BaseConnectionString $base -TargetDatabase 'k01_isolated_test'
Expect-Failure { Set-ValidatedMigrationEnvironment -ConnectionString $isolatedConn -ExpectedDatabase 'k01_different_target' } 'mismatched migration target rejected'

# 6. Simulate the PowerShell DbConnectionStringBuilder IDictionary bug and verify fail-closed detection
$buggyBuilder = [System.Data.Common.DbConnectionStringBuilder]::new()
$buggyBuilder.ConnectionString = $base
$buggyBuilder.set_Item('Database', 'k01_isolated_test')
Expect-Failure { ConvertFrom-DatabaseConnectionString -ConnectionString $buggyBuilder.get_ConnectionString() } 'literal ConnectionString key bug rejected'
Expect-Failure { Set-ValidatedMigrationEnvironment -ConnectionString $buggyBuilder.ConnectionString -ExpectedDatabase 'k01_isolated_test' } 'unmodified IDictionary ConnectionString fallback rejected'

# 7. Valid isolated build + redaction + failed env assignment detection
$redacted = Set-ValidatedMigrationEnvironment -ConnectionString $isolatedConn -ExpectedDatabase 'k01_isolated_test'
if ($redacted -match 'super-secret-pwd') { throw 'Password leaked in redacted output.' }
if ($env:GAMINGCAFE_EXPECTED_MIGRATION_DATABASE -cne 'k01_isolated_test') { throw 'Expected database env var mismatch.' }
Write-Host 'PASS valid isolated connection and password redaction'

Remove-Item Env:GAMINGCAFE_MIGRATIONS_CONNECTION, Env:GAMINGCAFE_EXPECTED_MIGRATION_DATABASE, Env:GAMINGCAFE_ISOLATED_TARGET_ONLY -ErrorAction SilentlyContinue
