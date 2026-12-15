# Unit checks for the pure functions of Test-GCMSConfiguration.ps1 (Windows PowerShell 5.1, no Pester dependency).
Set-StrictMode -Version Latest
$ErrorActionPreference = 'Stop'
$repo = Resolve-Path (Join-Path $PSScriptRoot '..\..')
$env:GCMS_TEST_CONFIGURATION_FUNCTIONS_ONLY = '1'
try { . (Join-Path $repo 'Test-GCMSConfiguration.ps1') } finally { Remove-Item Env:GCMS_TEST_CONFIGURATION_FUNCTIONS_ONLY }

$failures = 0; $count = 0
function Assert-That([bool]$Condition, [string]$Name) {
    $script:count++
    if ($Condition) { Write-Host "[PASS] $Name" } else { Write-Host "[FAIL] $Name" -ForegroundColor Red; $script:failures++ }
}
function Find([object[]]$Findings, [string]$Check) { @($Findings | Where-Object Check -eq $Check) | Select-Object -First 1 }

$local = @{ GCMS_ENVIRONMENT = 'Development'; GCMS_TLS_MODE = 'DevelopmentCertificate'; GCMS_SERVER_HOST = 'localhost'; GCMS_BACKEND_HTTPS_PORT = '7071' }
$localFrontend = @{ VITE_DEV_PORT = '5173'; VITE_DEV_PROXY_TARGET = 'https://localhost:7071' }
$f = @(Get-GcmsEnvironmentFindings -BackendEnv $local -FrontendEnv $localFrontend)
Assert-That ((Find $f 'Backend\.env').Status -eq 'PASS') 'Local profile: Backend\.env PASS'
Assert-That ((Find $f 'Frontend proxy target').Status -eq 'PASS') 'Local profile: proxy target matches https://localhost:7071'
Assert-That ((Find $f 'Browser-visible variables').Status -eq 'PASS') 'Local profile: no secret VITE_ variables'
Assert-That (@($f | Where-Object Status -eq 'FAIL').Count -eq 0) 'Local profile: no failures'

$f = @(Get-GcmsEnvironmentFindings -BackendEnv @{} -FrontendEnv @{} -BackendFileExists $false)
Assert-That ($f.Count -eq 1 -and $f[0].Status -eq 'NOT CONFIGURED') 'Missing Backend\.env -> NOT CONFIGURED'

$f = @(Get-GcmsEnvironmentFindings -BackendEnv $local -FrontendEnv @{ VITE_DEV_PROXY_TARGET = 'https://192.168.29.98:5022' })
Assert-That ((Find $f 'Frontend proxy target').Status -eq 'ACTION REQUIRED') 'Stale proxy target (old LAN IP) -> ACTION REQUIRED'

$f = @(Get-GcmsEnvironmentFindings -BackendEnv $local -FrontendEnv $localFrontend -FrontendLocalEnv @{ VITE_DEV_PROXY_TARGET = 'https://172.20.10.3:5022' })
Assert-That ((Find $f 'Frontend .env.local').Status -eq 'FAIL') '.env.local overriding the endpoint -> FAIL'
$f = @(Get-GcmsEnvironmentFindings -BackendEnv $local -FrontendEnv $localFrontend -FrontendLocalEnv @{ VITE_APP_NAME = 'Cafe' })
Assert-That ((Find $f 'Frontend .env.local').Status -eq 'INFO') '.env.local without endpoint keys -> INFO'

$f = @(Get-GcmsEnvironmentFindings -BackendEnv $local -FrontendEnv (@{ VITE_JWT_SECRET = 'x' } + $localFrontend))
Assert-That ((Find $f 'Browser-visible variables').Status -eq 'FAIL') 'VITE_JWT_SECRET -> FAIL'
$f = @(Get-GcmsEnvironmentFindings -BackendEnv $local -FrontendEnv (@{ VITE_DB = 'Host=x;Password=y' } + $localFrontend))
Assert-That ((Find $f 'Browser-visible variables').Status -eq 'FAIL') 'VITE_ value containing a connection password -> FAIL'
Assert-That (-not ((Find $f 'Browser-visible variables').Detail -match 'Password=y')) 'The secret value itself is never echoed'

