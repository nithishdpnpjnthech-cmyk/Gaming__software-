<#
.SYNOPSIS
    GCMS server certificate lifecycle on PC1: details, endpoint change (new IP / hostname / port), renewal, import of an
    existing certificate, public trust export and rollback. Used by the GCMS Server Certificate Manager and Configure-GCMS.ps1.
.DESCRIPTION
    First-time setup stays in Invoke-GcmsServerCertificateManager.ps1 (Generate and Configure). This script changes an
    existing approved binding:
      Details       Read-only: certificate subject, DNS/IP SANs, thumbprint, SHA-256, issuer, validity, expiry, private-key
                    access, store, trust, the approved endpoint and whether its IP is on an active adapter.
      ChangeEndpoint Rebinds the server to -ServerHostname / -ServerIp / -Port. The current certificate is reused when its SANs
                    already cover the new name and address; otherwise a new certificate is generated. Never automatic.
      Renew         Generates a new certificate for the current (or given) endpoint.
      Import        Uses a certificate already in LocalMachine\My (-CertificateThumbprint), e.g. from an enterprise CA.
      ExportPublic  Writes the public certificate as .cer (for gaming PCs) and .pem (for Node/Vite NODE_EXTRA_CA_CERTS).
      Rollback      Restores the binding saved before the most recent change.
      Sync          Writes this Backend folder's appsettings.LanTls.json from the existing approval, unchanged (for example a
                    source checkout whose file was missing). No certificate or trust change; no elevation needed.
    Every change: administrator authorization required (-AdministratorAuthorized); the previous binding, Backend LAN TLS file
    and public export are copied to ProgramData\GamingCafe\Certs\history\<time> first; the previous certificate stays in the
    store; a failure restores the previous files and removes a certificate and trust created by this run. The private key never
    leaves this PC and is never exported.
#>
[CmdletBinding()]
param(
    [ValidateSet('Details', 'ChangeEndpoint', 'Renew', 'Import', 'ExportPublic', 'Rollback', 'Sync')][string]$Action = 'Details',
    [string]$BackendDirectory,
    [string]$ServerHostname,
    [string]$ServerIp,
    [ValidateRange(1, 65535)][int]$Port,
    [string]$CertificateThumbprint,
    [string]$BackendAccount,
    [string]$CertificateDirectory = (Join-Path $env:ProgramData 'GamingCafe\Certs'),
    [switch]$AdministratorAuthorized
)
Set-StrictMode -Version Latest
$ErrorActionPreference = 'Stop'

function Get-GcmsSanEntries {
    # DNS names and IP addresses from the Subject Alternative Name extension. Labels are localized, so only values are kept.
    param([Parameter(Mandatory = $true)]$Certificate)
    $dns = New-Object System.Collections.Generic.List[string]; $ips = New-Object System.Collections.Generic.List[string]
    foreach ($extension in @($Certificate.Extensions | Where-Object { $_.Oid.Value -eq '2.5.29.17' })) {
        foreach ($part in ($extension.Format($false) -split ',\s*')) {
            $value = ($part -replace '^[^=]+=', '').Trim()
            if (-not $value) { continue }
            $ip = $null
            if ([Net.IPAddress]::TryParse($value, [ref]$ip)) { $ips.Add($ip.ToString()) } else { $dns.Add($value) }
        }
    }
    [pscustomobject]@{ Dns = $dns.ToArray(); Ip = $ips.ToArray() }
}

function Get-GcmsEndpointPlan {
    <# Pure decision for an endpoint change. Returns Unchanged, Rebind (reuse the certificate) or NewCertificate. #>
    param($Binding, [string[]]$SanDns, [string[]]$SanIp, [string]$Hostname, [string]$IpAddress, [int]$Port, [bool]$Renew)
    if ($Renew) { return 'NewCertificate' }
    $same = $Binding -and ([string]$Binding.Host -ieq $Hostname) -and ([string]$Binding.IpAddress -eq $IpAddress) -and ([int]$Binding.Port -eq $Port)
    if ($same) { return 'Unchanged' }
    $hostCovered = @($SanDns | Where-Object { $_ -ieq $Hostname }).Count -gt 0
    $ipCovered = [string]::IsNullOrWhiteSpace($IpAddress) -or (@($SanIp | Where-Object { $_ -eq $IpAddress }).Count -gt 0)
    if ($Binding -and $hostCovered -and $ipCovered) { return 'Rebind' }
    return 'NewCertificate'
}

