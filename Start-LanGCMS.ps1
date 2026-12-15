<#
.SYNOPSIS
    Two-PC operation from the source checkout: Backend on the approved LAN HTTPS endpoint, Admin dashboard on this PC.
.DESCRIPTION
    Requires Backend\.env and Frontend\.env in LAN mode (.\Configure-GCMS.ps1 -Mode Lan) and an approved server certificate
    (GCMS Server Certificate Manager). Before anything starts it verifies:
      - the approved binding: certificate present and unexpired, name/SAN match, private key usable by this account,
        hostname/LAN address unchanged (the same checks the Certificate Manager uses);
      - Backend\appsettings.LanTls.json matches the binding (the Backend refuses a mismatch as well);
      - Frontend\.env points at the same endpoint and its trust file is the approved public certificate;
      - the ports are free.
    It then starts the Backend, waits for https://<host>:<port>/api/health/ready with full certificate validation, starts
    Vite with NODE_EXTRA_CA_CERTS set to the public certificate (certificate validation stays on), and verifies the proxy.
    The database is whatever the Backend is configured for (user-secrets or Backend\.env); this script never changes it.
    -VerifyLogin (Get-Credential) also signs in through the proxy and checks the authenticated SignalR route.
    Stop with .\Stop-LanGCMS.ps1 (only processes recorded by this script are stopped).
#>
[CmdletBinding()]
param([switch]$SkipBuild, [pscredential]$VerifyLogin)
Set-StrictMode -Version Latest
$ErrorActionPreference = 'Stop'
$root = $PSScriptRoot
$scripts = Join-Path $root 'Scripts\Deployment\Scripts'
. (Join-Path $root 'Scripts\Tools\Dev\GcmsDevHelpers.ps1')
$stateFile = Join-Path $root '.local\gcms-lan-processes.json'
if (Test-Path -LiteralPath $stateFile) { throw 'A previous LAN run is recorded. Run .\Stop-LanGCMS.ps1 first.' }
if (Test-Path -LiteralPath (Join-Path $root '.local\gcms-local-processes.json')) { throw 'A local run is recorded. Run .\Stop-LocalGCMS.ps1 first.' }
if ($env:NODE_TLS_REJECT_UNAUTHORIZED -eq '0') { throw 'NODE_TLS_REJECT_UNAUTHORIZED=0 is set in this shell. Remove it: GCMS never disables certificate validation.' }

$backendEnv = Read-GcmsEnvFile (Join-Path $root 'Backend\.env')
$frontendEnv = Read-GcmsEnvFile (Join-Path $root 'Frontend\.env')
if ($backendEnv['GCMS_TLS_MODE'] -ne 'LanCertificate') { throw 'Backend\.env is not in LAN mode. Run .\Configure-GCMS.ps1 -Mode Lan first.' }
$serverHost = $backendEnv['GCMS_SERVER_HOST']
if (-not $serverHost) { throw 'GCMS_SERVER_HOST is missing from Backend\.env. Run .\Configure-GCMS.ps1 -Mode Lan.' }
$port = if ($backendEnv['GCMS_BACKEND_HTTPS_PORT']) { [int]$backendEnv['GCMS_BACKEND_HTTPS_PORT'] } else { 5022 }
$frontendPort = if ($frontendEnv['VITE_DEV_PORT']) { [int]$frontendEnv['VITE_DEV_PORT'] } else { 5173 }
$api = "https://${serverHost}:$port"
$ui = "http://127.0.0.1:$frontendPort"
if ([string]$frontendEnv['VITE_DEV_PROXY_TARGET'] -ine $api) {
    throw "Frontend\.env proxies to '$($frontendEnv['VITE_DEV_PROXY_TARGET'])' but the Backend endpoint is $api. Run .\Configure-GCMS.ps1 -Mode Lan so both files agree."
}
$trustPem = [string]$frontendEnv['GCMS_NODE_EXTRA_CA_CERTS']
if (-not $trustPem -or -not (Test-Path -LiteralPath $trustPem -PathType Leaf)) {
    throw 'Frontend\.env has no usable GCMS_NODE_EXTRA_CA_CERTS (the approved public certificate for Node). Run .\Configure-GCMS.ps1 -Mode Lan.'
}

