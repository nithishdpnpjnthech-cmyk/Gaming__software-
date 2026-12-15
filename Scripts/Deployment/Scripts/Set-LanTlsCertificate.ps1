#Requires -Version 7.5
[CmdletBinding(SupportsShouldProcess)]
param(
    [ValidateSet('Inspect','Provision','Trust')][string]$Mode = 'Inspect',
    [string]$ServerName = [Environment]::MachineName,
    [string]$InterfaceAlias,
    [switch]$IncludeIpSan,
    [string]$PublicCertificate,
    [string]$ExpectedSha256,
    [switch]$CreateDevelopmentCertificate,
    [switch]$ApproveMachineTrust,
    [switch]$Elevate
)
Set-StrictMode -Version Latest
$ErrorActionPreference = 'Stop'

if ([Uri]::CheckHostName($ServerName) -eq 'Unknown') { throw 'Enter a valid server DNS name or IP address.' }
$identity = [Security.Principal.WindowsIdentity]::GetCurrent()
$isAdmin = [Security.Principal.WindowsPrincipal]::new($identity).IsInRole(
    [Security.Principal.WindowsBuiltInRole]::Administrator)
if ($Mode -ne 'Inspect' -and -not $isAdmin) {
    if (-not $Elevate) { throw 'Administrator privileges required. Start PowerShell as Administrator or rerun with -Elevate to request UAC approval.' }
    $arguments = @{}
    foreach ($entry in $PSBoundParameters.GetEnumerator()) {
        if ($entry.Key -eq 'Elevate') { continue }
        $arguments[$entry.Key] = if ($entry.Value -is [switch]) { [bool]$entry.Value } else { $entry.Value }
    }
    if ($PublicCertificate) {
        $arguments.PublicCertificate = $ExecutionContext.SessionState.Path.GetUnresolvedProviderPathFromPSPath($PublicCertificate)
    }
    $launch = @{ Path = $PSCommandPath; Arguments = $arguments } | ConvertTo-Json -Compress
    $data = [Convert]::ToBase64String([Text.Encoding]::UTF8.GetBytes($launch))
    $command = "`$spec = [Text.Encoding]::UTF8.GetString([Convert]::FromBase64String('$data')) | ConvertFrom-Json -AsHashtable; `$params = `$spec.Arguments; & `$spec.Path @params"
    $encoded = [Convert]::ToBase64String([Text.Encoding]::Unicode.GetBytes($command))
    try { Start-Process -FilePath (Join-Path $PSHOME 'pwsh.exe') -Verb RunAs -ArgumentList '-NoProfile','-NoExit','-EncodedCommand',$encoded }
    catch { throw 'UAC elevation was declined or could not be started. No certificate changes were made.' }
    return
}

function Test-ServerCertificate($certificate, [string]$name, [string]$ip) {
    $now = [DateTime]::UtcNow
    if ($now -lt $certificate.NotBefore.ToUniversalTime() -or $now -gt $certificate.NotAfter.ToUniversalTime()) { return $false }
    $eku = $certificate.Extensions | Where-Object { $_ -is [Security.Cryptography.X509Certificates.X509EnhancedKeyUsageExtension] }
    if (-not ($eku | ForEach-Object EnhancedKeyUsages | Where-Object Value -eq '1.3.6.1.5.5.7.3.1')) { return $false }
    return $certificate.MatchesHostname($name, $false, $false) -and
        (-not $ip -or $certificate.MatchesHostname($ip, $false, $false))
}

function Test-Chain($certificate, [switch]$PinnedSelfSigned) {
    $chain = [Security.Cryptography.X509Certificates.X509Chain]::new()
    try {
        $chain.ChainPolicy.RevocationMode = 'NoCheck'
        $chain.ChainPolicy.DisableCertificateDownloads = $true
        $chain.ChainPolicy.ApplicationPolicy.Add([Security.Cryptography.Oid]::new('1.3.6.1.5.5.7.3.1')) | Out-Null
        if ($PinnedSelfSigned) {
            $chain.ChainPolicy.TrustMode = 'CustomRootTrust'
            $chain.ChainPolicy.CustomTrustStore.Add($certificate) | Out-Null
        }
        return $chain.Build($certificate)
    } finally { $chain.Dispose() }
}