function ConvertTo-GcmsPem {
    param([Parameter(Mandatory = $true)][byte[]]$DerBytes)
    $base64 = [Convert]::ToBase64String($DerBytes)
    $lines = for ($i = 0; $i -lt $base64.Length; $i += 64) { $base64.Substring($i, [Math]::Min(64, $base64.Length - $i)) }
    "-----BEGIN CERTIFICATE-----`n" + ($lines -join "`n") + "`n-----END CERTIFICATE-----`n"
}

function Get-GcmsSha256 { param([byte[]]$Bytes) $sha = [Security.Cryptography.SHA256]::Create(); try { [BitConverter]::ToString($sha.ComputeHash($Bytes)).Replace('-', '') } finally { $sha.Dispose() } }

function Get-GcmsPairingCode {
    # The first 20 hex digits (80 bits) of the SHA-256 in groups of four: what a gaming PC operator types in Client Setup
    # ('Get certificate from server', then 'Trust server') or passes to Set-AgentEndpoint.ps1 -PairingCode.
    param([Parameter(Mandatory = $true)][string]$Sha256)
    $hex = ($Sha256 -replace '[^0-9A-Fa-f]', '').ToUpperInvariant().Substring(0, 20)
    ($hex -split '(.{4})' | Where-Object { $_ }) -join '-'
}

function Write-GcmsFileAtomically {
    param([string]$Path, [byte[]]$Bytes)
    $temporary = "$Path.$([Guid]::NewGuid().ToString('N')).tmp"
    try { [IO.File]::WriteAllBytes($temporary, $Bytes); if (Test-Path -LiteralPath $Path) { [IO.File]::Replace($temporary, $Path, $null) } else { [IO.File]::Move($temporary, $Path) } }
    finally { if (Test-Path -LiteralPath $temporary) { Remove-Item -LiteralPath $temporary -Force } }
}

if ($MyInvocation.InvocationName -eq '.' -or $env:GCMS_CERT_LIFECYCLE_FUNCTIONS_ONLY -eq '1') { return }

