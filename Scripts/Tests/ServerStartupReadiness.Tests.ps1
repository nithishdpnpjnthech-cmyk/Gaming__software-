# CERT05: Backend startup readiness, key access for the Backend account, and build-time pin wiring.
# Nothing here touches a certificate store; certificates are created in memory.
$ErrorActionPreference = 'Stop'
Set-StrictMode -Version Latest
$scripts = Join-Path $PSScriptRoot '..\Deployment\Scripts'
. (Join-Path $scripts 'Test-LanCertificate.ps1')
. (Join-Path $scripts 'GcmsServerCertificateHelpers.ps1')
function Expect-Rejected([scriptblock]$Action, [string]$Name) {
    $failed = $false
    try { & $Action } catch { $failed = $true }
    if (-not $failed) { throw "Expected rejection: $Name" }
}
function New-TestServerCertificate([string]$HostName, [string]$Ip, [int]$ValidDays, [int]$StartDays = -1) {
    $rsa = [Security.Cryptography.RSA]::Create(3072)
    $request = New-Object Security.Cryptography.X509Certificates.CertificateRequest("CN=$HostName", $rsa, [Security.Cryptography.HashAlgorithmName]::SHA256, [Security.Cryptography.RSASignaturePadding]::Pkcs1)
    $san = New-Object Security.Cryptography.X509Certificates.SubjectAlternativeNameBuilder
    $san.AddDnsName($HostName); $san.AddIpAddress([Net.IPAddress]::Parse($Ip))
    $request.CertificateExtensions.Add($san.Build())
    $request.CertificateExtensions.Add((New-Object Security.Cryptography.X509Certificates.X509KeyUsageExtension(([Security.Cryptography.X509Certificates.X509KeyUsageFlags]::DigitalSignature -bor [Security.Cryptography.X509Certificates.X509KeyUsageFlags]::KeyEncipherment), $true)))
    $oids = New-Object Security.Cryptography.OidCollection; [void]$oids.Add((New-Object Security.Cryptography.Oid('1.3.6.1.5.5.7.3.1')))
    $request.CertificateExtensions.Add((New-Object Security.Cryptography.X509Certificates.X509EnhancedKeyUsageExtension($oids, $false)))
    return $request.CreateSelfSigned([DateTimeOffset]::UtcNow.AddDays($StartDays), [DateTimeOffset]::UtcNow.AddDays($ValidDays))
}

# Hostname / address change detection
$binding = [pscustomobject]@{ Host = 'CAFE-PC'; IpAddress = '192.168.1.5'; Port = 5022; Thumbprint = ('A' * 40) }
if ((Get-GcmsBindingProblems $binding 'cafe-pc' @('192.168.1.5')).Count -ne 0) { throw 'Unchanged host and address reported a problem.' }
if ((Get-GcmsBindingProblems $binding 'cafe-pc.lan' @('192.168.1.5')).Count -ne 0) { throw 'A DNS suffix alone must not count as a hostname change.' }
$renamed = Get-GcmsBindingProblems $binding 'NEW-NAME' @('192.168.1.5')
if ($renamed.Count -ne 1 -or $renamed[0] -notmatch 'hostname') { throw 'A hostname change was not reported.' }
$moved = Get-GcmsBindingProblems $binding 'CAFE-PC' @('10.0.0.8')
if ($moved.Count -ne 1 -or $moved[0] -notmatch '192\.168\.1\.5') { throw 'A LAN address change was not reported.' }
if ((Get-GcmsBindingProblems $binding 'OTHER' @()).Count -ne 2) { throw 'Both changes must be reported.' }
if ((Get-GcmsBindingProblems $binding 'OTHER' @('10.0.0.8') @('10.0.0.8')).Count -ne 0) { throw 'An approved DNS name resolving to the local server should survive an IP or machine-name change.' }
if ((Get-GcmsBindingProblems $binding 'OTHER' @('10.0.0.8') @('10.0.0.9')).Count -ne 2) { throw 'An approved hostname resolving elsewhere must not waive endpoint checks.' }
if ((Get-GcmsBindingProblems $binding 'OTHER' @('::1', '10.0.0.8') @('::1')).Count -ne 2) { throw 'A loopback DNS answer must not waive endpoint checks.' }

# 30 / 7 day warnings
$now = [datetime]'2026-12-11T00:00:00Z'
foreach ($case in @(@(90,'None'), @(31,'None'), @(30,'Warning'), @(8,'Warning'), @(7,'Critical'), @(1,'Critical'), @(-1,'Expired'))) {
    $level = (Get-GcmsCertificateExpiryNotice -NotAfter $now.AddDays($case[0]).AddHours(1) -Now $now).Level
    if ($level -ne $case[1]) { throw "Expiry in $($case[0]) days gave '$level', expected '$($case[1])'." }
}

# Backend account: exact accounts only
Expect-Rejected { Assert-GcmsBackendAccount 'Everyone' } 'Everyone'
Expect-Rejected { Assert-GcmsBackendAccount 'BUILTIN\Users' } 'Users group'
Expect-Rejected { Assert-GcmsBackendAccount 'NT AUTHORITY\Authenticated Users' } 'Authenticated Users'
Expect-Rejected { Assert-GcmsBackendAccount 'NoSuchAccount-GCMS-test' } 'unknown account'
$me = Assert-GcmsBackendAccount ([Security.Principal.WindowsIdentity]::GetCurrent().Name)
if (-not $me) { throw 'The current account was not accepted.' }

