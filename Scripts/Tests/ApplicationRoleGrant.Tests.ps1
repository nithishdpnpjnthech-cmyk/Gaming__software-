# Offline checks for the least-privilege runtime role tooling. No database is contacted and nothing is changed:
# every case either reads files or fails closed before the first connection attempt.
# The role's behaviour in PostgreSQL (what it can and cannot do, no re-grant after later migrations) is proven by
# Backend/Tests/IntegrationTests/M03/M03LeastPrivilegeRoleTests.cs, which runs the same SQL file checked here.
$ErrorActionPreference = 'Stop'
Set-StrictMode -Version Latest

$repoRoot = (Resolve-Path (Join-Path $PSScriptRoot '..\..')).Path
$deployScripts = Join-Path $repoRoot 'Scripts\Deployment\Scripts'
$sqlPath = Join-Path $repoRoot 'Scripts\Database\Scripts\maintenance\grant_application_role.sql'
$applyPath = Join-Path $deployScripts 'Apply-Migrations.ps1'
$grantPath = Join-Path $deployScripts 'Grant-ApplicationRole.ps1'

function Assert-True([bool]$Condition, [string]$Name) {
    if (-not $Condition) { throw "FAILED: $Name" }
    Write-Host "PASS $Name"
}

function Expect-Failure([scriptblock]$Action, [string]$Name, [string]$MessagePattern) {
    $message = $null
    try { & $Action | Out-Null } catch { $message = $_.Exception.Message }
    if ($null -eq $message) { throw "Expected failure: $Name" }
    if ($message -notmatch $MessagePattern) { throw "Failure for '$Name' did not match /$MessagePattern/: $message" }
    if ($message -match 'never-used-secret') { throw "Password leaked in the failure message of '$Name'." }
    Write-Host "PASS $Name"
}

# --- 1. The shared SQL grants exactly what the contract allows -------------------------------------------------------
Assert-True (Test-Path -LiteralPath $sqlPath -PathType Leaf) 'shared grant SQL exists'
$bytes = [IO.File]::ReadAllBytes($sqlPath)
Assert-True (-not ($bytes | Where-Object { $_ -gt 127 } | Select-Object -First 1)) 'grant SQL is ASCII-only (psql client encodings cannot garble it)'

$sql = [IO.File]::ReadAllText($sqlPath)
$code = ($sql -split "`r?`n" | Where-Object { $_ -notmatch '^\s*--' }) -join "`n"

Assert-True ($code -cmatch "CREATE ROLE %I LOGIN NOSUPERUSER NOCREATEDB NOCREATEROLE NOREPLICATION") 'role is created LOGIN with no superuser/createdb/createrole/replication'
Assert-True ($code -cnotmatch '\b(SUPERUSER|CREATEDB|CREATEROLE|REPLICATION|BYPASSRLS)\b') 'no privileged role attribute is ever granted'
Assert-True ($code -notmatch '(?i)\bALTER\s+(ROLE|USER)\b|\bWITH\s+PASSWORD\b|\bPASSWORD\s+''') 'the script never sets or changes a password or an existing role'
Assert-True ($code -cmatch 'rolsuper' -and $code -cmatch 'RAISE EXCEPTION') 'a superuser role is refused'
Assert-True ($code -cnotmatch '(?i)\bTO\s+PUBLIC\b|WITH GRANT OPTION|ALL PRIVILEGES') 'nothing is granted to PUBLIC, with grant option, or as ALL PRIVILEGES'

$allowedPrivileges = @('CONNECT', 'USAGE', 'SELECT', 'INSERT', 'UPDATE', 'DELETE')
$grants = [regex]::Matches($code, '\bGRANT\s+([A-Z, ]+?)\s+ON\b')
Assert-True ($grants.Count -eq 6) "exactly six GRANT statements (connect, schema usage, tables, sequences, default tables, default sequences); found $($grants.Count)"
foreach ($grant in $grants) {
    foreach ($privilege in ($grant.Groups[1].Value -split ',' | ForEach-Object { $_.Trim() })) {
        Assert-True ($allowedPrivileges -contains $privilege) "granted privilege '$privilege' is within the least-privilege set"
    }
}
Assert-True ($code -cmatch 'REVOKE INSERT, UPDATE, DELETE ON TABLE public\."__EFMigrationsHistory" FROM %I') 'the application role cannot write the EF migration history'

# --- 2. Grant-ApplicationRole.ps1 uses the shared SQL and validates identifiers first ----------------------------------
$grantText = [IO.File]::ReadAllText($grantPath)
Assert-True ($grantText -cnotmatch '\bGRANT\b') 'Grant-ApplicationRole.ps1 carries no inline GRANT SQL that could drift from the shared file'
Assert-True ($grantText.Contains('grant_application_role.sql')) 'Grant-ApplicationRole.ps1 reads the shared SQL file'
Expect-Failure { & $grantPath -DatabaseName 'bad;name' } 'unsafe database name rejected before any connection' 'Invalid identifier'
Expect-Failure { & $grantPath -DatabaseName 'k01_role_test' -AppRole 'bad name' } 'unsafe role name rejected before any connection' 'Invalid identifier'

