<#
.SYNOPSIS
    Local development helper for the DEV-MAN-05..08 work: fixes readiness, runs the PostgreSQL
    integration tests on a separate test database, restarts the API on the current build and
    loads demo device data through the real API.
.DESCRIPTION
    Passwords are read with Read-Host -AsSecureString and kept only in this process's memory and
    environment (inherited by the API and simulator it starts). Nothing secret is written to disk.
    The JWT signing key is random per run, so staff must sign in again after a restart.
    For local development only - never point it at a production database.
#>
[CmdletBinding()]
param(
    [string]$DbHost = 'localhost',
    [int]$DbPort = 5433,
    [string]$DbUser = 'postgres',
    [string]$Database = 'GamingCafeDB',
    [string]$TestDatabase = 'gamingcafedb_integrationtest',
    [string]$ApiUrl = 'http://localhost:5268',
    [string]$AdminUser = 'admin',
    [string]$DemoPrefix = 'GCMS-DEMO',
    [string]$EvidenceDir = 'C:\Company_Projects\GCMS_DEV-MAN_Assigned_Work_Report\evidence',
    [switch]$SkipIntegrationTests,
    [switch]$SkipDemoData,
    [switch]$SkipApiRestart
)
# Native tools (psql, dotnet) write notices to stderr; failures are detected by exit code instead.
$ErrorActionPreference = 'Continue'
$env:PGOPTIONS = '-c client_min_messages=warning'
$repo = (Resolve-Path (Join-Path $PSScriptRoot '..\..')).Path
$psql = 'C:\Program Files\PostgreSQL\17\bin\psql.exe'
New-Item -ItemType Directory -Force -Path $EvidenceDir | Out-Null

function ConvertTo-Plain([Security.SecureString]$s) {
    $p = [Runtime.InteropServices.Marshal]::SecureStringToBSTR($s)
    try { [Runtime.InteropServices.Marshal]::PtrToStringBSTR($p) } finally { [Runtime.InteropServices.Marshal]::ZeroFreeBSTR($p) }
}
# Windows PowerShell 5.1 Tee-Object writes UTF-16; evidence files are saved as UTF-8 instead.
function Save-Evidence([string]$name) { process { $_; $_ | Out-File -FilePath (Join-Path $EvidenceDir $name) -Append -Encoding utf8 } }
function Write-Step([string]$t) { Write-Host "`n=== $t ===" -ForegroundColor Cyan }
function Invoke-Psql([string]$db, [string[]]$extra) {
    & $psql -v ON_ERROR_STOP=1 -h $DbHost -p $DbPort -U $DbUser -d $db @extra
    if ($LASTEXITCODE -ne 0) { throw "psql failed on $db ($($extra -join ' '))" }
}

$dbPassword = ConvertTo-Plain (Read-Host "PostgreSQL password for '$DbUser' on ${DbHost}:$DbPort" -AsSecureString)
$env:PGPASSWORD = $dbPassword
function Get-ConnectionString([string]$db) { "Host=$DbHost;Port=$DbPort;Database=$db;Username=$DbUser;Password=$dbPassword" }

