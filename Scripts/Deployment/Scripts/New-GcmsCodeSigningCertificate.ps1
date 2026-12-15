<#
.SYNOPSIS
    Creates or reuses an internal test code-signing certificate and exports its public certificate.
.DESCRIPTION
    This certificate is for controlled internal testing only. Publisher trust must be established
    separately on each approved test PC after independent fingerprint verification. No private key
    is exported. This utility does not create a publicly trusted commercial signing certificate.
#>
[CmdletBinding(SupportsShouldProcess = $true, ConfirmImpact = 'High')]
param(
    [Parameter(Mandatory = $true)][string]$PublicCertificatePath,
    [string]$ReuseThumbprint,
    [ValidateRange(31, 730)][int]$ValidityDays = 365,
    [ValidateRange(1, 365)][int]$MinimumRemainingDays = 30,
    [switch]$Renew,
    # Builds use this unless an administrator explicitly authorizes creation.
    [switch]$ReuseOnly,
    # Optional machine-readable result for release automation.
    [switch]$PassThru
)

Set-StrictMode -Version Latest
$ErrorActionPreference = 'Stop'
$subject = 'CN=GamingCafe Internal Test Code Signing'
$friendlyName = 'GamingCafe Internal Test Code Signing'

function Test-GcmsInternalSigningCertificate {
    param($Certificate, [string]$ExpectedSubject, [int]$MinimumDays, [DateTime]$NowUtc)

    if (-not $Certificate -or -not $Certificate.HasPrivateKey -or $Certificate.Subject -cne $ExpectedSubject) { return $false }
    if ($Certificate.NotBefore.ToUniversalTime() -gt $NowUtc -or
        $Certificate.NotAfter.ToUniversalTime() -le $NowUtc.AddDays($MinimumDays)) { return $false }
    $eku = @($Certificate.Extensions | Where-Object { $_.Oid.Value -eq '2.5.29.37' } | ForEach-Object {
        $_.EnhancedKeyUsages | ForEach-Object { $_.Value }
    })
    if ($eku -notcontains '1.3.6.1.5.5.7.3.3' -or $eku -contains '1.3.6.1.5.5.7.3.1') { return $false }
    if ($Certificate.PublicKey.Oid.Value -ne '1.2.840.113549.1.1.1' -or $Certificate.PublicKey.Key.KeySize -lt 2048) { return $false }
    return $true
}

$destination = [IO.Path]::GetFullPath($PublicCertificatePath)
if ([IO.Path]::GetExtension($destination) -ine '.cer') { throw 'PublicCertificatePath must end in .cer.' }
if (Test-Path -LiteralPath $destination) { throw 'The public certificate destination already exists; choose a new path.' }
if (-not (Test-Path -LiteralPath (Split-Path -Parent $destination) -PathType Container)) { throw 'The destination directory does not exist.' }
if ($ReuseThumbprint -and $Renew) { throw 'Choose either an explicit existing thumbprint or renewal, not both.' }
if ($ReuseOnly -and $Renew) { throw 'Renewal requires permission to create a replacement and cannot be combined with ReuseOnly.' }

$now = [DateTime]::UtcNow
$certificate = $null
if ($ReuseThumbprint) {
    $normalized = ($ReuseThumbprint -replace '[\s:]', '').ToUpperInvariant()
    if ($normalized -cnotmatch '^[0-9A-F]{40}$') { throw 'ReuseThumbprint must be a Windows certificate-store SHA-1 thumbprint.' }
    $certificate = Get-Item -LiteralPath ("Cert:\CurrentUser\My\" + $normalized) -ErrorAction Stop
    if (-not (Test-GcmsInternalSigningCertificate $certificate $subject $MinimumRemainingDays $now)) {
        throw 'The selected certificate is not a valid, sufficiently long-lived GCMS internal code-signing certificate with a private RSA key.'
    }
} elseif (-not $Renew) {
    $matches = @(Get-ChildItem -Path 'Cert:\CurrentUser\My' | Where-Object {
        $_.FriendlyName -ceq $friendlyName -and (Test-GcmsInternalSigningCertificate $_ $subject $MinimumRemainingDays $now)
    })
    if ($matches.Count -gt 1) { throw 'Multiple valid GCMS signing certificates exist; select one explicitly with -ReuseThumbprint.' }
    if ($matches.Count -eq 1) { $certificate = $matches[0] }
    else {
        $prior = @(Get-ChildItem -Path 'Cert:\CurrentUser\My' | Where-Object { $_.FriendlyName -ceq $friendlyName -and $_.Subject -ceq $subject })
        if ($prior.Count -gt 0) { throw 'Existing GCMS signing certificates are expired or unsuitable; inspect them and use -Renew to create a replacement.' }
    }
}

$created = $false
if (-not $certificate -and $ReuseOnly) {
    throw 'No reusable internal signing certificate exists. Explicit authorization is required to create one.'
}
if (-not $PSCmdlet.ShouldProcess($destination, 'Export public internal signing certificate' + $(if ($certificate) { ' (reuse existing key)' } else { ' and create a non-exportable private key' }))) { return }
if (-not $certificate) {
    $certificate = New-SelfSignedCertificate -Subject $subject -FriendlyName $friendlyName `
        -CertStoreLocation 'Cert:\CurrentUser\My' -Type CodeSigningCert -KeyAlgorithm RSA -KeyLength 3072 `
        -KeyUsage DigitalSignature -KeyExportPolicy NonExportable -HashAlgorithm SHA256 -NotAfter (Get-Date).AddDays($ValidityDays)
    $created = $true
    if (-not (Test-GcmsInternalSigningCertificate $certificate $subject $MinimumRemainingDays $now)) {
        throw 'The newly created signing certificate did not meet the required validation; it has not been exported.'
    }
}

$null = Export-Certificate -Cert $certificate -FilePath $destination -Type CERT -NoClobber
$hasher = [Security.Cryptography.SHA256]::Create()
try { $sha256 = [BitConverter]::ToString($hasher.ComputeHash($certificate.RawData)).Replace('-', '') }
finally { $hasher.Dispose() }
Write-Host "Internal test signing certificate store thumbprint: $($certificate.Thumbprint)"
Write-Host "Public certificate SHA-256 fingerprint: $sha256"
Write-Host "Expires (UTC): $($certificate.NotAfter.ToUniversalTime().ToString('u'))"
Write-Host "Public certificate exported to: $destination"
Write-Host 'INTERNAL TESTING ONLY: verify the SHA-256 fingerprint independently before a separate authorized trust import.'
if ($PassThru) {
    [pscustomobject]@{
        Thumbprint = $certificate.Thumbprint
        Sha256 = $sha256
        NotAfterUtc = $certificate.NotAfter.ToUniversalTime()
        PublicCertificatePath = $destination
        Created = $created
    }
}
