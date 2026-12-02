<#
.SYNOPSIS
    Generates a LAN HTTPS certificate with Subject Alternative Names (DNS + LAN IP) for the GCMS Server.
.DESCRIPTION
    Creates a 2048-bit RSA TLS certificate in LocalMachine\My and exports the public .cer file
    so gaming PCs and admin PCs can import it into LocalMachine\Root.
#>
[CmdletBinding()]
param(
    [Parameter(Mandatory = $true)]
    [string]$ServerIp,
    [string]$ServerHostname = $env:COMPUTERNAME,
    [string]$ExportDir = (Join-Path $env:ProgramData "GamingCafe\Certs"),
    [string]$CertificateThumbprint
)

Set-StrictMode -Version Latest
$ErrorActionPreference = "Stop"

$isAdmin = ([Security.Principal.WindowsPrincipal][Security.Principal.WindowsIdentity]::GetCurrent()).IsInRole([Security.Principal.WindowsBuiltInRole]::Administrator)
if (-not $isAdmin) { throw "Administrator privileges are required." }

. (Join-Path $PSScriptRoot 'Test-LanCertificate.ps1')

if ([Uri]::CheckHostName($ServerHostname) -ne [UriHostNameType]::Dns) { throw "ServerHostname must be a DNS hostname." }
$ip = [System.Net.IPAddress]::Parse($ServerIp)
$sanExtension = "2.5.29.17={text}dns=$ServerHostname&ipaddress=$ip"

$created = $false
$cert = $null
if ($CertificateThumbprint) {
    $cert = Get-Item -LiteralPath ("Cert:\LocalMachine\My\" + ($CertificateThumbprint -replace '\s', '')) -ErrorAction Stop
} else {
$cert = New-SelfSignedCertificate `
    -Subject "CN=$ServerHostname" `
    -CertStoreLocation "Cert:\LocalMachine\My" `
    -KeyAlgorithm RSA `
    -KeyLength 2048 `
    -HashAlgorithm SHA256 `
    -NotAfter (Get-Date).AddYears(2) `
    -TextExtension @($sanExtension) `
    -KeyUsage DigitalSignature, KeyEncipherment `
    -FriendlyName "Gaming Cafe LAN TLS ($ServerHostname)" `
    -Type SSLServerAuthentication
    $created = $true
}
try {
    Assert-LanCertificate -Certificate $cert -ServerHostname $ServerHostname -ServerIp $ip
} catch {
    if ($created -and $cert) {
        Remove-Item -LiteralPath ("Cert:\LocalMachine\My\" + $cert.Thumbprint) -ErrorAction Stop
    }
    throw
}

New-Item -ItemType Directory -Path $ExportDir -Force | Out-Null
$cerPath = Join-Path $ExportDir "gcms-lan-server.cer"
if (Test-Path -LiteralPath $cerPath) { throw "Public certificate already exists at $cerPath. Choose another ExportDir to avoid overwriting it." }
Export-Certificate -Cert $cert -FilePath $cerPath | Out-Null
Write-Host "[OK] Server TLS certificate validated. Thumbprint: $($cert.Thumbprint)" -ForegroundColor Green
Write-Host "     Public cert exported to: $cerPath" -ForegroundColor Cyan
Write-Host "     Import $cerPath into 'Trusted Root Certification Authorities' on Admin & Gaming PCs." -ForegroundColor Cyan
