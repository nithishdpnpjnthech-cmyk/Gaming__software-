$ErrorActionPreference = 'Stop'
Set-StrictMode -Version Latest
. (Join-Path $PSScriptRoot '..\Deployment\Scripts\Test-SitePublicCertificate.ps1')

$dns = [Text.Encoding]::ASCII.GetBytes('server.example')
$ip = [Net.IPAddress]::Parse('192.168.10.5').GetAddressBytes()
$content = [byte[]](@(0x82, $dns.Length) + $dns + @(0x87, $ip.Length) + $ip)
$san = New-Object Security.Cryptography.X509Certificates.X509Extension('2.5.29.17', ([byte[]](@(0x30, $content.Length) + $content)), $false)
$eku = New-Object Security.Cryptography.X509Certificates.X509Extension('2.5.29.37', ([byte[]](0x30,0x0a,0x06,0x08,0x2b,0x06,0x01,0x05,0x05,0x07,0x03,0x01)), $false)
$cert = [pscustomobject]@{ RawData = [byte[]](1,2,3); HasPrivateKey = $false; NotBefore = (Get-Date).AddDays(-1); NotAfter = (Get-Date).AddDays(60); Extensions = @($san, $eku) }
$sha = [Security.Cryptography.SHA256]::Create()
try { $pin = [BitConverter]::ToString($sha.ComputeHash($cert.RawData)).Replace('-', '') } finally { $sha.Dispose() }
function Expect-Rejected([scriptblock]$Action) {
    $failed = $false
    try { & $Action | Out-Null } catch { $failed = $true }
    if (-not $failed) { throw 'Expected certificate validation to fail.' }
}
if ((Assert-SitePublicCertificate $cert 'server.example' $pin) -ne $pin) { throw 'Valid DNS certificate rejected.' }
if ((Assert-SitePublicCertificate $cert '192.168.10.5' $pin) -ne $pin) { throw 'Valid IP certificate rejected.' }
Expect-Rejected { Assert-SitePublicCertificate $cert 'wrong.example' $pin }
Expect-Rejected { Assert-SitePublicCertificate $cert '192.168.10.6' $pin }
Expect-Rejected { Assert-SitePublicCertificate $cert 'server.example' ('0' * 64) }
Expect-Rejected { Assert-SitePublicCertificate $cert 'server.example' 'invalid' }
$cert.HasPrivateKey = $true
Expect-Rejected { Assert-SitePublicCertificate $cert 'server.example' $pin }
$cert.HasPrivateKey = $false
$cert.NotAfter = (Get-Date).AddDays(-1)
Expect-Rejected { Assert-SitePublicCertificate $cert 'server.example' $pin }
$cert.NotAfter = (Get-Date).AddDays(60)
$ca = New-Object Security.Cryptography.X509Certificates.X509BasicConstraintsExtension($true, $false, 0, $true)
$cert.Extensions = @($san, $eku, $ca)
Expect-Rejected { Assert-SitePublicCertificate $cert 'server.example' $pin }
$cert.Extensions = @($san)
Expect-Rejected { Assert-SitePublicCertificate $cert 'server.example' $pin }
Write-Host 'PASS: site certificate DNS/IP, independent fingerprint, private key, expiry, CA and EKU checks.'