. (Join-Path $PSScriptRoot 'Test-LanCertificate.ps1')
. (Join-Path $PSScriptRoot 'GcmsServerCertificateHelpers.ps1')
$isAdmin = ([Security.Principal.WindowsPrincipal][Security.Principal.WindowsIdentity]::GetCurrent()).IsInRole([Security.Principal.WindowsBuiltInRole]::Administrator)
$bindingPath = Join-Path $CertificateDirectory 'approved-lan-binding.json'
$cerPath = Join-Path $CertificateDirectory 'gcms-lan-server.cer'
$pemPath = Join-Path $CertificateDirectory 'gcms-lan-server.pem'
$binding = if (Test-Path -LiteralPath $bindingPath -PathType Leaf) { Get-Content -LiteralPath $bindingPath -Raw | ConvertFrom-Json } else { $null }
function Get-StoreCertificate([string]$Thumbprint) { Get-Item -LiteralPath ('Cert:\LocalMachine\My\' + $Thumbprint.ToUpperInvariant()) -ErrorAction Stop }

if ($Action -eq 'Details') {
    if (-not $binding) { 'Approved binding: NOT CONFIGURED (run the Server Certificate Manager, Generate and Configure).'; return }
    $cert = Get-StoreCertificate ([string]$binding.Thumbprint)
    $san = Get-GcmsSanEntries -Certificate $cert
    $localIps = @([Net.NetworkInformation.NetworkInterface]::GetAllNetworkInterfaces() | Where-Object { $_.OperationalStatus -eq 'Up' } |
        ForEach-Object { $_.GetIPProperties().UnicastAddresses } | ForEach-Object { $_.Address.ToString() })
    $notice = Get-GcmsCertificateExpiryNotice -NotAfter $cert.NotAfter
    "Approved endpoint: https://$($binding.Host):$($binding.Port)  (approved IP $($binding.IpAddress), on an active adapter: $(if ($localIps -contains [string]$binding.IpAddress) { 'yes' } else { 'NO' }))"
    "Subject: $($cert.Subject)"
    "Issuer: $($cert.Issuer)"
    "DNS SANs: $($san.Dns -join ', ')"
    "IP SANs: $($san.Ip -join ', ')"
    "Windows thumbprint: $($cert.Thumbprint)"
    "PAIRING CODE for gaming PCs: $(Get-GcmsPairingCode (Get-GcmsSha256 $cert.RawData))   (Client Setup: Get certificate from server > type this code > Trust server)"
    "SHA-256 (full fingerprint): $(Get-GcmsSha256 $cert.RawData)"
    "Valid: $($cert.NotBefore.ToUniversalTime().ToString('u')) to $($cert.NotAfter.ToUniversalTime().ToString('u'))  $(if ($notice.Level -eq 'None') { '(OK)' } else { '(' + $notice.Text + ')' })"
    "Store: LocalMachine\My   Private key usable by $([Security.Principal.WindowsIdentity]::GetCurrent().Name): $(Test-GcmsCurrentIdentityCanUsePrivateKey -Certificate $cert)"
    "Trusted on this PC (chain): $($cert.Verify())"
    "Public trust files: $cerPath$(if (Test-Path -LiteralPath $pemPath) { " and $pemPath" })"
    return
}

if ($Action -eq 'Sync') {
    if (-not $AdministratorAuthorized) { throw 'Authorization (-AdministratorAuthorized) is required to write the approved LAN TLS configuration.' }
    if (-not $binding) { throw 'No approved binding exists yet. Use Generate and Configure first.' }
    $backend = (Resolve-Path -LiteralPath $BackendDirectory).Path
    if (-not ((Test-Path -LiteralPath (Join-Path $backend 'GamingCafe.Api.csproj')) -or (Test-Path -LiteralPath (Join-Path $backend 'GamingCafe.Api.exe')))) { throw 'Select the Backend source or installed Server directory.' }
    $cert = Get-StoreCertificate ([string]$binding.Thumbprint)
    $target = Join-Path $backend 'appsettings.LanTls.json'
    if (Test-Path -LiteralPath $target) { Copy-Item -LiteralPath $target -Destination "$target.$(Get-Date -Format 'yyyyMMddHHmmss').bak" }
    $lan = [ordered]@{ LanTls = [ordered]@{ Enabled = $true; Host = [string]$binding.Host; ExpectedIp = [string]$binding.IpAddress; ListenAddress = '0.0.0.0'; Port = [int]$binding.Port; StoreLocation = 'LocalMachine'; Thumbprint = $cert.Thumbprint; Subject = $cert.Subject } }
    Write-GcmsFileAtomically -Path $target -Bytes ((New-Object Text.UTF8Encoding($false)).GetBytes(($lan | ConvertTo-Json -Depth 5)))
    "Wrote $target from the approved binding (https://$($binding.Host):$($binding.Port)); the certificate is unchanged."
    return
}
# Exporting the PUBLIC certificate reads the store only and writes no key: no elevation needed.
if ($Action -eq 'ExportPublic') {
    if (-not $binding) { throw 'No approved binding exists yet.' }
    $cert = Get-StoreCertificate ([string]$binding.Thumbprint)
    $der = $cert.Export([Security.Cryptography.X509Certificates.X509ContentType]::Cert)
    Write-GcmsFileAtomically -Path $cerPath -Bytes $der
    Write-GcmsFileAtomically -Path $pemPath -Bytes ([Text.Encoding]::ASCII.GetBytes((ConvertTo-GcmsPem -DerBytes $der)))
    "Public certificate (gaming PCs): $cerPath"
    "Public certificate PEM (Node/Vite NODE_EXTRA_CA_CERTS): $pemPath"
    "SHA-256: $(Get-GcmsSha256 $der)"
    "Pairing code for gaming PCs: $(Get-GcmsPairingCode (Get-GcmsSha256 $der))"
    return
}

if (-not $isAdmin) { throw 'Run as a Windows administrator (the Certificate Manager does this for you).' }
if (-not $AdministratorAuthorized) { throw 'Administrator authorization (-AdministratorAuthorized) is required to change the server certificate or endpoint.' }


if (-not $BackendDirectory) { throw 'Give -BackendDirectory (the Backend source folder or the installed Server folder).' }
$backend = (Resolve-Path -LiteralPath $BackendDirectory).Path
if (-not ((Test-Path -LiteralPath (Join-Path $backend 'GamingCafe.Api.csproj')) -or (Test-Path -LiteralPath (Join-Path $backend 'GamingCafe.Api.exe')))) {
    throw 'Select the Backend source or installed Server directory.'
}
$lanTlsPath = Join-Path $backend 'appsettings.LanTls.json'
$historyRoot = Join-Path $CertificateDirectory 'history'

if ($Action -eq 'Rollback') {
    $latest = Get-ChildItem -LiteralPath $historyRoot -Directory -ErrorAction SilentlyContinue | Sort-Object Name -Descending | Select-Object -First 1
    if (-not $latest) { throw 'No saved binding exists to roll back to.' }
    $saved = Get-Content -LiteralPath (Join-Path $latest.FullName 'approved-lan-binding.json') -Raw | ConvertFrom-Json
    $null = Get-StoreCertificate ([string]$saved.Thumbprint)   # the previous certificate must still be present
    foreach ($name in 'approved-lan-binding.json', 'gcms-lan-server.cer', 'gcms-lan-server.pem') {
        $source = Join-Path $latest.FullName $name
        if (Test-Path -LiteralPath $source) { Copy-Item -LiteralPath $source -Destination (Join-Path $CertificateDirectory $name) -Force }
    }
    $savedLanTls = Join-Path $latest.FullName 'appsettings.LanTls.json'
    if (Test-Path -LiteralPath $savedLanTls) { Copy-Item -LiteralPath $savedLanTls -Destination $lanTlsPath -Force }
    "Restored the binding saved at $($latest.Name): https://$($saved.Host):$($saved.Port) (IP $($saved.IpAddress)). Restart the Backend."
    return
}

if (-not $binding -and $Action -ne 'Import') { throw 'No approved binding exists yet. Use Generate and Configure for the first certificate.' }
if (-not $ServerHostname) { $ServerHostname = if ($binding) { [string]$binding.Host } else { $env:COMPUTERNAME } }
if (-not $ServerIp -and $binding) { $ServerIp = [string]$binding.IpAddress }
if (-not $Port) { $Port = if ($binding) { [int]$binding.Port } else { 5022 } }
Assert-GcmsServerSelection -Hostname $ServerHostname -IpAddress $ServerIp -Port $Port
$localIps = @([Net.NetworkInformation.NetworkInterface]::GetAllNetworkInterfaces() | Where-Object { $_.OperationalStatus -eq 'Up' } |
    ForEach-Object { $_.GetIPProperties().UnicastAddresses } | ForEach-Object { $_.Address.ToString() })
if ($localIps -notcontains $ServerIp) { throw "The selected IP $ServerIp is not on an active network adapter of this PC." }
if (-not $BackendAccount) { $BackendAccount = [Security.Principal.WindowsIdentity]::GetCurrent().Name }

$current = if ($binding) { Get-StoreCertificate ([string]$binding.Thumbprint) } else { $null }
$plan = if ($Action -eq 'Import') { 'Import' } else {
    $san = if ($current) { Get-GcmsSanEntries -Certificate $current } else { [pscustomobject]@{ Dns = @(); Ip = @() } }
    Get-GcmsEndpointPlan -Binding $binding -SanDns $san.Dns -SanIp $san.Ip -Hostname $ServerHostname -IpAddress $ServerIp -Port $Port -Renew ($Action -eq 'Renew')
}
if ($plan -eq 'Unchanged') {
    $existingLanTls = if (Test-Path -LiteralPath $lanTlsPath) { (Get-Content -LiteralPath $lanTlsPath -Raw | ConvertFrom-Json).LanTls } else { $null }
    if ($existingLanTls -and $existingLanTls.Enabled -and $existingLanTls.Thumbprint -ieq $binding.Thumbprint -and $existingLanTls.Host -ieq $ServerHostname -and
        $existingLanTls.ExpectedIp -eq $ServerIp -and [int]$existingLanTls.Port -eq $Port) {
        "The approved endpoint already is https://${ServerHostname}:$Port ($ServerIp); nothing was changed."; return
    }
    # The approval is unchanged but this Backend folder has no (or an outdated) LAN TLS file: write it from the approval.
    $plan = 'Rebind'
}
"Plan: $plan for https://${ServerHostname}:$Port (IP $ServerIp)."

# 1. Back up everything that will be replaced.
$history = Join-Path $historyRoot (Get-Date -Format 'yyyyMMdd-HHmmss')
New-Item -ItemType Directory -Path $history -Force | Out-Null
foreach ($file in $bindingPath, $cerPath, $pemPath, $lanTlsPath) { if (Test-Path -LiteralPath $file) { Copy-Item -LiteralPath $file -Destination $history -Force } }

$created = $null; $rootAdded = $false; $committed = $false
try {
    # 2. Select the certificate.
    switch ($plan) {
        'Rebind' { $cert = $current }
        'Import' {
            if (-not $CertificateThumbprint) { throw 'Give -CertificateThumbprint of a certificate in LocalMachine\My.' }
            $cert = Get-StoreCertificate $CertificateThumbprint
            if (-not $cert.HasPrivateKey) { throw 'The imported certificate has no private key in LocalMachine\My.' }
        }
        'NewCertificate' {
            $staging = Join-Path $CertificateDirectory ('.new-' + [Guid]::NewGuid().ToString('N'))
            New-Item -ItemType Directory -Path $staging | Out-Null
            try {
                & (Join-Path $PSScriptRoot 'Configure-LanTls.ps1') -ServerIp $ServerIp -ServerHostname $ServerHostname -ExportDir $staging | Out-Host
                $public = New-Object Security.Cryptography.X509Certificates.X509Certificate2((Join-Path $staging 'gcms-lan-server.cer'))
                try { $created = Get-StoreCertificate $public.Thumbprint } finally { $public.Dispose() }
                $cert = $created
            } finally { Remove-Item -LiteralPath $staging -Recurse -Force -ErrorAction SilentlyContinue }
        }
    }
    # 3. Validate: SAN for the name and IP, Server Authentication, validity, private key usable, trusted chain.
    Assert-LanCertificate -Certificate $cert -ServerHostname $ServerHostname -ServerIp ([Net.IPAddress]::Parse($ServerIp))
    if ($created) {
        $root = New-Object Security.Cryptography.X509Certificates.X509Store('Root', 'LocalMachine')
        try {
            $root.Open('ReadWrite')
            if ($root.Certificates.Find('FindByThumbprint', $cert.Thumbprint, $false).Count -eq 0) {
                $publicOnly = New-Object Security.Cryptography.X509Certificates.X509Certificate2 -ArgumentList @(, $cert.Export('Cert'))
                try { $root.Add($publicOnly); $rootAdded = $true } finally { $publicOnly.Dispose() }
            }
        } finally { $root.Dispose() }
    }
    if (-not $cert.Verify()) { throw 'The certificate chain is not trusted on this PC.' }
    if (-not (Test-GcmsCurrentIdentityCanUsePrivateKey -Certificate $cert)) { throw 'The current administrator cannot use the private key.' }
    # Schannel (SEC_E_UNKNOWN_CREDENTIALS 0x8009030D) fails when the account running the Backend cannot read the key.
    $null = Grant-GcmsPrivateKeyRead -Certificate $cert -Account $BackendAccount
    # 4. Write the new approval: Backend LAN TLS file, binding record, public exports.
    $der = $cert.Export([Security.Cryptography.X509Certificates.X509ContentType]::Cert)
    $sha = Get-GcmsSha256 $der
    $lan = [ordered]@{ LanTls = [ordered]@{ Enabled = $true; Host = $ServerHostname; ExpectedIp = $ServerIp; ListenAddress = '0.0.0.0'; Port = $Port; StoreLocation = 'LocalMachine'; Thumbprint = $cert.Thumbprint; Subject = $cert.Subject } }
    $newBinding = [ordered]@{ Host = $ServerHostname; IpAddress = $ServerIp; Port = $Port; Thumbprint = $cert.Thumbprint; Sha256 = $sha }
    $utf8 = New-Object Text.UTF8Encoding($false)
    Write-GcmsFileAtomically -Path $lanTlsPath -Bytes $utf8.GetBytes(($lan | ConvertTo-Json -Depth 5))
    Write-GcmsFileAtomically -Path $cerPath -Bytes $der
    Write-GcmsFileAtomically -Path $pemPath -Bytes ([Text.Encoding]::ASCII.GetBytes((ConvertTo-GcmsPem -DerBytes $der)))
    Write-GcmsFileAtomically -Path $bindingPath -Bytes $utf8.GetBytes(($newBinding | ConvertTo-Json -Depth 5))
    $committed = $true
} finally {
    if (-not $committed) {
        foreach ($name in 'approved-lan-binding.json', 'gcms-lan-server.cer', 'gcms-lan-server.pem') {
            $saved = Join-Path $history $name
            if (Test-Path -LiteralPath $saved) { Copy-Item -LiteralPath $saved -Destination (Join-Path $CertificateDirectory $name) -Force }
        }
        $savedLanTls = Join-Path $history 'appsettings.LanTls.json'
        if (Test-Path -LiteralPath $savedLanTls) { Copy-Item -LiteralPath $savedLanTls -Destination $lanTlsPath -Force }
        if ($created) {
            if ($rootAdded) {
                $root = New-Object Security.Cryptography.X509Certificates.X509Store('Root', 'LocalMachine')
                try { $root.Open('ReadWrite'); $root.Remove($created) } finally { $root.Dispose() }
            }
            Remove-Item -LiteralPath ('Cert:\LocalMachine\My\' + $created.Thumbprint) -DeleteKey -ErrorAction SilentlyContinue
        }
        Write-Warning "The change did not complete; the previous binding was restored (backup: $history)."
    }
}
"Approved endpoint: https://${ServerHostname}:$Port (IP $ServerIp)"
"Certificate: $($cert.Subject)  SHA-256 $sha  expires $($cert.NotAfter.ToUniversalTime().ToString('u'))"
"PAIRING CODE for gaming PCs: $(Get-GcmsPairingCode $sha)"
"Backend account with private-key read access: $BackendAccount"
"Public trust: $cerPath (gaming PCs)  and  $pemPath (Node/Vite)"
"Previous binding saved in $history; the previous certificate is still in LocalMachine\My (Rollback restores it)."
if ($plan -ne 'Rebind') {
    "NEXT: restart the Backend, then move each gaming PC (no file to copy): Set-AgentEndpoint.ps1 -ServerHost $ServerHostname -ServerPort $Port -FetchFromServer -PairingCode $(Get-GcmsPairingCode $sha)"
} else {
    "NEXT: restart the Backend. The certificate is unchanged; gaming PCs that use '$ServerHostname' keep working. PCs configured with the old IP: Set-AgentEndpoint.ps1 -ServerHost $ServerHostname -ServerPort $Port"
}