# Approved binding: the same readiness checks as the Certificate Manager and the Windows service launcher.
$bindingFile = Join-Path $env:ProgramData 'GamingCafe\Certs\approved-lan-binding.json'
if (-not (Test-Path -LiteralPath $bindingFile -PathType Leaf)) { throw 'No approved LAN certificate binding. Open the GCMS Server Certificate Manager as an administrator and configure the server.' }
$binding = Get-Content -LiteralPath $bindingFile -Raw | ConvertFrom-Json
if ([string]$binding.Host -ine $serverHost -or [int]$binding.Port -ne $port) {
    throw "Backend\.env uses ${serverHost}:$port but the approved certificate binding is $($binding.Host):$($binding.Port). Change the endpoint in the Certificate Manager (or Invoke-GcmsCertificateLifecycle.ps1 -Action ChangeEndpoint), then rerun .\Configure-GCMS.ps1 -Mode Lan."
}
. (Join-Path $scripts 'GcmsServerCertificateHelpers.ps1')
. (Join-Path $scripts 'Test-LanCertificate.ps1')
$readiness = Test-GcmsServerStartupReadiness -Binding $binding
foreach ($warning in $readiness.Warnings) { Write-Warning $warning }
if ($readiness.Problems.Count -gt 0) { throw ("The approved HTTPS configuration is not usable:`n - " + ($readiness.Problems -join "`n - ")) }
$lanTlsFile = Join-Path $root 'Backend\appsettings.LanTls.json'
$approval = if (Test-Path -LiteralPath $lanTlsFile -PathType Leaf) { (Get-Content -LiteralPath $lanTlsFile -Raw | ConvertFrom-Json).LanTls } else { $null }
if (-not $approval -or [string]$approval.Thumbprint -ine [string]$binding.Thumbprint -or [string]$approval.Host -ine [string]$binding.Host -or [int]$approval.Port -ne [int]$binding.Port) {
    throw ("Backend\appsettings.LanTls.json does not match the approved binding. Synchronise it:`n  & '$scripts\Invoke-GcmsCertificateLifecycle.ps1' -Action Sync -AdministratorAuthorized")
}
$pemSha = Get-GcmsCertificateFileSha256 -Path $trustPem
if ($pemSha -ne ([string]$binding.Sha256).ToUpperInvariant()) { throw "$trustPem is not the approved server certificate. Run .\Configure-GCMS.ps1 -Mode Lan to export it again." }
if ($backendEnv['GCMS_SERVER_IP']) {
    $local = @(Get-NetIPAddress -AddressFamily IPv4 -ErrorAction SilentlyContinue | ForEach-Object { $_.IPAddress })
    if ($local -notcontains $backendEnv['GCMS_SERVER_IP']) { throw "GCMS_SERVER_IP $($backendEnv['GCMS_SERVER_IP']) is not on any adapter of this PC (the network changed). Run .\Configure-GCMS.ps1 -Mode Lan." }
}
"[OK] Approved certificate $($binding.Thumbprint) for $api; trust file verified."

$node = (Get-Command node.exe -ErrorAction Stop).Source
if ([int]((& $node --version).TrimStart('v').Split('.')[0]) -lt 24) { throw 'Node 24 or later is required.' }
$vite = Join-Path $root 'Frontend\node_modules\vite\bin\vite.js'
if (-not (Test-Path -LiteralPath $vite)) { throw 'Frontend dependencies are missing: cd Frontend; npm ci' }
foreach ($p in @($port, $frontendPort)) {
    if (Get-NetTCPConnection -State Listen -LocalPort $p -ErrorAction SilentlyContinue) { throw "Port $p is already in use (is the Backend service or another run active?)." }
}
if (-not $SkipBuild) {
    & dotnet build (Join-Path $root 'Backend\GamingCafe.Api.csproj') --nologo -v q
    if ($LASTEXITCODE -ne 0) { throw 'Backend build failed.' }
}

