$ErrorActionPreference = 'Stop'
Set-StrictMode -Version Latest
$scriptPath = (Resolve-Path -LiteralPath (Join-Path $PSScriptRoot '..\Deployment\Scripts\New-GcmsCodeSigningCertificate.ps1')).Path
$global:GcmsInternalSigningTest = @{ Certificates = @(); Created = 0 }

function New-FakeSigningCertificate([int]$Days = 90, [string]$Thumbprint = ('A' * 40)) {
    [pscustomobject]@{
        Subject = 'CN=GamingCafe Internal Test Code Signing'
        FriendlyName = 'GamingCafe Internal Test Code Signing'
        Thumbprint = $Thumbprint; HasPrivateKey = $true
        NotBefore = [DateTime]::UtcNow.AddDays(-1); NotAfter = [DateTime]::UtcNow.AddDays($Days)
        PublicKey = [pscustomobject]@{ Oid = [pscustomobject]@{ Value = '1.2.840.113549.1.1.1' }; Key = [pscustomobject]@{ KeySize = 3072 } }
        Extensions = @([pscustomobject]@{ Oid = [pscustomobject]@{ Value = '2.5.29.37' }; EnhancedKeyUsages = @([pscustomobject]@{ Value = '1.3.6.1.5.5.7.3.3' }) })
        RawData = [byte[]](1, 2, 3, 4)
    }
}
function Get-ChildItem {
    param([string]$Path)
    if ($Path -eq 'Cert:\CurrentUser\My') { return $global:GcmsInternalSigningTest.Certificates }
    Microsoft.PowerShell.Management\Get-ChildItem -Path $Path
}
function Get-Item {
    param([string]$LiteralPath)
    if ($LiteralPath -like 'Cert:\CurrentUser\My\*') {
        $thumb = $LiteralPath.Substring($LiteralPath.LastIndexOf('\') + 1)
        $selected = @($global:GcmsInternalSigningTest.Certificates | Where-Object Thumbprint -eq $thumb)
        if ($selected.Count -ne 1) { throw 'Certificate not found' }
        return $selected[0]
    }
    Microsoft.PowerShell.Management\Get-Item -LiteralPath $LiteralPath
}
function New-SelfSignedCertificate {
    param($Subject, $FriendlyName, $CertStoreLocation, $Type, $KeyAlgorithm, $KeyLength, $KeyUsage, $KeyExportPolicy, $HashAlgorithm, $NotAfter)
    if ($KeyExportPolicy -ne 'NonExportable' -or $KeyAlgorithm -ne 'RSA' -or $KeyLength -lt 2048 -or $HashAlgorithm -ne 'SHA256' -or $Type -ne 'CodeSigningCert') {
        throw 'Weak creation parameters.'
    }
    $global:GcmsInternalSigningTest.Created++
    $cert = New-FakeSigningCertificate
    $global:GcmsInternalSigningTest.Certificates += $cert
    return $cert
}
function Export-Certificate {
    param($Cert, [string]$FilePath, $Type, [switch]$NoClobber)
    if ($Type -ne 'CERT' -or -not $NoClobber -or [IO.File]::Exists($FilePath)) { throw 'Unsafe certificate export.' }
    [IO.File]::WriteAllBytes($FilePath, $Cert.RawData)
}
function Assert-That([bool]$Condition, [string]$Message) { if (-not $Condition) { throw "FAILED: $Message" } }
function Assert-Rejected([scriptblock]$Action, [string]$Message) {
    $rejected = $false
    try { & $Action | Out-Null } catch { $rejected = $true }
    Assert-That $rejected $Message
}

$root = Join-Path ([IO.Path]::GetTempPath()) ('gcms-sign-build-' + [Guid]::NewGuid().ToString('N'))
New-Item -ItemType Directory -Path $root | Out-Null
try {
    $first = Join-Path $root 'first.cer'
    Assert-Rejected { & $scriptPath -PublicCertificatePath $first -ReuseOnly -PassThru -Confirm:$false } 'creation without explicit authorization must fail'
    Assert-That ($global:GcmsInternalSigningTest.Created -eq 0 -and -not [IO.File]::Exists($first)) 'reuse-only does not create or export'

    $new = & $scriptPath -PublicCertificatePath $first -PassThru -Confirm:$false
    Assert-That ($new.Created -and $new.Thumbprint -eq ('A' * 40) -and $new.Sha256 -match '^[A-F0-9]{64}$' -and [IO.File]::Exists($first)) 'authorized creation emits public certificate and usable metadata'

    $second = Join-Path $root 'second.cer'
    $reused = & $scriptPath -PublicCertificatePath $second -ReuseOnly -PassThru -Confirm:$false
    Assert-That (-not $reused.Created -and $reused.Thumbprint -eq $new.Thumbprint -and $global:GcmsInternalSigningTest.Created -eq 1) 'later builds reuse the same certificate'
    Assert-Rejected { & $scriptPath -PublicCertificatePath $second -ReuseOnly -Confirm:$false } 'existing public export is never overwritten'
    Assert-Rejected { & $scriptPath -PublicCertificatePath (Join-Path $root 'third.cer') -Renew -ReuseOnly -Confirm:$false } 'renewal cannot bypass reuse-only'

    $global:GcmsInternalSigningTest.Certificates = @((New-FakeSigningCertificate -Days 3))
    Assert-Rejected { & $scriptPath -PublicCertificatePath (Join-Path $root 'third.cer') -Confirm:$false } 'expiring certificate requires explicit renewal'
    $renewed = & $scriptPath -PublicCertificatePath (Join-Path $root 'third.cer') -Renew -PassThru -Confirm:$false
    Assert-That ($renewed.Created -and $global:GcmsInternalSigningTest.Certificates.Count -eq 2) 'renewal leaves the old certificate in place'
    Assert-Rejected { & $scriptPath -PublicCertificatePath (Join-Path $root 'fourth.cer') -ReuseThumbprint ('B' * 40) -Confirm:$false } 'unknown explicit thumbprint is rejected'
    Write-Host 'PASS: internal build signing certificate authorization, creation, reuse, renewal and export (mocked store).'
} finally {
    if (Test-Path -LiteralPath $root) { Microsoft.PowerShell.Management\Remove-Item -LiteralPath $root -Recurse -Force }
    Remove-Variable -Name GcmsInternalSigningTest -Scope Global -ErrorAction SilentlyContinue
}
