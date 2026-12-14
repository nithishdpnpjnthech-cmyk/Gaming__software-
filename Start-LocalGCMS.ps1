<#
.SYNOPSIS
    Local development on localhost only: Backend from Backend\.env (DevelopmentCertificate mode), Vite from Frontend\.env.
    Independent of Wi-Fi/LAN IP; never uses the LAN certificate or the operational database.
.DESCRIPTION
    Requires Backend\.env in Local mode (.\Configure-GCMS.ps1 -Mode Local). Checks Node 24, the Vite install and the trusted
    .NET development certificate, builds the Backend, starts it, waits for /api/health/ready, starts Vite, then verifies the
    Vite proxy, an administrator login and the SignalR negotiate route through the proxy.
    -WithAgent      also starts the isolated development Agent (own identity/config/IPC in .local\dev-agent; power, update
                    and kiosk actions disabled). Approve it in Admin to see it online.
    -PreviewLockScreen also opens the Lock Screen in preview mode (a normal window; it never locks this PC).
    Stop everything with .\Stop-LocalGCMS.ps1 (only processes recorded by this script are stopped).
#>
[CmdletBinding()]
param([switch]$WithAgent, [switch]$PreviewLockScreen, [switch]$SkipBuild)
Set-StrictMode -Version Latest
$ErrorActionPreference = 'Stop'
$root = $PSScriptRoot
. (Join-Path $root 'Scripts\Tools\Dev\GcmsDevHelpers.ps1')
$stateFile = Join-Path $root '.local\gcms-local-processes.json'
if (Test-Path -LiteralPath $stateFile) { throw 'A previous local run is recorded. Run .\Stop-LocalGCMS.ps1 first.' }
if (Test-Path -LiteralPath (Join-Path $root '.local\gcms-lan-processes.json')) { throw 'A LAN run is recorded. Run .\Stop-LanGCMS.ps1 first.' }

$backendEnv = Read-GcmsEnvFile (Join-Path $root 'Backend\.env')
$frontendEnv = Read-GcmsEnvFile (Join-Path $root 'Frontend\.env')
if ($backendEnv['GCMS_TLS_MODE'] -ne 'DevelopmentCertificate') { throw 'Backend\.env is not in Local mode. Run .\Configure-GCMS.ps1 -Mode Local first.' }
$httpsPort = if ($backendEnv['GCMS_BACKEND_HTTPS_PORT']) { [int]$backendEnv['GCMS_BACKEND_HTTPS_PORT'] } else { 7071 }
$frontendPort = if ($frontendEnv['VITE_DEV_PORT']) { [int]$frontendEnv['VITE_DEV_PORT'] } else { 5173 }
$api = "https://localhost:$httpsPort"
$ui = "http://127.0.0.1:$frontendPort"

$node = (Get-Command node.exe -ErrorAction Stop).Source
if ([int]((& $node --version).TrimStart('v').Split('.')[0]) -lt 24) { throw 'Node 24 or later is required (it validates the development certificate from the Windows store with --use-system-ca).' }
$vite = Join-Path $root 'Frontend\node_modules\vite\bin\vite.js'
if (-not (Test-Path -LiteralPath $vite)) { throw 'Frontend dependencies are missing: cd Frontend; npm ci' }
& dotnet dev-certs https --check --trust | Out-Null
if ($LASTEXITCODE -ne 0) { throw 'Trust the ASP.NET Core development certificate once: dotnet dev-certs https --trust' }
foreach ($port in @($httpsPort, $frontendPort)) {
    if (Get-NetTCPConnection -State Listen -LocalPort $port -ErrorAction SilentlyContinue) { throw "Port $port is already in use. Stop the other program or change it with .\Configure-GCMS.ps1 -Mode Local -HttpsPort/-FrontendPort." }
}
if (-not $SkipBuild) {
    & dotnet build (Join-Path $root 'Backend\GamingCafe.Api.csproj') --nologo -v q
    if ($LASTEXITCODE -ne 0) { throw 'Backend build failed.' }
    if ($WithAgent -or $PreviewLockScreen) {
        & dotnet build (Join-Path $root 'Client\Agent\GamingCafe.ClientAgent.csproj') --nologo -v q
        & dotnet build (Join-Path $root 'Client\LockScreen\GamingCafe.LockScreen.csproj') --nologo -v q
        if ($LASTEXITCODE -ne 0) { throw 'Client build failed.' }
    }
}