# Readiness with in-memory certificates
$ip = '192.168.1.5'
$good = New-TestServerCertificate 'CAFE-PC' $ip 400
$ready = Test-GcmsServerStartupReadiness -Binding $binding -CurrentHostname 'CAFE-PC' -LocalIpAddresses @($ip) -Certificate $good
if ($ready.Problems.Count -ne 0 -or $ready.Warnings.Count -ne 0) { throw "A healthy setup was rejected: $($ready.Problems -join '; ')" }
$soon = New-TestServerCertificate 'CAFE-PC' $ip 20
$warned = Test-GcmsServerStartupReadiness -Binding $binding -CurrentHostname 'CAFE-PC' -LocalIpAddresses @($ip) -Certificate $soon
if ($warned.Problems.Count -ne 0 -or $warned.Warnings.Count -ne 1) { throw 'A certificate expiring in 20 days must warn but still start.' }
$wrongName = New-TestServerCertificate 'OTHER-PC' $ip 400
$mismatch = Test-GcmsServerStartupReadiness -Binding $binding -CurrentHostname 'CAFE-PC' -LocalIpAddresses @($ip) -Certificate $wrongName
if ($mismatch.Problems.Count -lt 1 -or ($mismatch.Problems -join ' ') -notmatch 'approved name') { throw 'A certificate for another name was accepted.' }
$changed = Test-GcmsServerStartupReadiness -Binding $binding -CurrentHostname 'CAFE-PC' -LocalIpAddresses @('10.0.0.8') -ResolvedHostAddresses @() -Certificate $good
if ($changed.Problems.Count -ne 1) { throw 'A changed LAN address must block startup with one clear message.' }
$dnsMoved = Test-GcmsServerStartupReadiness -Binding $binding -CurrentHostname 'OTHER' -LocalIpAddresses @('10.0.0.8') -ResolvedHostAddresses @('10.0.0.8') -Certificate $good
if ($dnsMoved.Problems.Count -ne 0 -or ($dnsMoved.Warnings -join ' ') -notmatch 'previous IP') { throw 'A stable certificate-matched hostname should warn about clients using the previous IP.' }
$dnsWrongCert = Test-GcmsServerStartupReadiness -Binding $binding -CurrentHostname 'OTHER' -LocalIpAddresses @('10.0.0.8') -ResolvedHostAddresses @('10.0.0.8') -Certificate $wrongName
if (($dnsWrongCert.Problems -join ' ') -notmatch 'approved name') { throw 'DNS pointing locally must not bypass certificate identity checks.' }
$publicOnly = New-Object Security.Cryptography.X509Certificates.X509Certificate2(,$good.Export('Cert'))
$noKey = Test-GcmsServerStartupReadiness -Binding $binding -CurrentHostname 'CAFE-PC' -LocalIpAddresses @($ip) -Certificate $publicOnly
if (($noKey.Problems -join ' ') -notmatch 'private key') { throw 'A certificate whose key this account cannot use was accepted.' }
$missing = Test-GcmsServerStartupReadiness -Binding $binding -CurrentHostname 'CAFE-PC' -LocalIpAddresses @($ip)
if (($missing.Problems -join ' ') -notmatch 'not in the LocalMachine') { throw 'A missing certificate was not reported.' }

# Regression: the manager once passed a raw byte[] to New-Object, which PowerShell spreads into one argument per byte.
$managerText = Get-Content -Raw -LiteralPath (Join-Path $scripts 'Invoke-GcmsServerCertificateManager.ps1')
if ($managerText -match 'X509Certificate2\(\$[A-Za-z.]+\.(Export|RawData)') { throw 'A certificate byte array is passed to New-Object without wrapping.' }
if ($managerText -notmatch '-ArgumentList @\(,\$cert\.Export') { throw 'The public-only certificate copy must wrap the byte array.' }
$wrapped = New-Object Security.Cryptography.X509Certificates.X509Certificate2 -ArgumentList @(,$good.Export('Cert'))
if ($wrapped.HasPrivateKey -or $wrapped.Thumbprint -ne $good.Thumbprint) { throw 'The public-only copy is wrong.' }

# Build and startup wiring (static)
$build = Get-Content -Raw -LiteralPath (Join-Path $scripts 'Build-ProductionRelease.ps1')
foreach ($needle in @('UseApprovedServerBinding', 'serverCertificateSha256', 'approved-lan-binding.json', 'Assert-SitePublicCertificate')) {
    if ($build -notmatch [regex]::Escape($needle)) { throw "Build-ProductionRelease.ps1 is missing: $needle" }
}
if ($build -match '(?i)\.pfx|PrivateKey\s*=') { throw 'The build must never handle a private key.' }
$dev = Get-Content -Raw -LiteralPath (Join-Path $scripts 'Start-DevelopmentLanServer.ps1')
if ($dev -notmatch 'Test-GcmsServerStartupReadiness') { throw 'The development launcher no longer checks readiness.' }
foreach ($file in @('Build-ProductionRelease.ps1', 'Start-DevelopmentLanServer.ps1', 'GcmsServerCertificateHelpers.ps1', 'Invoke-GcmsServerCertificateManager.ps1', 'Configure-LanTls.ps1')) {
    $tokens = $null; $errors = $null
    [void][Management.Automation.Language.Parser]::ParseFile((Resolve-Path (Join-Path $scripts $file)), [ref]$tokens, [ref]$errors)
    if ($errors.Count) { throw "Parser errors in $file`: $($errors -join '; ')" }
}
Write-Host 'PASS: startup readiness, expiry warnings, Backend key account, build pin wiring (no certificate-store changes).'
