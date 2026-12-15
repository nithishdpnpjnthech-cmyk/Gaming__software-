$ErrorActionPreference = 'Stop'
Set-StrictMode -Version Latest
$scripts = Join-Path $PSScriptRoot '..\Deployment\Scripts'
. (Join-Path $scripts 'GcmsServerCertificateHelpers.ps1')
function Expect-Rejected([scriptblock]$Action, [string]$Name) {
    $failed = $false
    try { & $Action } catch { $failed = $true }
    if (-not $failed) { throw "Expected rejection: $Name" }
}
Assert-GcmsServerSelection -Hostname 'CAFE-PC' -IpAddress '192.168.1.5' -Port 5022
Expect-Rejected { Assert-GcmsServerSelection 'bad/path' '192.168.1.5' 5022 } 'bad hostname'
Expect-Rejected { Assert-GcmsServerSelection 'CAFE-PC' '127.0.0.1' 5022 } 'loopback'
Expect-Rejected { Assert-GcmsServerSelection 'CAFE-PC' '169.254.1.2' 5022 } 'link-local'
Expect-Rejected { Assert-GcmsServerSelection 'CAFE-PC' '2001:db8::1' 5022 } 'IPv6'
Expect-Rejected { Assert-GcmsServerSelection 'CAFE-PC' '192.168.1.5' 0 } 'bad port'
$binding = [pscustomobject]@{ Host = 'CAFE-PC'; IpAddress = '192.168.1.5'; Port = 5022; Thumbprint = ('A' * 40) }
Assert-GcmsExistingBinding $binding 'cafe-pc' '192.168.1.5' 5022
Expect-Rejected { Assert-GcmsExistingBinding $binding 'cafe-pc' '192.168.1.6' 5022 } 'IP change needs rotation'
Expect-Rejected { Assert-GcmsExistingBinding $binding 'cafe-pc' '192.168.1.5' 5023 } 'port change needs review'
$binding.Thumbprint = 'bad'
Expect-Rejected { Assert-GcmsExistingBinding $binding 'cafe-pc' '192.168.1.5' 5022 } 'bad thumbprint'
$testFile = Join-Path ([IO.Path]::GetTempPath()) ('gcms-cleanup-test-' + [Guid]::NewGuid().ToString('N'))
try {
    $original = [Text.Encoding]::UTF8.GetBytes('original')
    [IO.File]::WriteAllBytes($testFile, $original)
    if (-not (Remove-GcmsOwnedFileIfUnchanged $testFile $false $original) -or -not [IO.File]::Exists($testFile)) { throw 'An unowned file was removed.' }
    if (Remove-GcmsOwnedFileIfUnchanged $testFile $true ([Text.Encoding]::UTF8.GetBytes('different'))) { throw 'A changed file was accepted for cleanup.' }
    if (-not [IO.File]::Exists($testFile)) { throw 'A changed file was removed.' }
    if (-not (Remove-GcmsOwnedFileIfUnchanged $testFile $true $original) -or [IO.File]::Exists($testFile)) { throw 'An unchanged owned file was not cleaned up.' }
} finally { if ([IO.File]::Exists($testFile)) { [IO.File]::Delete($testFile) } }
foreach ($file in @('GcmsServerCertificateHelpers.ps1', 'Invoke-GcmsServerCertificateManager.ps1')) {
    $tokens = $null; $errors = $null
    [void][Management.Automation.Language.Parser]::ParseFile((Resolve-Path (Join-Path $scripts $file)), [ref]$tokens, [ref]$errors)
    if ($errors.Count) { throw "Parser errors in $file`: $($errors -join '; ')" }
}
$managerSource = Get-Content -LiteralPath (Join-Path $PSScriptRoot '..\..\Server\CertificateManager\Program.cs') -Raw
if (-not $managerSource.Contains('Client\\GamingCafe.ClientSetup.exe') -or $managerSource.Contains('GCMS-Client-Setup.exe')) {
    throw 'Certificate Manager must direct the operator to the actual release installer path.'
}
Write-Host 'PASS: selection, approved binding and script syntax (no certificate-store changes).'
