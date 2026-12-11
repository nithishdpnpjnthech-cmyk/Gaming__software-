# Build-time public certificate validation. Does not modify any certificate store.
. (Join-Path $PSScriptRoot 'Test-LanCertificate.ps1')

function Assert-SitePublicCertificate {
    param(
        [Parameter(Mandatory = $true)]$Certificate,
        [Parameter(Mandatory = $true)][string]$ServerHost,
        [Parameter(Mandatory = $true)][string]$ExpectedSha256
    )
    $expected = ($ExpectedSha256 -replace '[\s:]', '').ToUpperInvariant()
    if ($expected -cnotmatch '^[0-9A-F]{64}$') { throw 'Supply an independently verified SHA-256 certificate fingerprint.' }
    if ($Certificate.HasPrivateKey) { throw 'Private keys must never be embedded in a Client installer.' }
    $sha = [Security.Cryptography.SHA256]::Create()
    try { $actual = [BitConverter]::ToString($sha.ComputeHash($Certificate.RawData)).Replace('-', '') }
    finally { $sha.Dispose() }
    if ($actual -cne $expected) { throw 'Server certificate SHA-256 fingerprint does not match the approved fingerprint.' }
    $now = [DateTime]::UtcNow
    if ($Certificate.NotBefore.ToUniversalTime() -gt $now -or $Certificate.NotAfter.ToUniversalTime() -le $now) {
        throw 'Server certificate is expired or not yet valid.'
    }
    $eku = @($Certificate.Extensions | Where-Object { $_.Oid.Value -eq '2.5.29.37' })
    if ($eku.Count -ne 1) { throw 'Server certificate must contain a Server Authentication EKU.' }
    $decoded = New-Object Security.Cryptography.X509Certificates.X509EnhancedKeyUsageExtension($eku[0], $eku[0].Critical)
    if (-not @($decoded.EnhancedKeyUsages | Where-Object { $_.Value -eq '1.3.6.1.5.5.7.3.1' }).Count) {
        throw 'Server certificate must contain a Server Authentication EKU.'
    }
    $constraints = @($Certificate.Extensions | Where-Object { $_.Oid.Value -eq '2.5.29.19' })
    if ($constraints.Count -gt 1) { throw 'Server certificate has ambiguous basic constraints.' }
    if ($constraints.Count -eq 1) {
        $basic = New-Object Security.Cryptography.X509Certificates.X509BasicConstraintsExtension($constraints[0], $constraints[0].Critical)
        if ($basic.CertificateAuthority) { throw 'A certificate authority cannot be embedded as the server certificate.' }
    }
    $kind = [Uri]::CheckHostName($ServerHost)
    if ($kind -eq [UriHostNameType]::Unknown) { throw 'Enter a valid server DNS hostname or IP address.' }
    $san = @($Certificate.Extensions | Where-Object { $_.Oid.Value -eq '2.5.29.17' })
    if ($san.Count -ne 1) { throw 'Server certificate must contain exactly one SAN extension.' }
    $names = Get-LanSanNames -RawData $san[0].RawData
    if ($kind -in @([UriHostNameType]::IPv4, [UriHostNameType]::IPv6)) {
        $ip = [Net.IPAddress]::Parse($ServerHost)
        if (-not @($names.IpAddresses | Where-Object { $_.Equals($ip) }).Count) { throw 'Server IP is not present in the certificate SAN.' }
    } elseif (-not @($names.DnsNames | Where-Object { [string]::Equals($_, $ServerHost, [StringComparison]::OrdinalIgnoreCase) }).Count) {
        throw 'Server hostname is not present in the certificate SAN.'
    }
    if ($Certificate.NotAfter.ToUniversalTime() -le $now.AddDays(7)) { Write-Warning 'Server certificate expires within seven days.' }
    elseif ($Certificate.NotAfter.ToUniversalTime() -le $now.AddDays(30)) { Write-Warning 'Server certificate expires within 30 days.' }
    return $actual
}

function Assert-SiteCertificateChain {
    param([Parameter(Mandatory = $true)][Security.Cryptography.X509Certificates.X509Certificate2]$Certificate)
    if ([Convert]::ToBase64String($Certificate.SubjectName.RawData) -cne [Convert]::ToBase64String($Certificate.IssuerName.RawData)) {
        throw 'The site installer currently provisions only self-signed server certificates.'
    }
    $chain = New-Object Security.Cryptography.X509Certificates.X509Chain
    try {
        $chain.ChainPolicy.RevocationMode = [Security.Cryptography.X509Certificates.X509RevocationMode]::NoCheck
        $chain.ChainPolicy.VerificationFlags = [Security.Cryptography.X509Certificates.X509VerificationFlags]::AllowUnknownCertificateAuthority
        $null = $chain.ChainPolicy.ApplicationPolicy.Add((New-Object Security.Cryptography.Oid('1.3.6.1.5.5.7.3.1')))
        if (-not $chain.Build($Certificate) -or $chain.ChainElements.Count -ne 1) {
            throw 'The approved self-signed server certificate chain could not be validated.'
        }
    } finally { $chain.Dispose() }
}
