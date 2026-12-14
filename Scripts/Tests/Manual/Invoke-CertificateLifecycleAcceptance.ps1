<#
.SYNOPSIS
    Certificate lifecycle acceptance on a DISPOSABLE Windows test machine (VM or spare PC; never PC1, never a gaming PC in
    use): generate, validate, private-key access, export public trust, renew, roll back, change endpoint, import, and a
    failed change that must leave the approval untouched.
.DESCRIPTION
    This script really changes the machine: it creates certificates in LocalMachine\My, trusts them in LocalMachine\Root,
    writes %ProgramData%\GamingCafe\Certs and <ServerDirectory>\appsettings.LanTls.json. It therefore refuses to run when
    an approved GCMS binding or the GCMS server service already exists, and needs -ConfirmDisposableTestMachine.
    -Cleanup removes exactly the certificates this run recorded (from My and Root) and the files it created.
    Every step prints PASS or FAIL with evidence; the summary is written to <WorkDirectory>\certificate-acceptance.json.

    Run from an elevated Windows PowerShell 5.1 console on the test machine, with a copy of the release Server folder:
      .\Invoke-CertificateLifecycleAcceptance.ps1 -ServerDirectory C:\GCMS-Test\Server -ServerIp <this PC's LAN IP> -ConfirmDisposableTestMachine
      .\Invoke-CertificateLifecycleAcceptance.ps1 -ServerDirectory C:\GCMS-Test\Server -Cleanup -ConfirmDisposableTestMachine
#>
[CmdletBinding()]
param(
    [Parameter(Mandatory = $true)][string]$ServerDirectory,
    [string]$ServerIp,
    [string]$ServerHostname = $env:COMPUTERNAME,
    [ValidateRange(1, 65534)][int]$Port = 5022,
    [string]$WorkDirectory = 'C:\GCMS-CertAcceptance',
    [switch]$Cleanup,
    [switch]$ConfirmDisposableTestMachine
)
Set-StrictMode -Version Latest
$ErrorActionPreference = 'Stop'
if (-not $ConfirmDisposableTestMachine) { throw 'This changes the machine certificate stores. Run it only on a disposable test machine, with -ConfirmDisposableTestMachine.' }
if (-not ([Security.Principal.WindowsPrincipal][Security.Principal.WindowsIdentity]::GetCurrent()).IsInRole([Security.Principal.WindowsBuiltInRole]::Administrator)) { throw 'Run elevated.' }
$scripts = Join-Path $ServerDirectory 'CertificateManager\Scripts'
foreach ($f in 'Invoke-GcmsServerCertificateManager.ps1', 'Invoke-GcmsCertificateLifecycle.ps1') { if (-not (Test-Path -LiteralPath (Join-Path $scripts $f))) { throw "Not a GCMS Server folder: $scripts\$f is missing." } }
$certDir = Join-Path $env:ProgramData 'GamingCafe\Certs'
$bindingPath = Join-Path $certDir 'approved-lan-binding.json'
$recordPath = Join-Path $WorkDirectory 'created-certificates.json'
New-Item -ItemType Directory -Path $WorkDirectory -Force | Out-Null

function Get-Binding { if (Test-Path -LiteralPath $bindingPath) { Get-Content -LiteralPath $bindingPath -Raw | ConvertFrom-Json } else { $null } }
function Save-CreatedThumbprint([string]$Thumbprint) {
    $list = @(if (Test-Path -LiteralPath $recordPath) { (Get-Content -LiteralPath $recordPath -Raw | ConvertFrom-Json) | ForEach-Object { $_ } })
    if ($Thumbprint -and $list -notcontains $Thumbprint) { $list += $Thumbprint }
    ConvertTo-Json -InputObject @($list) | Set-Content -LiteralPath $recordPath -Encoding UTF8
}