try {
    Write-Step '1. Readiness fix: record EF migration history on the development database'
    Remove-Item (Join-Path $EvidenceDir '01_baseline_ef_history.txt'), (Join-Path $EvidenceDir '02_integration_tests_postgresql.txt') -ErrorAction SilentlyContinue
    Invoke-Psql $Database @('-q', '-f', (Join-Path $repo 'Database\Scripts\10_baseline_ef_migration_history.sql')) | Save-Evidence '01_baseline_ef_history.txt'

    $env:ASPNETCORE_ENVIRONMENT = 'Development'
    $bytes = New-Object byte[] 48; [Security.Cryptography.RandomNumberGenerator]::Create().GetBytes($bytes)
    $env:Jwt__SecretKey = [Convert]::ToBase64String($bytes)

    if (-not $SkipIntegrationTests) {
        Write-Step "2. PostgreSQL integration tests on the separate database '$TestDatabase'"
        # Lower-case name only: Windows PowerShell 5.1 drops embedded double quotes when calling
        # native programs, so a quoted mixed-case name would be created in lower case by PostgreSQL.
        if ($TestDatabase -cnotmatch '^[a-z_][a-z0-9_]*$') { throw "-TestDatabase must be lower case letters, digits and _ only." }
        $exists = & $psql -h $DbHost -p $DbPort -U $DbUser -d postgres -tAc "SELECT 1 FROM pg_database WHERE datname = '$TestDatabase'"
        if ($exists -ne '1') { Invoke-Psql 'postgres' @('-q', '-c', "CREATE DATABASE $TestDatabase") }
        # Apply the schema when the database is empty (also repairs a database created by an interrupted run).
        $tables = & $psql -h $DbHost -p $DbPort -U $DbUser -d $TestDatabase -tAc "SELECT count(*) FROM information_schema.tables WHERE table_schema = 'public'"
        if ([int]$tables -eq 0) {
            foreach ($s in 'Database\Scripts\01_schema.sql', 'Database\Seeds\03_roles_permissions.sql',
                           'Database\Scripts\04_business_session_schema.sql', 'Database\Scripts\05_command_types_patch.sql',
                           'Database\Scripts\06_remove_tax_default.sql', 'Database\Scripts\07_invoice_tax_snapshot.sql',
                           'Database\Scripts\08_notification_outbox_and_maintenance.sql', 'Database\Scripts\09_pricing_snapshot_and_quotes.sql',
                           'Database\Scripts\10_baseline_ef_migration_history.sql') {
                Invoke-Psql $TestDatabase @('-q', '-f', (Join-Path $repo $s)) | Out-Null
                Write-Host "  OK  $s"
            }
        }
        $env:ConnectionStrings__DefaultConnection = Get-ConnectionString $TestDatabase
        # Tests\IntegrationTests is the project in GamingCafe.sln. Tests\GamingCafe.IntegrationTests is an
        # obsolete copy that still references the removed src\ folder and does not compile.
        dotnet test (Join-Path $repo 'Tests\IntegrationTests\GamingCafe.IntegrationTests.csproj') --logger 'console;verbosity=normal' 2>&1 |
            ForEach-Object { "$_" } | Save-Evidence '02_integration_tests_postgresql.txt' |
            Select-String -Pattern 'Passed |Failed |Total tests|Passed!|Failed!'
    }

    if (-not $SkipApiRestart) {
    Write-Step "3. Restart the API on the current build at $ApiUrl"
    $env:ConnectionStrings__DefaultConnection = Get-ConnectionString $Database
    Push-Location $repo
    try { dotnet build (Join-Path $repo 'backend\GamingCafeApi\GamingCafe.Api.csproj') -c Debug -v quiet | Out-Null } finally { Pop-Location }
    if ($LASTEXITCODE -ne 0) { throw 'API build failed.' }
    Get-Process -Name 'GamingCafe.Api' -ErrorAction SilentlyContinue | ForEach-Object {
        Write-Host "  Stopping old API process $($_.Id) ($($_.Path))"; Stop-Process -Id $_.Id -Force -ErrorAction Stop
    }
    Start-Sleep -Seconds 2
    $apiDir = Join-Path $repo 'backend\GamingCafeApi'
    $api = Start-Process -FilePath (Join-Path $apiDir 'bin\Debug\net10.0\GamingCafe.Api.exe') -ArgumentList '--urls', $ApiUrl `
        -WorkingDirectory $apiDir -WindowStyle Hidden -PassThru `
        -RedirectStandardOutput (Join-Path $EvidenceDir '03_api_runtime.log') -RedirectStandardError (Join-Path $EvidenceDir '03_api_runtime_errors.log')
    $healthy = $false
    for ($i = 0; $i -lt 30 -and -not $healthy; $i++) {
        Start-Sleep -Seconds 1
        try { $h = Invoke-RestMethod "$ApiUrl/api/health" -TimeoutSec 3 -ErrorAction Stop; $healthy = $h.status -eq 'Healthy' } catch { }
    }
    if (-not $healthy) { throw "API did not become healthy. See $EvidenceDir\03_api_runtime_errors.log" }
    $ready = try { (Invoke-RestMethod "$ApiUrl/api/health/ready" -TimeoutSec 5 -ErrorAction Stop).status } catch { "NotReady ($($_.Exception.Response.StatusCode.value__))" }
    "API PID $($api.Id) | health: Healthy | ready: $ready | $(Get-Date -Format o)" |
        Out-File -FilePath (Join-Path $EvidenceDir '03_api_health.txt') -Encoding utf8
    Get-Content (Join-Path $EvidenceDir '03_api_health.txt')
    }

    if (-not $SkipDemoData) {
        Write-Step '4. Demo device data through the real API (Device Simulator, scenario demo-data)'
        $env:GCMS_ADMIN_PASSWORD = ConvertTo-Plain (Read-Host "Admin password for '$AdminUser' (GCMS sign-in)" -AsSecureString)
        $simLog = Join-Path $EvidenceDir '04_demo_data_run.txt'
        $sim = Start-Process -FilePath 'dotnet' -WindowStyle Hidden -PassThru -RedirectStandardOutput $simLog -RedirectStandardError (Join-Path $EvidenceDir '04_demo_data_errors.txt') -ArgumentList @(
            'run', '--project', (Join-Path $repo 'Tools\GamingCafe.DeviceSimulator\GamingCafe.DeviceSimulator.csproj'), '--',
            '--server', $ApiUrl, '--scenario', 'demo-data', '--prefix', $DemoPrefix, '--interval', '5', '--admin-user', $AdminUser, '--run-seconds', '7200')
        Start-Sleep -Seconds 3
        Remove-Item Env:GCMS_ADMIN_PASSWORD -ErrorAction SilentlyContinue
        for ($i = 0; $i -lt 120; $i++) {
            Start-Sleep -Seconds 2
            $log = Get-Content $simLog -Raw -ErrorAction SilentlyContinue
            if ($log -match '\[RESULT\]' -or $sim.HasExited) { break }
        }
        Get-Content $simLog
        Write-Host "  Simulator PID $($sim.Id) keeps 3 demo PCs online for 2 hours (stop it with Stop-Process -Id $($sim.Id))."
    }
    Write-Host "`nDone. Sign in again at http://localhost:5173 (the API restarted with a new signing key)." -ForegroundColor Green
}
finally {
    foreach ($v in 'PGPASSWORD', 'PGOPTIONS', 'ConnectionStrings__DefaultConnection', 'Jwt__SecretKey', 'GCMS_ADMIN_PASSWORD') {
        Remove-Item "Env:$v" -ErrorAction SilentlyContinue
    }
    $dbPassword = $null
}
