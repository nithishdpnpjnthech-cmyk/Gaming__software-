<#
.SYNOPSIS
    Fail-closed PostgreSQL and EF Core database target safeguards for migration, testing, and release scripts.
#>

Set-StrictMode -Version Latest

function Assert-SafeDatabaseName {
    [CmdletBinding()]
    param(
        [AllowNull()]
        [AllowEmptyString()]
        [string]$DatabaseName,
        [switch]$AllowSourceDatabase
    )

    if ([string]::IsNullOrWhiteSpace($DatabaseName)) {
        throw "Database target name is missing or empty."
    }

    $trimmed = $DatabaseName.Trim()
    if ($trimmed -notmatch '^[A-Za-z0-9_]+$') {
        throw "Database target name '$trimmed' contains unsafe characters."
    }

    if (-not $AllowSourceDatabase -and $trimmed -ieq 'gamingcafe_gcms') {
        throw "Refusing to target protected source database 'gamingcafe_gcms' for isolated operation."
    }

    return $trimmed
}

function ConvertFrom-DatabaseConnectionString {
    [CmdletBinding()]
    param(
        [AllowNull()]
        [AllowEmptyString()]
        [string]$ConnectionString
    )

    if ([string]::IsNullOrWhiteSpace($ConnectionString)) {
        throw "Connection string is missing or empty; silent fallback to application configuration is prohibited."
    }

    # Always use set_ConnectionString()/get_ConnectionString() because DbConnectionStringBuilder
    # implements IDictionary and PowerShell property syntax (.ConnectionString = ...) writes a dictionary key instead.
    $builder = [System.Data.Common.DbConnectionStringBuilder]::new()
    try {
        $builder.set_ConnectionString($ConnectionString)
    }
    catch {
        throw "Connection string is malformed."
    }

    if ($builder.ContainsKey('ConnectionString')) {
        throw "Unsafe connection string builder state: literal 'ConnectionString' key detected."
    }

    return $builder
}

function Format-RedactedConnectionString {
    [CmdletBinding()]
    param(
        [AllowNull()]
        [AllowEmptyString()]
        [string]$ConnectionString
    )

    if ([string]::IsNullOrWhiteSpace($ConnectionString)) {
        return '<empty>'
    }

    try {
        $builder = [System.Data.Common.DbConnectionStringBuilder]::new()
        $builder.set_ConnectionString($ConnectionString)
        foreach ($secretKey in @('Password', 'Pwd', 'SSL Password', 'Passfile')) {
            if ($builder.ContainsKey($secretKey)) {
                $builder.set_Item($secretKey, '***')
            }
        }
        return $builder.get_ConnectionString()
    }
    catch {
        return '<malformed-connection-string>'
    }
}

function New-ValidatedDatabaseConnectionString {
    [CmdletBinding()]
    param(
        [AllowNull()]
        [AllowEmptyString()]
        [string]$BaseConnectionString,
        [AllowNull()]
        [AllowEmptyString()]
        [string]$TargetDatabase,
        [switch]$AllowSourceDatabase
    )

    $safeDb = Assert-SafeDatabaseName -DatabaseName $TargetDatabase -AllowSourceDatabase:$AllowSourceDatabase
    $builder = ConvertFrom-DatabaseConnectionString -ConnectionString $BaseConnectionString

    $hostVal = if ($builder.ContainsKey('Host')) { [string]$builder['Host'] } elseif ($builder.ContainsKey('Server')) { [string]$builder['Server'] } else { '' }
    $userVal = if ($builder.ContainsKey('Username')) { [string]$builder['Username'] } elseif ($builder.ContainsKey('User ID')) { [string]$builder['User ID'] } else { '' }

    if ([string]::IsNullOrWhiteSpace($hostVal)) {
        throw "Base connection string must explicitly specify Host."
    }
    if ([string]::IsNullOrWhiteSpace($userVal)) {
        throw "Base connection string must explicitly specify Username."
    }

    $builder.set_Item('Database', $safeDb)
    $serialized = $builder.get_ConnectionString()

    # Re-parse serialized string to verify the actual effective Database key.
    $verify = ConvertFrom-DatabaseConnectionString -ConnectionString $serialized
    $effectiveDb = if ($verify.ContainsKey('Database')) { [string]$verify['Database'] } else { '' }
    if ($effectiveDb -cne $safeDb) {
        throw "Connection string verification failed: expected Database='$safeDb', got '$effectiveDb'."
    }

    return $serialized
}

