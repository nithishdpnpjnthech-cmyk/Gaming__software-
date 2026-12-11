<#
.SYNOPSIS
    Signs explicitly selected GCMS release artifacts with an approved certificate in a Windows certificate store.
.DESCRIPTION
    The signer must already be trusted on the build machine; this script never installs trust or exports private keys.
    Internal test certificates do not establish public or commercial trust. A timestamp service is optional and must use HTTPS.
#>
[CmdletBinding()]
param(
    [Parameter(Mandatory = $true)][string[]]$LiteralPath,
    [Parameter(Mandatory = $true)][string]$CertificateThumbprint,
    [ValidateSet('CurrentUser', 'LocalMachine')][string]$StoreLocation = 'CurrentUser',
    [string]$TimestampUrl
)
Set-StrictMode -Version Latest
$ErrorActionPreference = 'Stop'
$thumbprint = ($CertificateThumbprint -replace '[\s:]', '').ToUpperInvariant()
if ($thumbprint -cnotmatch '^[0-9A-F]{40}$') { throw 'CertificateThumbprint must be a Windows certificate-store SHA-1 thumbprint.' }
if ($TimestampUrl) {
    $uri = $null
    if (-not [Uri]::TryCreate($TimestampUrl, [UriKind]::Absolute, [ref]$uri) -or $uri.Scheme -cne 'https') {
        throw 'TimestampUrl must be an absolute HTTPS URL.'
    }
}
$certificate = Get-Item -LiteralPath ("Cert:\$StoreLocation\My\$thumbprint") -ErrorAction Stop
$usages = @($certificate.Extensions | Where-Object { $_.Oid.Value -eq '2.5.29.37' } | ForEach-Object { $_.EnhancedKeyUsages | ForEach-Object { $_.Value } })
if (-not $certificate.HasPrivateKey -or $usages -notcontains '1.3.6.1.5.5.7.3.3' -or
    $usages -contains '1.3.6.1.5.5.7.3.1' -or $certificate.NotBefore.ToUniversalTime() -gt [DateTime]::UtcNow -or
    $certificate.NotAfter.ToUniversalTime() -le [DateTime]::UtcNow) {
    throw 'The selected certificate must be a current code-signing certificate with a private key and no server-authentication EKU.'
}
foreach ($path in $LiteralPath) {
    $file = Get-Item -LiteralPath $path -Force -ErrorAction Stop
    if ($file.PSIsContainer -or ($file.Attributes -band [IO.FileAttributes]::ReparsePoint) -or
        $file.Extension -notin @('.exe', '.dll', '.ps1')) { throw "Unsupported signing target: $path" }
    $prior = Get-AuthenticodeSignature -LiteralPath $file.FullName
    if ($prior.SignerCertificate -and $prior.SignerCertificate.Thumbprint -ne $thumbprint) {
        throw "Refusing to replace a different existing publisher signature: $($file.Name)"
    }
    $parameters = @{ LiteralPath = $file.FullName; Certificate = $certificate; HashAlgorithm = 'SHA256' }
    if ($TimestampUrl) { $parameters.TimestampServer = $TimestampUrl }
    $null = Set-AuthenticodeSignature @parameters
    $verified = Get-AuthenticodeSignature -LiteralPath $file.FullName
    if ($verified.Status -ne 'Valid' -or -not $verified.SignerCertificate -or $verified.SignerCertificate.Thumbprint -ne $thumbprint) {
        throw "Signature verification failed for $($file.Name); ensure the approved publisher is trusted on this build host."
    }
    if ($TimestampUrl -and -not $verified.TimeStamperCertificate) { throw "A verified timestamp was requested but absent for $($file.Name)." }
    Write-Host "[OK] Signed and verified $($file.Name)"
}
