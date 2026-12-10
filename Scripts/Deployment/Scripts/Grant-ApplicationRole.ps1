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

$sql = @'
\set ON_ERROR_STOP 1
SELECT set_config('gcms.app_role', :'app_role', false), set_config('gcms.db_name', current_database(), false);
DO $grant$
DECLARE r text := current_setting('gcms.app_role');
BEGIN
    IF NOT EXISTS (SELECT 1 FROM pg_roles WHERE rolname = r) THEN
        EXECUTE format('CREATE ROLE %I LOGIN NOSUPERUSER NOCREATEDB NOCREATEROLE NOREPLICATION', r);
        RAISE NOTICE 'Created role %; set its password from the secret store (\password %).', r, r;
    END IF;
    IF (SELECT rolsuper FROM pg_roles WHERE rolname = r) THEN
        RAISE EXCEPTION 'Role % is a superuser; refusing to treat it as the least-privilege application role.', r;
    END IF;
    EXECUTE format('GRANT CONNECT ON DATABASE %I TO %I', current_setting('gcms.db_name'), r);
    EXECUTE format('GRANT USAGE ON SCHEMA public TO %I', r);
    EXECUTE format('GRANT SELECT, INSERT, UPDATE, DELETE ON ALL TABLES IN SCHEMA public TO %I', r);
    EXECUTE format('GRANT USAGE, SELECT ON ALL SEQUENCES IN SCHEMA public TO %I', r);
    EXECUTE format('ALTER DEFAULT PRIVILEGES IN SCHEMA public GRANT SELECT, INSERT, UPDATE, DELETE ON TABLES TO %I', r);
    EXECUTE format('ALTER DEFAULT PRIVILEGES IN SCHEMA public GRANT USAGE, SELECT ON SEQUENCES TO %I', r);
END
$grant$;
SELECT 'tables with SELECT: ' || count(*) FILTER (WHERE has_table_privilege(current_setting('gcms.app_role'), c.oid, 'SELECT'))
    || '/' || count(*) FROM pg_class c WHERE c.relnamespace = 'public'::regnamespace AND c.relkind = 'r';
SELECT 'sequences with USAGE: ' || count(*) FILTER (WHERE has_sequence_privilege(current_setting('gcms.app_role'), c.oid, 'USAGE'))
    || '/' || count(*) FROM pg_class c WHERE c.relnamespace = 'public'::regnamespace AND c.relkind = 'S';
'@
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
