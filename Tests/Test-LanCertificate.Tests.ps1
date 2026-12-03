$ErrorActionPreference = 'Stop'
. (Join-Path $PSScriptRoot '..\Deployment\Scripts\Test-LanCertificate.ps1')

function New-TestCertificate([string]$Dns, [byte[]]$Ip, [bool]$IncludeSan = $true, [bool]$IncludeEku = $true) {
    $extensions = New-Object 'System.Collections.Generic.List[object]'
    if ($IncludeSan) {
        $dnsBytes = [Text.Encoding]::ASCII.GetBytes($Dns)
        $payload = [byte[]](@(0x82, $dnsBytes.Length) + $dnsBytes + @(0x87, $Ip.Length) + $Ip)
        $sanBytes = [byte[]](@(0x30, $payload.Length) + $payload)
        $extensions.Add((New-Object Security.Cryptography.X509Certificates.X509Extension('2.5.29.17', $sanBytes, $false)))
    }
    if ($IncludeEku) {
        $ekuBytes = [byte[]](0x30,0x0a,0x06,0x08,0x2b,0x06,0x01,0x05,0x05,0x07,0x03,0x01)
        $extensions.Add((New-Object Security.Cryptography.X509Certificates.X509Extension('2.5.29.37', $ekuBytes, $false)))
    }
    return [pscustomobject]@{ HasPrivateKey = $true; NotBefore = (Get-Date).AddDays(-1); NotAfter = (Get-Date).AddDays(1); Extensions = $extensions.ToArray() }
}
function Expect-Failure([scriptblock]$Action, [string]$Name) {
    $failed = $false
    try { & $Action } catch { $failed = $true }
    if (-not $failed) { throw "Expected failure: $Name" }
    Write-Host "PASS $Name"
}
$ip = [Net.IPAddress]::Parse('192.168.29.98')
$good = New-TestCertificate 'ROOPESH' $ip.GetAddressBytes()
Assert-LanCertificate $good 'roopesh' $ip
Write-Host 'PASS matching DNS and IP'
Expect-Failure { Assert-LanCertificate (New-TestCertificate 'ROOPESH' $ip.GetAddressBytes() $false) 'ROOPESH' $ip } 'missing SAN'
Expect-Failure { Assert-LanCertificate $good 'OTHER' $ip } 'wrong DNS'
Expect-Failure { Assert-LanCertificate $good 'ROOPESH' ([Net.IPAddress]::Parse('192.168.29.99')) } 'wrong IP'
Expect-Failure { Assert-LanCertificate (New-TestCertificate 'ROOPESH' $ip.GetAddressBytes() $true $false) 'ROOPESH' $ip } 'missing EKU'
$noKey = New-TestCertificate 'ROOPESH' $ip.GetAddressBytes(); $noKey.HasPrivateKey = $false
Expect-Failure { Assert-LanCertificate $noKey 'ROOPESH' $ip } 'missing private key'
$expired = New-TestCertificate 'ROOPESH' $ip.GetAddressBytes(); $expired.NotAfter = (Get-Date).AddDays(-1)
Expect-Failure { Assert-LanCertificate $expired 'ROOPESH' $ip } 'expired'
Expect-Failure { Get-LanSanNames ([byte[]](0x30, 0x03, 0x87, 0x04, 0x01)) } 'malformed SAN'