$logDir = Join-Path $root ('.local\logs\lan-' + (Get-Date -Format 'yyyyMMdd-HHmmss'))
New-Item -ItemType Directory -Path $logDir -Force | Out-Null
# The Backend reads Backend\.env itself. Clear variables that would override it; the database connection is left alone.
$clean = @{ GCMS_CONFIG_DIR = $null; ASPNETCORE_ENVIRONMENT = $null; DOTNET_ENVIRONMENT = $null; ASPNETCORE_URLS = $null; LanTls__Enabled = $null; UseInMemoryDatabase = $null }
try {
    $backend = Start-GcmsRecordedProcess -FilePath (Join-Path $root 'Backend\bin\Debug\net10.0\GamingCafe.Api.exe') -WorkingDirectory (Join-Path $root 'Backend') `
        -LogDirectory $logDir -Kind 'backend' -StateFile $stateFile -Environment $clean
    $null = Wait-GcmsUrl -Url "$api/api/health/ready" -Process $backend -TimeoutSec 120 -LogDirectory $logDir
    "[OK] Backend $api (certificate validated by Windows for $serverHost)"
    $frontend = Start-GcmsRecordedProcess -FilePath $node -Arguments @($vite, '--host', '127.0.0.1') -WorkingDirectory (Join-Path $root 'Frontend') `
        -LogDirectory $logDir -Kind 'frontend' -StateFile $stateFile -Environment @{ NODE_EXTRA_CA_CERTS = $trustPem; NODE_OPTIONS = $null }
    $null = Wait-GcmsUrl -Url "$ui/" -Process $frontend -TimeoutSec 60 -LogDirectory $logDir
    $proxy = Invoke-GcmsHttp -Url "$ui/api/health"
    if ($proxy.Code -ne 200) { throw "The Vite proxy did not reach $api (HTTP $($proxy.Code) $($proxy.Error)). Logs: $logDir" }
    "[OK] Admin Dashboard http://localhost:$frontendPort (proxy to $api verified; Node trusts only the approved certificate added)"
    if ($VerifyLogin) {
        $check = Test-GcmsBackendLogin -Origin $ui -Username $VerifyLogin.UserName -Password $VerifyLogin.GetNetworkCredential().Password
        "[$(if ($check.Login -eq 200) { 'OK' } else { 'FAIL' })] Login through the proxy: HTTP $($check.Login)"
        "[$(if ($check.SignalR -eq 200) { 'OK' } else { 'FAIL' })] SignalR negotiate: HTTP $($check.SignalR)"
    }
    $resolution = Get-GcmsHostResolution -HostName $serverHost -PreferredIp $backendEnv['GCMS_SERVER_IP']
    if ($resolution.Status -ne 'Clear') { Write-Warning "'$serverHost' resolves to $($resolution.Text) [$($resolution.Status)]; gaming PCs may get an unreachable address. See .\Test-GCMSConfiguration.ps1 for the supported fixes." }
    $coverage = Get-GcmsFirewallCoverage -Port $port -InterfaceAlias $(if ($resolution.Selected) { $resolution.Selected.Adapter } else { $null }) `
        -Program (Join-Path $root 'Backend\bin\Debug\net10.0\GamingCafe.Api.exe')
    if ($coverage.Status -ne 'Open') { Write-Warning "The firewall does not admit TCP $port to the Backend on this network ($($coverage.Status), network $($coverage.Category)): gaming PCs cannot connect. Fix: .\Configure-GCMS.ps1 -Mode Lan -ConfigureFirewall (administrator)." }
    elseif ($coverage.Broad.Count -gt 0) { Write-Warning "TCP $port is reachable only through $($coverage.Broad -join ', '), which admits any address. Prefer .\Configure-GCMS.ps1 -Mode Lan -ConfigureFirewall." }
    $certificate = Get-Item -LiteralPath ('Cert:\LocalMachine\My\' + [string]$binding.Thumbprint)
    ''
    'Gaming PC setup values (GamingCafe.ClientSetup.exe > Server page):'
    "  Server host      $serverHost"
    "  Port             $port"
    "  Certificate      $(Join-Path $env:ProgramData 'GamingCafe\Certs\gcms-lan-server.cer') (public certificate only)"
    "  PAIRING CODE     $(Get-GcmsPairingCode -Sha256 ([string]$binding.Sha256))   (Setup: Get certificate from server > type the code > Trust server)"
    "  SHA-256          $($binding.Sha256)"
    "  Valid until      $($certificate.NotAfter.ToString('yyyy-MM-dd'))"
    $setup = Get-GcmsLatestClientSetup -RepositoryRoot $root
    "  Client Setup     $(if ($setup) { $setup } else { 'not built yet (Scripts\Deployment\Scripts\Build-ProductionRelease.ps1)' })"
    "Logs: $logDir"
    'Stop: .\Stop-LanGCMS.ps1'
} catch {
    Stop-GcmsRecordedProcesses -StateFile $stateFile | Out-Null
    throw
}