function Test-PrivateKey($certificate) {
    if (-not $certificate.HasPrivateKey) { return $false }
    $key = $null
    try {
        $data = [byte[]]::new(32)
        $key = [Security.Cryptography.X509Certificates.RSACertificateExtensions]::GetRSAPrivateKey($certificate)
        if ($key) {
            $null = $key.SignData($data, [Security.Cryptography.HashAlgorithmName]::SHA256,
                [Security.Cryptography.RSASignaturePadding]::Pkcs1)
            return $true
        }
        $key = [Security.Cryptography.X509Certificates.ECDsaCertificateExtensions]::GetECDsaPrivateKey($certificate)
        if (-not $key) { return $false }
        $null = $key.SignData($data, [Security.Cryptography.HashAlgorithmName]::SHA256)
        return $true
    } catch { return $false }
    finally { if ($key) { $key.Dispose() } }
}

if ($Mode -eq 'Trust') {
    if (-not $ApproveMachineTrust -or -not $PublicCertificate -or $ExpectedSha256 -notmatch '^[A-Fa-f0-9]{64}$') {
        throw 'Trust requires -ApproveMachineTrust, -PublicCertificate, and the SHA-256 fingerprint verified through a separate trusted channel.'
    }
    $bytes = [IO.File]::ReadAllBytes((Resolve-Path -LiteralPath $PublicCertificate).Path)
    if ([Security.Cryptography.X509Certificates.X509Certificate2]::GetCertContentType($bytes) -ne 'Cert') { throw 'Supply a public .cer file.' }
    $cert = [Security.Cryptography.X509Certificates.X509CertificateLoader]::LoadCertificate($bytes)
    if ($cert.GetCertHashString([Security.Cryptography.HashAlgorithmName]::SHA256) -ne $ExpectedSha256 -or
        -not (Test-ServerCertificate $cert $ServerName '') -or $cert.Subject -ne $cert.Issuer -or
        -not (Test-Chain $cert -PinnedSelfSigned)) {
        throw 'Certificate fingerprint, SAN, dates, usage, or self-signed chain did not match. No trust added.'
    }
    $store = [Security.Cryptography.X509Certificates.X509Store]::new('Root','LocalMachine')
    try {
        $store.Open('ReadOnly')
        $alreadyTrusted = $store.Certificates.Find('FindByThumbprint',$cert.Thumbprint,$false).Count -gt 0
        if (-not $alreadyTrusted) {
            if (-not $PSCmdlet.ShouldProcess("LocalMachine/Root $($cert.Thumbprint)", 'Trust this verified development server certificate')) { return }
            $store.Close()
            $store.Open('ReadWrite')
            $store.Add($cert)
        }
        if (-not (Test-Chain $cert)) {
            if (-not $alreadyTrusted) { $store.Remove($cert) }
            throw 'Installed certificate chain failed verification.'
        }
        Write-Host "Verified machine trust for $ServerName ($($cert.Thumbprint))."
    } finally { $store.Dispose(); $cert.Dispose() }
    return
}