function Set-ValidatedMigrationEnvironment {
    [CmdletBinding()]
    param(
        [AllowNull()]
        [AllowEmptyString()]
        [string]$ConnectionString,
        [AllowNull()]
        [AllowEmptyString()]
        [string]$ExpectedDatabase,
        [switch]$AllowSourceDatabase
    )

    $safeDb = Assert-SafeDatabaseName -DatabaseName $ExpectedDatabase -AllowSourceDatabase:$AllowSourceDatabase
    $builder = ConvertFrom-DatabaseConnectionString -ConnectionString $ConnectionString
    $actualDb = if ($builder.ContainsKey('Database')) { [string]$builder['Database'] } else { '' }
    if ($actualDb -cne $safeDb) {
        throw "Migration connection string target '$actualDb' does not match expected target '$safeDb'."
    }

    $serialized = $builder.get_ConnectionString()
    $env:GAMINGCAFE_MIGRATIONS_CONNECTION = $serialized
    $env:GAMINGCAFE_EXPECTED_MIGRATION_DATABASE = $safeDb
    $env:GAMINGCAFE_ISOLATED_TARGET_ONLY = if ($AllowSourceDatabase) { 'false' } else { 'true' }

    # Re-read environment variables to fail closed if assignment failed.
    $assignedConn = [Environment]::GetEnvironmentVariable('GAMINGCAFE_MIGRATIONS_CONNECTION')
    $assignedExpected = [Environment]::GetEnvironmentVariable('GAMINGCAFE_EXPECTED_MIGRATION_DATABASE')
    if ([string]::IsNullOrWhiteSpace($assignedConn) -or $assignedExpected -cne $safeDb) {
        throw "Failed to assign migration target environment variables for '$safeDb'."
    }

    $verify = ConvertFrom-DatabaseConnectionString -ConnectionString $assignedConn
    if ([string]$verify['Database'] -cne $safeDb) {
        throw "Assigned GAMINGCAFE_MIGRATIONS_CONNECTION does not resolve to '$safeDb'."
    }

    return (Format-RedactedConnectionString -ConnectionString $serialized)
}

function Assert-PostgresConnectionTarget {
    [CmdletBinding()]
    param(
        [Parameter(Mandatory = $true)]
        [string]$ConnectionString,
        [Parameter(Mandatory = $true)]
        [string]$ExpectedDatabase,
        [string]$PsqlPath = 'psql',
        [switch]$AllowSourceDatabase
    )

    $safeDb = Assert-SafeDatabaseName -DatabaseName $ExpectedDatabase -AllowSourceDatabase:$AllowSourceDatabase
    $builder = ConvertFrom-DatabaseConnectionString -ConnectionString $ConnectionString

    $dbHost = if ($builder.ContainsKey('Host')) { [string]$builder['Host'] } else { throw 'Host missing in connection string.' }
    $dbPort = if ($builder.ContainsKey('Port')) { [string]$builder['Port'] } else { '5432' }
    $dbUser = if ($builder.ContainsKey('Username')) { [string]$builder['Username'] } else { throw 'Username missing in connection string.' }
    $dbName = if ($builder.ContainsKey('Database')) { [string]$builder['Database'] } else { '' }
    if ($dbName -cne $safeDb) {
        throw "Connection string database '$dbName' does not match expected '$safeDb'."
    }

    $priorPgPassword = $env:PGPASSWORD
    $priorPgHost = $env:PGHOST
    $priorPgPort = $env:PGPORT
    $priorPgUser = $env:PGUSER
    try {
        $env:PGHOST = $dbHost
        $env:PGPORT = $dbPort
        $env:PGUSER = $dbUser
        if ($builder.ContainsKey('Password')) {
            $env:PGPASSWORD = [string]$builder['Password']
        }

        $identity = & $PsqlPath -X -w -At -v ON_ERROR_STOP=1 -d $safeDb -c "SELECT current_database() || '|' || current_user || '|' || COALESCE(inet_server_port()::text, '');"
        if ($LASTEXITCODE -ne 0 -or [string]::IsNullOrWhiteSpace([string]$identity)) {
            throw "PostgreSQL identity verification failed for '$safeDb' (exit code $LASTEXITCODE)."
        }

        $parts = ([string]$identity).Trim().Split('|')
        if ($parts.Length -lt 3) {
            throw "Unexpected PostgreSQL identity response."
        }

        if ($parts[0] -cne $safeDb) {
            throw "PostgreSQL current_database() '$($parts[0])' does not match expected '$safeDb'."
        }
        if ($parts[1] -cne $dbUser) {
            throw "PostgreSQL current_user '$($parts[1])' does not match expected '$dbUser'."
        }
        if ($parts[2] -and $parts[2] -ne $dbPort) {
            throw "PostgreSQL server port '$($parts[2])' does not match expected '$dbPort'."
        }

        return [pscustomobject]@{
            Database = $parts[0]
            Username = $parts[1]
            Port     = $parts[2]
            Host     = $dbHost
        }
    }
    finally {
        if ($null -eq $priorPgPassword) { Remove-Item Env:PGPASSWORD -ErrorAction SilentlyContinue } else { $env:PGPASSWORD = $priorPgPassword }
        if ($null -eq $priorPgHost) { Remove-Item Env:PGHOST -ErrorAction SilentlyContinue } else { $env:PGHOST = $priorPgHost }
        if ($null -eq $priorPgPort) { Remove-Item Env:PGPORT -ErrorAction SilentlyContinue } else { $env:PGPORT = $priorPgPort }
        if ($null -eq $priorPgUser) { Remove-Item Env:PGUSER -ErrorAction SilentlyContinue } else { $env:PGUSER = $priorPgUser }
    }
}