# --- 3. Apply-Migrations.ps1: the grant step is opt-in, validated early and ordered after the migration ---------------
$tokens = $null; $errors = $null
$ast = [System.Management.Automation.Language.Parser]::ParseFile($applyPath, [ref]$tokens, [ref]$errors)
Assert-True ($errors.Count -eq 0) 'Apply-Migrations.ps1 parses'
$grantSwitch = $ast.ParamBlock.Parameters | Where-Object { $_.Name.VariablePath.UserPath -eq 'GrantApplicationRole' }
Assert-True ($null -ne $grantSwitch -and $grantSwitch.StaticType.FullName -eq 'System.Management.Automation.SwitchParameter' -and $null -eq $grantSwitch.DefaultValue) '-GrantApplicationRole is a switch without a default, so it is off unless the operator asks'
$roleParameter = $ast.ParamBlock.Parameters | Where-Object { $_.Name.VariablePath.UserPath -eq 'ApplicationRole' }
Assert-True ($null -ne $roleParameter -and $roleParameter.DefaultValue.Value -ceq 'gcms_app') '-ApplicationRole defaults to gcms_app'

$applyText = [IO.File]::ReadAllText($applyPath)
$validationAt = $applyText.IndexOf("Invalid -ApplicationRole", [StringComparison]::Ordinal)
$bundleAt = $applyText.IndexOf('& $bundle', [StringComparison]::Ordinal)
$grantAt = $applyText.IndexOf('Join-Path $PSScriptRoot "Grant-ApplicationRole.ps1"', [StringComparison]::Ordinal)
Assert-True ($validationAt -ge 0 -and $bundleAt -gt $validationAt -and $grantAt -gt $bundleAt) 'role name is validated, then migrations run, then the role is granted (in that order)'

$connection = 'Host=127.0.0.1;Port=1;Database=k01_role_test;Username=migration_owner;Password=never-used-secret'
$envNames = 'GAMINGCAFE_MIGRATIONS_CONNECTION', 'GAMINGCAFE_EXPECTED_MIGRATION_DATABASE', 'GAMINGCAFE_ISOLATED_TARGET_ONLY'
$savedEnv = @{}; foreach ($name in $envNames) { $savedEnv[$name] = [Environment]::GetEnvironmentVariable($name); Remove-Item "Env:$name" -ErrorAction SilentlyContinue }
try {
    Expect-Failure { & $applyPath -ConnectionString $connection -ExpectedDatabase 'k01_role_test' -GrantApplicationRole -ApplicationRole 'bad;name' } 'unsafe runtime role name rejected before the database is contacted' 'Invalid -ApplicationRole'
    Expect-Failure { & $applyPath -ConnectionString $connection -ExpectedDatabase 'k01_role_test' -GrantApplicationRole -ApplicationRole 'migration_owner' } 'runtime role equal to the migration login rejected' 'must differ'
    Assert-True ($null -eq [Environment]::GetEnvironmentVariable('GAMINGCAFE_MIGRATIONS_CONNECTION')) 'rejection happened before any migration environment was assigned'

    # Control: a valid role name gets past the new checks (it then fails later because port 1 is not a database), so the
    # rejections above are caused by the role name and not by something else in the script.
    $laterMessage = $null
    try { & $applyPath -ConnectionString $connection -ExpectedDatabase 'k01_role_test' -GrantApplicationRole -ApplicationRole 'gcms_app' | Out-Null } catch { $laterMessage = $_.Exception.Message }
    Assert-True ($null -ne $laterMessage -and $laterMessage -notmatch 'Invalid -ApplicationRole|must differ') 'a valid runtime role name passes the early checks'
    Assert-True ($laterMessage -notmatch 'never-used-secret') 'the failure message never contains the password'
}
finally {
    foreach ($name in $envNames) { if ($null -eq $savedEnv[$name]) { Remove-Item "Env:$name" -ErrorAction SilentlyContinue } else { [Environment]::SetEnvironmentVariable($name, $savedEnv[$name]) } }
}

# --- 4. The release package ships the script and the SQL it needs, and the installer tells the operator -----------------
$releaseText = [IO.File]::ReadAllText((Join-Path $deployScripts 'Build-ProductionRelease.ps1'))
Assert-True ($releaseText.Contains("'Server\Scripts\Grant-ApplicationRole.ps1'") -and $releaseText.Contains("'Server\Database\Scripts\maintenance\grant_application_role.sql'")) 'release build requires Grant-ApplicationRole.ps1 and its SQL file'
$installText = [IO.File]::ReadAllText((Join-Path $deployScripts 'Install-Server.ps1'))
Assert-True ($installText.Contains('-GrantApplicationRole')) 'installer tells the operator how to create the least-privilege role'
