$ErrorActionPreference = 'Stop'
Set-StrictMode -Version Latest
$path = Join-Path $PSScriptRoot '..\Deployment\Scripts\New-GcmsCodeSigningCertificate.ps1'
$tokens = $null; $errors = $null
$ast = [Management.Automation.Language.Parser]::ParseFile((Resolve-Path -LiteralPath $path), [ref]$tokens, [ref]$errors)
if ($errors.Count) { throw ($errors -join '; ') }
$definition = $ast.Find({ param($node) $node -is [Management.Automation.Language.FunctionDefinitionAst] -and $node.Name -eq 'Test-GcmsInternalSigningCertificate' }, $true)
if (-not $definition) { throw 'Certificate validation function missing.' }
. ([scriptblock]::Create($definition.Extent.Text))

$subject = 'CN=GamingCafe Internal Test Code Signing'
$now = [DateTime]::UtcNow
function New-FakeCertificate {
    param([bool]$PrivateKey = $true, [int]$Days = 90, [int]$KeySize = 3072, [string[]]$Usages = @('1.3.6.1.5.5.7.3.3'), [string]$Name = $subject)
    $oids = @($Usages | ForEach-Object { [pscustomobject]@{ Value = $_ } })
    [pscustomobject]@{
        Subject = $Name; HasPrivateKey = $PrivateKey; NotBefore = $now.AddDays(-1); NotAfter = $now.AddDays($Days)
        PublicKey = [pscustomobject]@{ Oid = [pscustomobject]@{ Value = '1.2.840.113549.1.1.1' }; Key = [pscustomobject]@{ KeySize = $KeySize } }
        Extensions = @([pscustomobject]@{ Oid = [pscustomobject]@{ Value = '2.5.29.37' }; EnhancedKeyUsages = $oids })
    }
}
function Assert-That([bool]$value, [string]$message) { if (-not $value) { throw "FAILED: $message" } }
Assert-That (Test-GcmsInternalSigningCertificate (New-FakeCertificate) $subject 30 $now) 'valid code-signing certificate is reusable'
Assert-That (-not (Test-GcmsInternalSigningCertificate (New-FakeCertificate -PrivateKey $false) $subject 30 $now)) 'missing key rejected'
Assert-That (-not (Test-GcmsInternalSigningCertificate (New-FakeCertificate -Days 10) $subject 30 $now)) 'expiring certificate rejected'
Assert-That (-not (Test-GcmsInternalSigningCertificate (New-FakeCertificate -KeySize 1024) $subject 30 $now)) 'weak RSA rejected'
Assert-That (-not (Test-GcmsInternalSigningCertificate (New-FakeCertificate -Usages @('1.3.6.1.5.5.7.3.1')) $subject 30 $now)) 'TLS-only certificate rejected'
Assert-That (-not (Test-GcmsInternalSigningCertificate (New-FakeCertificate -Usages @('1.3.6.1.5.5.7.3.1','1.3.6.1.5.5.7.3.3')) $subject 30 $now)) 'mixed TLS/code-signing certificate rejected'
Assert-That (-not (Test-GcmsInternalSigningCertificate (New-FakeCertificate -Name 'CN=Other') $subject 30 $now)) 'unrelated certificate rejected'
$scriptText = [IO.File]::ReadAllText((Resolve-Path -LiteralPath $path))
Assert-That ($scriptText -match '-KeyExportPolicy NonExportable') 'generated private key is non-exportable'
Assert-That ($scriptText -match 'Export-Certificate[^\r\n]+-Type CERT') 'only public certificate is exported'
Assert-That ($scriptText -notmatch 'Export-PfxCertificate') 'no PFX export path'
Write-Host 'PASS: 10 internal signing certificate policy checks (no certificate-store changes).'
