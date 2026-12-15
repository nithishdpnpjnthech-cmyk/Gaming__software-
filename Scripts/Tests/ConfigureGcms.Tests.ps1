# Configure-GCMS.ps1: one selection writes consistent Backend and Frontend files; unmanaged settings and secrets are kept.
Set-StrictMode -Version Latest
$ErrorActionPreference = 'Stop'
$checks = 0
function Assert-True([bool]$Condition, [string]$Message) { $script:checks++; if (-not $Condition) { throw "FAILED: $Message" } }
$env:GCMS_CONFIGURE_FUNCTIONS_ONLY = '1'
try { . (Join-Path $PSScriptRoot '..\..\Configure-GCMS.ps1') } finally { Remove-Item Env:GCMS_CONFIGURE_FUNCTIONS_ONLY }

$local = New-GcmsEnvironmentProfile -Mode Local -FrontendPort 5173 -HttpPort 5268 -RepositoryRoot 'C:\repo'
Assert-True ($local.Backend['GCMS_TLS_MODE'] -eq 'DevelopmentCertificate' -and $local.Backend['GCMS_SERVER_HOST'] -eq 'localhost') 'Local mode uses the development certificate on localhost'
Assert-True ($local.Frontend['VITE_DEV_PROXY_TARGET'] -eq "https://localhost:$($local.Backend['GCMS_BACKEND_HTTPS_PORT'])") 'the Frontend proxy follows the Backend HTTPS port'
Assert-True ($local.Backend['GCMS_DATABASE_PROVIDER'] -eq 'InMemory') 'Local mode never uses the operational database'
Assert-True (-not ($local.Backend.Keys | Where-Object { $_ -match 'SERVER_IP' })) 'Local mode does not depend on a LAN IP'

$lan = New-GcmsEnvironmentProfile -Mode Lan -ServerHost 'cafe-server' -ServerIp '172.20.10.3' -FrontendPort 5173 -RepositoryRoot 'C:\repo' -TrustPem 'C:\repo\.local\tls\gcms-server-trust.pem'
Assert-True ($lan.Backend['GCMS_TLS_MODE'] -eq 'LanCertificate' -and $lan.Backend['GCMS_SERVER_IP'] -eq '172.20.10.3' -and $lan.Backend['GCMS_BACKEND_HTTPS_PORT'] -eq '5022') 'Lan mode uses the selected address and the approved certificate'
Assert-True ($lan.Frontend['VITE_DEV_PROXY_TARGET'] -eq 'https://cafe-server:5022') 'the Frontend proxies to the hostname the certificate names'
Assert-True ($lan.Frontend['GCMS_NODE_EXTRA_CA_CERTS'] -like '*gcms-server-trust.pem') 'Node gets the exported public trust certificate'
Assert-True (-not ($lan.Frontend.Keys | Where-Object { $_ -like 'VITE_*' -and $lan.Frontend[$_] -match 'Password|SecretKey|BEGIN' })) 'no secret reaches a VITE_ setting'
$moved = New-GcmsEnvironmentProfile -Mode Lan -ServerHost 'cafe-server' -ServerIp '192.168.1.20' -HttpsPort 6022 -FrontendPort 5174 -RepositoryRoot 'C:\repo'
Assert-True ($moved.Backend['GCMS_SERVER_IP'] -eq '192.168.1.20' -and $moved.Frontend['VITE_DEV_PROXY_TARGET'] -eq 'https://cafe-server:6022' -and $moved.Frontend['VITE_DEV_PORT'] -eq '5174') 'an IP/port change updates both files consistently'

$existing = "# old`r`nGCMS_TLS_MODE=LanCertificate`r`nGCMS_SERVER_IP=172.20.10.3`r`nVITE_OLD=1`r`nJwt__SecretKey=keep-me-secret`r`nConnectionStrings__DefaultConnection=Host=x;Password=y`r`n"
$text = Format-GcmsEnvFile -Settings $local.Backend -Header @('header') -ExistingText $existing
Assert-True ($text -match '(?m)^GCMS_TLS_MODE=DevelopmentCertificate\r?$' -and $text -notmatch 'GCMS_TLS_MODE=LanCertificate') 'managed settings are replaced, never duplicated'
Assert-True ($text -match '(?m)^Jwt__SecretKey=keep-me-secret\r?$' -and $text -match 'ConnectionStrings__DefaultConnection') 'unmanaged settings (including secrets) are preserved verbatim'
Assert-True ($text -notmatch 'GCMS_SERVER_IP' -and $text -notmatch 'VITE_OLD') 'settings of another mode are not carried over (a LAN IP never leaks into Local)'
Assert-True ((Get-GcmsNetworkCidr -Address '172.20.10.3' -Prefix 28) -eq '172.20.10.0/28' -and (Get-GcmsNetworkCidr -Address '192.168.29.98' -Prefix 24) -eq '192.168.29.0/24') 'the firewall scope is the selected LAN network'
$adapters = @(Get-GcmsAdapterCandidates)
Assert-True (@($adapters | Where-Object { $_.Kind -eq 'Virtual' }).Count -eq 0) 'virtual switches are excluded by default'
"PASS: $checks configuration checks"
