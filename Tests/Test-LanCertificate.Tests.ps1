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
$fingerprint = '0123456789abcdef0123456789abcdef01234567'
if ((Get-LanCertificateThumbprint ('  ' + $fingerprint + ' ')) -ne $fingerprint.ToUpperInvariant()) { throw 'Thumbprint was not normalized.' }
Expect-Failure { Get-LanCertificateThumbprint '..\Root\certificate' } 'unsafe certificate thumbprint'
Expect-Failure { Get-LanCertificateThumbprint ('Z' * 40) } 'invalid certificate thumbprint'
$reference = [datetime]::SpecifyKind([datetime]'2026-12-08T12:00:00', [DateTimeKind]::Utc)
if (-not (Test-LanCertificateRenewalNeeded -ExpiresAt $reference.AddDays(30) -Now $reference) -or
    (Test-LanCertificateRenewalNeeded -ExpiresAt $reference.AddDays(30).AddSeconds(1) -Now $reference)) {
    throw 'Certificate renewal warning threshold is incorrect.'
}

function Export-Certificate {
    param($Cert, [string]$FilePath)
    [IO.File]::WriteAllText($FilePath, 'public certificate')
}
$testDir = Join-Path ([IO.Path]::GetTempPath()) ('gcms-cert-export-' + [Guid]::NewGuid().ToString('N'))
New-Item -ItemType Directory -Path $testDir | Out-Null
try {
    $target = Join-Path $testDir 'server.cer'
    Export-LanCertificateSafely -Certificate $good -Destination $target
    if ([IO.File]::ReadAllText($target) -ne 'public certificate') { throw 'Certificate was not published.' }
    Expect-Failure { Export-LanCertificateSafely -Certificate $good -Destination $target } 'existing certificate preserved'
    if ([IO.File]::ReadAllText($target) -ne 'public certificate') { throw 'An existing certificate was changed.' }
    # Simulate another writer winning after the initial check. Its file must survive.
    function Export-Certificate {
        param($Cert, [string]$FilePath)
        [IO.File]::WriteAllText($FilePath, 'new certificate')
        [IO.File]::WriteAllText($target, 'other writer')
    }
    [IO.File]::Delete($target)
    Expect-Failure { Export-LanCertificateSafely -Certificate $good -Destination $target } 'certificate export collision'
    if ([IO.File]::ReadAllText($target) -ne 'other writer') { throw 'Concurrent certificate was overwritten.' }
    if (@(Get-ChildItem -LiteralPath $testDir -Filter '.gcms-certificate-*.tmp' -Force).Count -ne 0) { throw 'Temporary certificate export was not cleaned up.' }
    [IO.File]::Delete($target)
    function Export-Certificate {
        param($Cert, [string]$FilePath)
        [IO.File]::WriteAllText($FilePath, 'partial export')
        throw 'Simulated certificate export error.'
    }
    Expect-Failure { Export-LanCertificateSafely -Certificate $good -Destination $target } 'failed export cleanup'
    if ([IO.File]::Exists($target) -or @(Get-ChildItem -LiteralPath $testDir -Filter '.gcms-certificate-*.tmp' -Force).Count -ne 0) { throw 'Failed export left a published or temporary certificate.' }
} finally {
    if ([IO.File]::Exists($target)) { [IO.File]::Delete($target) }
    [IO.Directory]::Delete($testDir)
}
