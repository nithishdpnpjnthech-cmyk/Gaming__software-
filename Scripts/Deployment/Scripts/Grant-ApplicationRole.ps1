<#
.SYNOPSIS
    Creates (if missing) the Gaming Cafe application database role and grants it least-privilege access.

.DESCRIPTION
    Idempotent. Run as the database owner or an administrator after migrations, and after every restore onto a new
    server. It grants CONNECT on the database, USAGE on schema public, SELECT/INSERT/UPDATE/DELETE on all tables,
    USAGE/SELECT on all sequences, and default privileges so tables and sequences created later by the
    connected (owner) role get the same grants. The role is never a superuser and cannot create databases or roles.

    The script never sets a password. When it creates the role, set the password afterwards from the
    secret store, for example in psql:  \password gcms_app
#>
[CmdletBinding()]
param(
    [Parameter(Mandatory = $true)]
    [string]$DatabaseName,
    [string]$AppRole = "gcms_app",
    [string]$AdminUser = "postgres",
    [string]$DbHost = "localhost",
    [int]$DbPort = 5432,
    [string]$PgBinDir = ""
)

Set-StrictMode -Version Latest
$ErrorActionPreference = "Stop"

foreach ($n in @($DatabaseName, $AppRole)) {
    if ($n -notmatch '^[A-Za-z_][A-Za-z0-9_]{0,62}$') { throw "Invalid identifier: '$n'" }
}
if (-not $PgBinDir) {
    $found = Get-ChildItem "$env:ProgramFiles\PostgreSQL\*\bin\psql.exe" -ErrorAction SilentlyContinue |
        Sort-Object { [int]($_.Directory.Parent.Name -replace '\D', '') } -Descending | Select-Object -First 1
    if (-not $found) { throw "psql.exe not found. Pass -PgBinDir." }
    $PgBinDir = $found.DirectoryName
}
$psql = Join-Path $PgBinDir "psql.exe"

# The SQL lives in one place and is shared with the role-contract test (M03LeastPrivilegeRoleTests), so the script and
# the test cannot drift. Repository layout: Scripts\Deployment\Scripts -> Scripts\Database; packaged layout: Server\Scripts -> Server\Database.
$sqlFile = @((Join-Path $PSScriptRoot '..\..\Database\Scripts\maintenance\grant_application_role.sql'),
             (Join-Path $PSScriptRoot '..\Database\Scripts\maintenance\grant_application_role.sql')) |
    Where-Object { Test-Path -LiteralPath $_ -PathType Leaf } | Select-Object -First 1
if (-not $sqlFile) { throw 'grant_application_role.sql was not found next to the Database scripts.' }
$sql = "\set ON_ERROR_STOP 1`nSELECT set_config('gcms.app_role', :'app_role', false);`n" + (Get-Content -LiteralPath $sqlFile -Raw)
$file = [IO.Path]::GetTempFileName()
Set-Content -Path $file -Value $sql -Encoding ASCII
try {
    $previous = $ErrorActionPreference; $ErrorActionPreference = "Continue"
    $output = & $psql -X -q -A -t -h $DbHost -p $DbPort -U $AdminUser -d $DatabaseName -v "app_role=$AppRole" -f $file 2>&1 | ForEach-Object { "$_" }
    $code = $LASTEXITCODE
    $ErrorActionPreference = $previous
} finally { Remove-Item $file -Force -ErrorAction SilentlyContinue }
$output | ForEach-Object { Write-Host $_ }
if ($code -ne 0) { throw "Granting privileges to '$AppRole' failed (exit $code)." }
Write-Host "[OK] Role '$AppRole' has least-privilege access to '$DatabaseName'." -ForegroundColor Green