if ($Cleanup) {
    $thumbs = @(if (Test-Path -LiteralPath $recordPath) { (Get-Content -LiteralPath $recordPath -Raw | ConvertFrom-Json) | ForEach-Object { $_ } })
    foreach ($store in 'My', 'Root') {
        foreach ($t in $thumbs) {
            $path = "Cert:\LocalMachine\$store\$t"
            if (Test-Path -LiteralPath $path) { Remove-Item -LiteralPath $path; "Removed $path" }
        }
    }
    foreach ($f in @($bindingPath, (Join-Path $certDir 'gcms-lan-server.cer'), (Join-Path $certDir 'gcms-lan-server.pem'), (Join-Path $ServerDirectory 'appsettings.LanTls.json'))) {
        if (Test-Path -LiteralPath $f) { Remove-Item -LiteralPath $f -Force; "Removed $f" }
    }
    if (Test-Path -LiteralPath (Join-Path $certDir 'history')) { Remove-Item -LiteralPath (Join-Path $certDir 'history') -Recurse -Force; 'Removed certificate history.' }
    Remove-Item -LiteralPath $recordPath -Force -ErrorAction SilentlyContinue
    'Cleanup complete.'
    return
}

if (Get-Binding) { throw "An approved GCMS binding already exists ($bindingPath). Use a clean test machine; this script never touches an existing approval." }
if (Get-Service -Name 'GamingCafeServer' -ErrorAction SilentlyContinue) { throw 'The GCMS server service is installed here. Use a disposable machine.' }
if (-not $ServerIp) {
    $ServerIp = @(Get-NetIPAddress -AddressFamily IPv4 -PrefixOrigin Dhcp, Manual -ErrorAction SilentlyContinue | Where-Object { $_.IPAddress -notlike '169.254.*' } | ForEach-Object { $_.IPAddress })[0]
    if (-not $ServerIp) { throw 'Give -ServerIp (an IPv4 address of this machine).' }
}
$results = New-Object System.Collections.Generic.List[object]
function Step([string]$Name, [scriptblock]$Body) {
    try { $evidence = & $Body; $results.Add([pscustomobject]@{ Step = $Name; Result = 'PASS'; Evidence = [string]($evidence -join ' ') }); "[PASS] $Name  $($evidence -join ' ')" }
    catch { $results.Add([pscustomobject]@{ Step = $Name; Result = 'FAIL'; Evidence = $_.Exception.Message }); "[FAIL] $Name  $($_.Exception.Message)" }
}
$lifecycle = Join-Path $scripts 'Invoke-GcmsCertificateLifecycle.ps1'
$manager = Join-Path $scripts 'Invoke-GcmsServerCertificateManager.ps1'
$account = [Security.Principal.WindowsIdentity]::GetCurrent().Name
$sha = { param($cert) -join ([Security.Cryptography.SHA256]::Create().ComputeHash($cert.RawData) | ForEach-Object { $_.ToString('X2') }) }