$logDir = Join-Path $root ('.local\logs\local-' + (Get-Date -Format 'yyyyMMdd-HHmmss'))
New-Item -ItemType Directory -Path $logDir -Force | Out-Null
# The Backend reads Backend\.env itself; clear variables that would override it (GCMS_CONFIG_DIR at the repository root
# would also load the root .env, which points at the operational database).
$clean = @{ GCMS_CONFIG_DIR = $null; ASPNETCORE_ENVIRONMENT = $null; DOTNET_ENVIRONMENT = $null; ASPNETCORE_URLS = $null; LanTls__Enabled = $null; UseInMemoryDatabase = $null }
try {
    $backend = Start-GcmsRecordedProcess -FilePath (Join-Path $root 'Backend\bin\Debug\net10.0\GamingCafe.Api.exe') -WorkingDirectory (Join-Path $root 'Backend') `
        -LogDirectory $logDir -Kind 'backend' -StateFile $stateFile -Environment $clean
    $null = Wait-GcmsUrl -Url "$api/api/health/ready" -Process $backend -TimeoutSec 90 -LogDirectory $logDir
    "[OK] Backend $api (in-memory development database)"
    $frontend = Start-GcmsRecordedProcess -FilePath $node -Arguments @($vite, '--host', '127.0.0.1') -WorkingDirectory (Join-Path $root 'Frontend') `
        -LogDirectory $logDir -Kind 'frontend' -StateFile $stateFile -Environment @{ NODE_OPTIONS = '--use-system-ca' }
    $null = Wait-GcmsUrl -Url "$ui/" -Process $frontend -TimeoutSec 60 -LogDirectory $logDir
    $proxy = Invoke-GcmsHttp -Url "$ui/api/health"
    if ($proxy.Code -ne 200) { throw "The Vite proxy did not reach the Backend (HTTP $($proxy.Code) $($proxy.Error)). Logs: $logDir" }
    "[OK] Admin Dashboard $ui (proxy to $api verified)"
    $check = Test-GcmsBackendLogin -Origin $ui -Username 'admin' -Password 'Admin@12345'
    "[$(if ($check.Login -eq 200) { 'OK' } else { 'FAIL' })] Login through the proxy (development seed user 'admin'): HTTP $($check.Login)"
    "[$(if ($check.SignalR -eq 200) { 'OK' } else { 'FAIL' })] SignalR negotiate through the proxy: HTTP $($check.SignalR)"
    if ($WithAgent) {
        $agentDir = Join-Path $root '.local\dev-agent'
        New-Item -ItemType Directory -Path $agentDir -Force | Out-Null
        $agentConfig = Join-Path $agentDir 'agent_config.json'
        if (-not (Test-Path -LiteralPath $agentConfig)) {
            [ordered]@{ ServerHost = 'localhost'; ServerPort = $httpsPort; UseHttps = $true; DisplayName = "DEV-$env:COMPUTERNAME"; HeartbeatIntervalSeconds = 5
                        MaintenanceTimeoutMinutes = 30; TokenRefreshMarginSeconds = 180; BackendDeviceId = $null } | ConvertTo-Json | Set-Content -LiteralPath $agentConfig -Encoding UTF8
        }
        $null = Start-GcmsRecordedProcess -FilePath (Join-Path $root 'Client\Agent\bin\Debug\net10.0-windows\GamingCafe.ClientAgent.exe') -Arguments @('--dev-instance', $agentDir) `
            -WorkingDirectory $agentDir -LogDirectory $logDir -Kind 'dev-agent' -StateFile $stateFile
        "[OK] Isolated development Agent started ($agentDir). The in-memory database starts empty: approve the device in Admin > Device Approval."
    }
    if ($PreviewLockScreen) {
        $null = Start-GcmsRecordedProcess -FilePath (Join-Path $root 'Client\LockScreen\bin\Debug\net10.0-windows\GamingCafe.LockScreen.exe') -Arguments @('--preview') `
            -WorkingDirectory (Join-Path $root 'Client\LockScreen') -LogDirectory $logDir -Kind 'lockscreen-preview' -StateFile $stateFile
        '[OK] Lock Screen preview window opened (safe: it never locks this PC).'
    }
    "Logs: $logDir"
    'Stop: .\Stop-LocalGCMS.ps1'
} catch {
    Stop-GcmsRecordedProcesses -StateFile $stateFile | Out-Null
    throw
}