$f = @(Get-GcmsEnvironmentFindings -BackendEnv (@{ GCMS_ENVIRONMENT = 'Production' } + @{ GCMS_TLS_MODE = 'DevelopmentCertificate' }) -FrontendEnv $localFrontend)
Assert-That ((Find $f 'Development certificate mode').Status -eq 'FAIL') 'DevelopmentCertificate outside Development -> FAIL'
$f = @(Get-GcmsEnvironmentFindings -BackendEnv @{ GCMS_TLS_MODE = 'Insecure' } -FrontendEnv @{})
Assert-That ((Find $f 'Backend TLS mode').Status -eq 'FAIL') 'Unknown TLS mode -> FAIL'

$lan = @{ GCMS_ENVIRONMENT = 'Development'; GCMS_TLS_MODE = 'LanCertificate'; GCMS_SERVER_HOST = 'GCMS-SERVER'; GCMS_BACKEND_HTTPS_PORT = '5022' }
$f = @(Get-GcmsEnvironmentFindings -BackendEnv $lan -FrontendEnv @{ VITE_DEV_PROXY_TARGET = 'https://gcms-server:5022' })
Assert-That ((Find $f 'Frontend proxy target').Status -eq 'PASS') 'LAN: host comparison is case-insensitive'
Assert-That ((Find $f 'Node trust file').Status -eq 'ACTION REQUIRED') 'LAN without GCMS_NODE_EXTRA_CA_CERTS -> ACTION REQUIRED'
$f = @(Get-GcmsEnvironmentFindings -BackendEnv $lan -FrontendEnv @{ VITE_DEV_PROXY_TARGET = 'https://GCMS-SERVER:5022'; GCMS_NODE_EXTRA_CA_CERTS = 'C:\missing\trust.pem' })
Assert-That ((Find $f 'Node trust file').Status -eq 'ACTION REQUIRED') 'LAN with a missing trust file -> ACTION REQUIRED'
$f = @(Get-GcmsEnvironmentFindings -BackendEnv $local -FrontendEnv $localFrontend -ProcessNodeTls '0')
Assert-That ((Find $f 'NODE_TLS_REJECT_UNAUTHORIZED').Status -eq 'FAIL') 'NODE_TLS_REJECT_UNAUTHORIZED=0 -> FAIL'

Assert-That ((Get-GcmsPostgresExposure -ListenAddresses @('127.0.0.1', '::1')).Status -eq 'PASS') 'PostgreSQL on loopback -> PASS'
Assert-That ((Get-GcmsPostgresExposure -ListenAddresses @('0.0.0.0', '::')).Status -eq 'ACTION REQUIRED') 'PostgreSQL on all interfaces -> ACTION REQUIRED'
Assert-That ((Get-GcmsPostgresExposure -ListenAddresses @()).Status -eq 'INFO') 'No PostgreSQL listener -> INFO'

$script = Get-Content -Raw -LiteralPath (Join-Path $repo 'Test-GCMSConfiguration.ps1')
Assert-That ($script -notmatch '(Set|New|Remove)-(Item|NetFirewallRule|Content)\b' -and $script -notmatch 'Stop-(Process|Service)') 'Test-GCMSConfiguration is read-only'
$start = Get-Content -Raw -LiteralPath (Join-Path $repo 'Start-LanGCMS.ps1')
Assert-That ($start -match "NODE_EXTRA_CA_CERTS = \`$trustPem" -and $start -notmatch "NODE_TLS_REJECT_UNAUTHORIZED\s*=\s*'0'") 'Start-LanGCMS trusts only the approved certificate (no NODE_TLS_REJECT_UNAUTHORIZED=0)'
Assert-That ($start -match 'Test-GcmsServerStartupReadiness' -and $start -match 'Get-GcmsCertificateFileSha256') 'Start-LanGCMS validates the binding and the trust file before starting'
Assert-That ($start -notmatch 'ConnectionStrings__DefaultConnection\s*=') 'Start-LanGCMS never changes the database connection'

$f = @(Get-GcmsEnvironmentFindings -BackendEnv $local -FrontendEnv (@{ VITE_APP_ENVIRONMENT = 'Lan' } + $localFrontend))
Assert-That ((Find $f 'Profile consistency').Status -eq 'ACTION REQUIRED') 'a Frontend file labelled Lan next to a Local Backend file is reported'
$f = @(Get-GcmsEnvironmentFindings -BackendEnv $local -FrontendEnv (@{ VITE_APP_ENVIRONMENT = 'Local' } + $localFrontend))
Assert-That ($null -eq (Find $f 'Profile consistency')) 'matching profile labels raise nothing'

"$count checks, $failures failed"
if ($failures -gt 0) { exit 1 }