$addresses = foreach ($adapter in [Net.NetworkInformation.NetworkInterface]::GetAllNetworkInterfaces()) {
    if ($adapter.OperationalStatus -ne 'Up' -or $adapter.NetworkInterfaceType -eq 'Loopback') { continue }
    if ($InterfaceAlias) { if ($adapter.Name -ne $InterfaceAlias) { continue } }
    elseif ($adapter.Description -match 'VMware|Virtual|Hyper-V|Loopback|Tunnel|TAP|VPN' -or
        $adapter.NetworkInterfaceType -notin @('Ethernet','Wireless80211','GigabitEthernet')) { continue }
    $properties = $adapter.GetIPProperties()
    if (-not $InterfaceAlias -and -not ($properties.GatewayAddresses | Where-Object { $_.Address.AddressFamily -eq 'InterNetwork' })) { continue }
    foreach ($entry in $properties.UnicastAddresses) {
        if ($entry.Address.AddressFamily -eq 'InterNetwork' -and $entry.Address.ToString() -notmatch '^(127\.|169\.254\.)') {
            [pscustomobject]@{ Interface = $adapter.Name; Address = $entry.Address.ToString() }
        }
    }
}
$addresses = @($addresses | Where-Object { $_ })
if ($addresses.Count -ne 1) { throw 'A unique active LAN IPv4 address could not be selected. Specify -InterfaceAlias.' }
$ip = $addresses[0].Address
$ipSan = if ($IncludeIpSan) { $ip } else { '' }
Write-Host "LAN endpoint: https://${ServerName}:5022 via $($addresses[0].Interface) ($ip)."
try {
    if ($ip -notin @([Net.Dns]::GetHostAddresses($ServerName) | ForEach-Object ToString)) {
        Write-Warning "$ServerName does not resolve to the selected address $ip."
    }
} catch { Write-Warning "$ServerName could not be resolved. Check DNS from the Admin and Agent PCs." }

$candidates = @(Get-ChildItem Cert:/LocalMachine/My | Where-Object { Test-ServerCertificate $_ $ServerName $ipSan } |
    ForEach-Object {
        [pscustomobject]@{ Certificate = $_; Trusted = (Test-Chain $_); KeyUsable = (Test-PrivateKey $_) }
    } | Sort-Object -Property @{ Expression = 'Trusted'; Descending = $true },
        @{ Expression = { $_.Certificate.NotAfter }; Descending = $true })
$candidates | ForEach-Object {
    [pscustomobject]@{ Subject = $_.Certificate.Subject; Thumbprint = $_.Certificate.Thumbprint
        Expires = $_.Certificate.NotAfter; Trusted = $_.Trusted; PrivateKeyUsable = $_.KeyUsable }
} | Format-Table
if ($Mode -eq 'Inspect') { return }
if (-not $PublicCertificate) { throw 'Specify a public .cer export destination with -PublicCertificate.' }
if ([IO.Path]::GetExtension($PublicCertificate) -ne '.cer') { throw 'Use a .cer export destination.' }
$selected = $candidates | Where-Object { $_.KeyUsable -and ($_.Trusted -or $_.Certificate.Subject -eq $_.Certificate.Issuer) } | Select-Object -First 1
if (-not $selected) {
    if (-not $CreateDevelopmentCertificate) { throw 'No usable certificate found. Install an approved CA certificate or explicitly authorize -CreateDevelopmentCertificate.' }
    if (-not $PSCmdlet.ShouldProcess('LocalMachine/My','Generate a development TLS certificate with a non-exportable key')) { return }
    $san = if ([Uri]::CheckHostName($ServerName) -in @('IPv4','IPv6')) { "IPAddress=$ServerName" } else { "DNS=$ServerName" }
    if ($ipSan -and $san -ne "IPAddress=$ipSan") { $san += "&IPAddress=$ipSan" }
    $certificate = New-SelfSignedCertificate -Subject "CN=$ServerName" -CertStoreLocation Cert:/LocalMachine/My `
        -Type Custom -KeyAlgorithm RSA -KeyLength 3072 -HashAlgorithm SHA256 -KeyExportPolicy NonExportable `
        -KeyUsage DigitalSignature,KeyEncipherment -NotAfter (Get-Date).AddMonths(3) `
        -TextExtension "2.5.29.17={text}$san", '2.5.29.37={text}1.3.6.1.5.5.7.3.1'
} else { $certificate = $selected.Certificate }
if ($PSCmdlet.ShouldProcess($PublicCertificate, 'Export public certificate')) {
    [IO.File]::WriteAllBytes($ExecutionContext.SessionState.Path.GetUnresolvedProviderPathFromPSPath($PublicCertificate),
        $certificate.Export('Cert'))
}
[pscustomobject]@{ Thumbprint = $certificate.Thumbprint; SHA256 = $certificate.GetCertHashString([Security.Cryptography.HashAlgorithmName]::SHA256)
    Trusted = (Test-Chain $certificate); Subject = $certificate.Subject; Host = $ServerName; Address = $ip }
