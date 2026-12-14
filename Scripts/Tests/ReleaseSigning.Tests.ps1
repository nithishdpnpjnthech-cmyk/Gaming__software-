$ErrorActionPreference = 'Stop'
Set-StrictMode -Version Latest
$scriptPath = (Resolve-Path -LiteralPath (Join-Path $PSScriptRoot '..\Deployment\Scripts\Sign-GcmsReleaseArtifacts.ps1')).Path
$builderPath = (Resolve-Path -LiteralPath (Join-Path $PSScriptRoot '..\Deployment\Scripts\Build-ProductionRelease.ps1')).Path
$thumb = 'A' * 40
$global:GcmsSigningTestState = @{ Signed = $false; SignatureValid = $true; ExistingThumb = $null; Thumb = $thumb }
$global:GcmsSigningTestState.Certificate = [pscustomobject]@{
    Thumbprint = $thumb; HasPrivateKey = $true; NotBefore = [DateTime]::UtcNow.AddDays(-1); NotAfter = [DateTime]::UtcNow.AddDays(30)
    Extensions = @([pscustomobject]@{ Oid = [pscustomobject]@{ Value = '2.5.29.37' }; EnhancedKeyUsages = @([pscustomobject]@{ Value = '1.3.6.1.5.5.7.3.3' }) })
}
function Get-Item {
    param([string]$LiteralPath, [switch]$Force)
    if ($LiteralPath -like 'Cert:*') { return $global:GcmsSigningTestState.Certificate }
    Microsoft.PowerShell.Management\Get-Item -LiteralPath $LiteralPath -Force:$Force
}
function Get-AuthenticodeSignature {
    param([string]$LiteralPath)
    if ($global:GcmsSigningTestState.ExistingThumb) { return [pscustomobject]@{ Status = 'Valid'; SignerCertificate = [pscustomobject]@{ Thumbprint = $global:GcmsSigningTestState.ExistingThumb }; TimeStamperCertificate = $null } }
    if ($global:GcmsSigningTestState.Signed) {
        return [pscustomobject]@{ Status = $(if ($global:GcmsSigningTestState.SignatureValid) { 'Valid' } else { 'NotTrusted' }); SignerCertificate = [pscustomobject]@{ Thumbprint = $global:GcmsSigningTestState.Thumb }; TimeStamperCertificate = $null }
    }
    return [pscustomobject]@{ Status = 'NotSigned'; SignerCertificate = $null; TimeStamperCertificate = $null }
}
function Set-AuthenticodeSignature { param([string]$LiteralPath, $Certificate, [string]$HashAlgorithm, [string]$TimestampServer) $global:GcmsSigningTestState.Signed = $true }
function Assert-True([bool]$condition, [string]$message) { if (-not $condition) { throw "FAILED: $message" } }
function Assert-Rejected([scriptblock]$action, [string]$message) { $failed = $false; try { & $action } catch { $failed = $true }; Assert-True $failed $message }

$root = Join-Path ([IO.Path]::GetTempPath()) ('gcms-sign-test-' + [Guid]::NewGuid().ToString('N'))
New-Item -ItemType Directory -Path $root | Out-Null
try {
    $file = Join-Path $root 'GamingCafe.ClientAgent.exe'
    [IO.File]::WriteAllText($file, 'test fixture')
    & $scriptPath -LiteralPath $file -CertificateThumbprint $thumb
    Assert-True $global:GcmsSigningTestState.Signed 'an approved signer signs an allowed artifact'
    $global:GcmsSigningTestState.Signed = $false; $global:GcmsSigningTestState.SignatureValid = $false
    Assert-Rejected { & $scriptPath -LiteralPath $file -CertificateThumbprint $thumb } 'untrusted resulting signatures fail closed'
    $global:GcmsSigningTestState.SignatureValid = $true; $global:GcmsSigningTestState.Signed = $false; $global:GcmsSigningTestState.ExistingThumb = 'B' * 40
    Assert-Rejected { & $scriptPath -LiteralPath $file -CertificateThumbprint $thumb } 'another publisher signature is preserved'
    $global:GcmsSigningTestState.ExistingThumb = $null
    Assert-Rejected { & $scriptPath -LiteralPath $file -CertificateThumbprint 'bad' } 'invalid thumbprints rejected'
    Assert-Rejected { & $scriptPath -LiteralPath $file -CertificateThumbprint $thumb -TimestampUrl 'http://invalid' } 'insecure timestamp URL rejected'
    $global:GcmsSigningTestState.Certificate.HasPrivateKey = $false
    Assert-Rejected { & $scriptPath -LiteralPath $file -CertificateThumbprint $thumb } 'missing private key rejected'
    $text = [IO.File]::ReadAllText($builderPath)
    $signClient = $text.IndexOf('Sign-GcmsPhase -Paths $clientSigningTargets')
    $zip = $text.IndexOf('CreateFromDirectory($payloadStaging')
    $signSetup = $text.IndexOf("Sign-GcmsPhase -Paths @((Join-Path `$clientOut 'GamingCafe.ClientSetup.exe'")
    $checksums = $text.IndexOf('Get-ReleaseChecksums -Root $releaseRoot')
    Assert-True ($signClient -ge 0 -and $signClient -lt $zip -and $zip -lt $signSetup -and $signSetup -lt $checksums) 'signing happens before payload and final checksums'
    Write-Host 'PASS: release signing policy and phase ordering (mocked signatures; no certificate-store changes).'
} finally { Microsoft.PowerShell.Management\Remove-Item -LiteralPath $root -Recurse -Force; Remove-Variable -Name GcmsSigningTestState -Scope Global -ErrorAction SilentlyContinue }