Step '1 Generate and configure' {
    & $manager -Action Provision -ServerHostname $ServerHostname -ServerIp $ServerIp -Port $Port -BackendDirectory $ServerDirectory -BackendAccount $account -AdministratorAuthorized | Out-Null
    $b = Get-Binding; if (-not $b) { throw 'no binding written' }
    Save-CreatedThumbprint $b.Thumbprint
    $c = Get-Item "Cert:\LocalMachine\My\$($b.Thumbprint)"
    if (-not $c.HasPrivateKey) { throw 'certificate has no private key' }
    if (-not (Test-Path "Cert:\LocalMachine\Root\$($b.Thumbprint)")) { throw 'not trusted in LocalMachine\Root' }
    "thumbprint $($b.Thumbprint); https://$($b.Host):$($b.Port)"
}
$first = (Get-Binding).Thumbprint
Step '2 Validate (Details, private-key access, chain)' {
    $text = (& $lifecycle -Action Details) -join "`n"
    if ($text -notmatch 'Private key usable by .*: True') { throw 'private key not usable by the Backend account' }
    if ($text -notmatch 'Trusted on this PC \(chain\): True') { throw 'chain not trusted' }
    if ($text -notmatch '\(OK\)') { throw 'validity not OK' }
    'key usable, chain trusted, validity OK'
}
Step '3 Export public trust material' {
    $exportDir = Join-Path $WorkDirectory 'export'; New-Item -ItemType Directory -Path $exportDir -Force | Out-Null
    Copy-Item -LiteralPath $bindingPath -Destination $exportDir -Force
    & $lifecycle -Action ExportPublic -CertificateDirectory $exportDir | Out-Null
    $cer = New-Object Security.Cryptography.X509Certificates.X509Certificate2 (Join-Path $exportDir 'gcms-lan-server.cer')
    if ($cer.HasPrivateKey) { throw 'export contains a private key' }
    if (@(Select-String -Path (Join-Path $exportDir '*') -Pattern 'PRIVATE KEY').Count) { throw 'private key text in export' }
    if ((& $sha $cer) -ne ([string](Get-Binding).Sha256).ToUpperInvariant()) { throw 'exported SHA-256 differs from the approval' }
    "SHA-256 $((& $sha $cer))"
}
Step '4 Renew (same endpoint, new certificate)' {
    & $lifecycle -Action Renew -BackendDirectory $ServerDirectory -BackendAccount $account -AdministratorAuthorized | Out-Null
    $b = Get-Binding; Save-CreatedThumbprint $b.Thumbprint
    if ($b.Thumbprint -eq $first) { throw 'thumbprint unchanged' }
    if ([string]$b.Host -ne $ServerHostname -or [int]$b.Port -ne $Port) { throw 'endpoint changed during renewal' }
    if (-not (Test-Path "Cert:\LocalMachine\My\$first")) { throw 'previous certificate removed (rollback impossible)' }
    $lan = (Get-Content -LiteralPath (Join-Path $ServerDirectory 'appsettings.LanTls.json') -Raw | ConvertFrom-Json).LanTls
    if ($lan.Thumbprint -ne $b.Thumbprint) { throw 'appsettings.LanTls.json not updated' }
    "new thumbprint $($b.Thumbprint)"
}
$renewed = (Get-Binding).Thumbprint
Step '5 Roll back the renewal' {
    & $lifecycle -Action Rollback -BackendDirectory $ServerDirectory -AdministratorAuthorized | Out-Null
    if ((Get-Binding).Thumbprint -ne $first) { throw "binding is $((Get-Binding).Thumbprint), expected $first" }
    "restored $first"
}
Step '6 Change endpoint (port) reuses the certificate' {
    & $lifecycle -Action ChangeEndpoint -BackendDirectory $ServerDirectory -ServerHostname $ServerHostname -ServerIp $ServerIp -Port ($Port + 1) -BackendAccount $account -AdministratorAuthorized | Out-Null
    $b = Get-Binding
    if ([int]$b.Port -ne $Port + 1) { throw "port is $($b.Port)" }
    if ($b.Thumbprint -ne $first) { throw 'a new certificate was generated for a port-only change' }
    & $lifecycle -Action Rollback -BackendDirectory $ServerDirectory -AdministratorAuthorized | Out-Null
    if ([int](Get-Binding).Port -ne $Port) { throw 'rollback did not restore the port' }
    "port $($Port + 1) approved with the same certificate, then rolled back to $Port"
}
Step '7 Import an existing certificate by thumbprint' {
    & $lifecycle -Action Import -BackendDirectory $ServerDirectory -CertificateThumbprint $renewed -ServerHostname $ServerHostname -ServerIp $ServerIp -Port $Port -BackendAccount $account -AdministratorAuthorized | Out-Null
    if ((Get-Binding).Thumbprint -ne $renewed) { throw 'import did not approve the selected certificate' }
    & $lifecycle -Action Rollback -BackendDirectory $ServerDirectory -AdministratorAuthorized | Out-Null
    "imported $renewed, rolled back to $((Get-Binding).Thumbprint)"
}
Step '8 A failed change leaves the approval untouched' {
    $before = Get-Content -LiteralPath $bindingPath -Raw
    $failed = $false
    try { & $lifecycle -Action Import -BackendDirectory $ServerDirectory -CertificateThumbprint ('0' * 40) -Port $Port -AdministratorAuthorized | Out-Null } catch { $failed = $true }
    if (-not $failed) { throw 'importing a missing certificate did not fail' }
    if ((Get-Content -LiteralPath $bindingPath -Raw) -ne $before) { throw 'the approval changed after a failed change' }
    'refused; approval unchanged'
}
$summary = Join-Path $WorkDirectory 'certificate-acceptance.json'
$results | ConvertTo-Json -Depth 3 | Set-Content -LiteralPath $summary -Encoding UTF8
''
"Summary: $(@($results | Where-Object Result -eq 'PASS').Count) PASS, $(@($results | Where-Object Result -eq 'FAIL').Count) FAIL. Evidence: $summary"
'Next: enrolled-client migration on a gaming PC (Documentation: two-PC acceptance, certificate section), then -Cleanup.'
