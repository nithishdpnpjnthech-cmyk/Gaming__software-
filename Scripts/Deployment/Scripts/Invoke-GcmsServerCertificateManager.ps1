<# Local elevated management of the approved self-signed LAN TLS certificate. #>
[CmdletBinding()]
param(
    [ValidateSet('Provision','Inspect','Verify')][string]$Action = 'Inspect',
    [string]$ServerHostname = $env:COMPUTERNAME,
    [string]$ServerIp,
    [ValidateRange(1,65535)][int]$Port = 5022,
    [Parameter(Mandatory=$true)][string]$BackendDirectory,
    [string]$BackendAccount,
    [switch]$AdministratorAuthorized
)
Set-StrictMode -Version Latest
$ErrorActionPreference = 'Stop'
. (Join-Path $PSScriptRoot 'Test-LanCertificate.ps1')
. (Join-Path $PSScriptRoot 'GcmsServerCertificateHelpers.ps1')

function Assert-CurrentIdentityCanUsePrivateKey($certificate) {
    $key = [Security.Cryptography.X509Certificates.RSACertificateExtensions]::GetRSAPrivateKey($certificate)
    if (-not $key) { throw 'The current elevated identity cannot access the server private key.' }
    try { $null = $key.SignData([byte[]](1,2,3), [Security.Cryptography.HashAlgorithmName]::SHA256, [Security.Cryptography.RSASignaturePadding]::Pkcs1) }
    finally { $key.Dispose() }
}

if (-not ([Security.Principal.WindowsPrincipal][Security.Principal.WindowsIdentity]::GetCurrent()).IsInRole([Security.Principal.WindowsBuiltInRole]::Administrator)) {
    throw 'Run the certificate manager as a Windows administrator.'
}
Assert-GcmsServerSelection -Hostname $ServerHostname -IpAddress $ServerIp -Port $Port
$ip = [Net.IPAddress]::Parse($ServerIp)
$localIps = @([Net.NetworkInformation.NetworkInterface]::GetAllNetworkInterfaces() | Where-Object {
    $_.OperationalStatus -eq [Net.NetworkInformation.OperationalStatus]::Up
} | ForEach-Object { $_.GetIPProperties().UnicastAddresses | ForEach-Object { $_.Address.ToString() } })
if ($ServerIp -notin $localIps) { throw 'The selected LAN IP is not present on an active local network adapter.' }
$backend = (Resolve-Path -LiteralPath $BackendDirectory -ErrorAction Stop).Path
if (-not ((Test-Path -LiteralPath (Join-Path $backend 'GamingCafe.Api.csproj') -PathType Leaf) -or
          (Test-Path -LiteralPath (Join-Path $backend 'GamingCafe.Api.exe') -PathType Leaf))) {
    throw 'Select the Backend source or published server directory.'
}
$dir = Join-Path $env:ProgramData 'GamingCafe\Certs'
$statePath = Join-Path $dir 'approved-lan-binding.json'
$cerPath = Join-Path $dir 'gcms-lan-server.cer'
$override = Join-Path $backend 'appsettings.LanTls.json'
$processLock = $null
if ($Action -eq 'Provision') {
    if (-not $AdministratorAuthorized) { throw 'Administrator authorization is required before generating a certificate or changing machine trust.' }
    New-Item -ItemType Directory -Path $dir -Force | Out-Null
    $processLock = [IO.File]::Open((Join-Path $dir '.gcms-tls-provision.lock'), [IO.FileMode]::OpenOrCreate, [IO.FileAccess]::ReadWrite, [IO.FileShare]::None)
}
try {
$state = if (Test-Path -LiteralPath $statePath -PathType Leaf) { Get-Content -Raw -LiteralPath $statePath | ConvertFrom-Json } else { $null }

if ($state) { Assert-GcmsExistingBinding -Binding $state -Hostname $ServerHostname -IpAddress $ServerIp -Port $Port }
if ($Action -ne 'Provision' -and -not $state) { throw 'No approved certificate binding has been configured. Use Generate and Configure first.' }
if ($Action -eq 'Provision' -and -not $AdministratorAuthorized) { throw 'Administrator authorization is required before generating a certificate or changing machine trust.' }

if ($state) {
    $cert = Get-Item -LiteralPath ('Cert:\LocalMachine\My\' + (Get-LanCertificateThumbprint $state.Thumbprint)) -ErrorAction Stop
    Assert-LanCertificate -Certificate $cert -ServerHostname $ServerHostname -ServerIp $ip
    Assert-CurrentIdentityCanUsePrivateKey $cert
    if (-not (Test-Path -LiteralPath $override -PathType Leaf)) { throw 'The Backend LAN TLS configuration is missing. No changes were made.' }
    $configured = (Get-Content -LiteralPath $override -Raw | ConvertFrom-Json).LanTls
    if (-not $configured.Enabled -or $configured.Host -ine $state.Host -or $configured.ExpectedIp -ne $state.IpAddress -or [int]$configured.Port -ne [int]$state.Port -or
        $configured.Thumbprint -ine $state.Thumbprint -or $configured.StoreLocation -ine 'LocalMachine') {
        throw 'Backend LAN TLS configuration differs from the approved binding. No changes were made.'
    }
    if (-not $cert.Verify()) { throw 'The approved certificate chain is not trusted locally. No trust or configuration was changed.' }
    if (-not (Test-Path -LiteralPath $cerPath -PathType Leaf)) { throw 'The approved public certificate export is missing; inspect the binding before recovery.' }
    $exported = New-Object Security.Cryptography.X509Certificates.X509Certificate2($cerPath)
    try { if ($exported.Thumbprint -ne $cert.Thumbprint) { throw 'The public certificate differs from the approved binding; no changes were made.' } }
    finally { $exported.Dispose() }
    $sha = [Security.Cryptography.SHA256]::Create()
    try { $existingHash = [BitConverter]::ToString($sha.ComputeHash($cert.RawData)).Replace('-','') } finally { $sha.Dispose() }
    if ($state.Sha256 -ine $existingHash) { throw 'Certificate SHA-256 differs from the approved binding; no changes were made.' }
} elseif ($Action -eq 'Provision') {
    if ((Test-Path -LiteralPath $cerPath) -or (Test-Path -LiteralPath (Join-Path $dir 'gcms-lan-root.cer')) -or (Test-Path -LiteralPath $override)) {
        throw 'A public certificate or LAN TLS configuration already exists outside this manager. Inspect it before adopting or rotating it.'
    }
    foreach ($name in @('appsettings.json','appsettings.Development.json','appsettings.Production.json')) {
        $configPath = Join-Path $backend $name
        if (Test-Path -LiteralPath $configPath -PathType Leaf) {
            $existing = Get-Content -LiteralPath $configPath -Raw | ConvertFrom-Json
            if ($existing.PSObject.Properties['Kestrel'] -and $existing.Kestrel -and $existing.Kestrel.PSObject.Properties['Endpoints'] -and @($existing.Kestrel.Endpoints.PSObject.Properties).Count -gt 0) {
                throw 'Existing Kestrel endpoints conflict with the LAN TLS binding. No configuration was changed.'
            }
            if ($existing.PSObject.Properties['LanTls'] -and $existing.LanTls -and
                (($existing.LanTls.PSObject.Properties['Enabled'] -and $existing.LanTls.Enabled) -or
                 ($existing.LanTls.PSObject.Properties['Thumbprint'] -and $existing.LanTls.Thumbprint))) {
                throw 'Existing LAN TLS configuration requires review. No configuration was changed.'
            }
        }
    }
    New-Item -ItemType Directory -Path $dir -Force | Out-Null
    $staging = Join-Path $dir ('.new-' + [Guid]::NewGuid().ToString('N'))
    New-Item -ItemType Directory -Path $staging | Out-Null
    $cert = $null; $rootAdded = $false; $committed = $false; $generationAttempted = $false
    $createdOverride = $false; $createdExport = $false; $createdState = $false
    $lanJson = $null; $bindingJson = $null
    try {
        $generationAttempted = $true
        & (Join-Path $PSScriptRoot 'Configure-LanTls.ps1') -ServerIp $ServerIp -ServerHostname $ServerHostname -ExportDir $staging | Out-Host
        $public = New-Object Security.Cryptography.X509Certificates.X509Certificate2((Join-Path $staging 'gcms-lan-server.cer'))
        try { $cert = Get-Item -LiteralPath ('Cert:\LocalMachine\My\' + $public.Thumbprint) -ErrorAction Stop }
        finally { $public.Dispose() }
        Assert-LanCertificate -Certificate $cert -ServerHostname $ServerHostname -ServerIp $ip
        $root = New-Object Security.Cryptography.X509Certificates.X509Store('Root','LocalMachine')
        try {
            $root.Open([Security.Cryptography.X509Certificates.OpenFlags]::ReadWrite)
            if ($root.Certificates.Find('FindByThumbprint', $cert.Thumbprint, $false).Count -eq 0) {
                # The byte array must be wrapped: otherwise PowerShell passes each byte as a separate constructor argument.
                $publicOnly = New-Object Security.Cryptography.X509Certificates.X509Certificate2 -ArgumentList @(,$cert.Export('Cert'))
                try { $root.Add($publicOnly); $rootAdded = $true } finally { $publicOnly.Dispose() }
            }
            if (-not $cert.Verify()) { throw 'New certificate failed local chain verification.' }
            # Verify the actual interactive identity can use the key before writing configuration.
            Assert-CurrentIdentityCanUsePrivateKey $cert
            $sha = [Security.Cryptography.SHA256]::Create()
            try { $fingerprint = [BitConverter]::ToString($sha.ComputeHash($cert.RawData)).Replace('-','') } finally { $sha.Dispose() }
            $lan = [ordered]@{ LanTls = [ordered]@{ Enabled = $true; Host = $ServerHostname; ExpectedIp = $ServerIp; ListenAddress = '0.0.0.0'; Port = $Port; StoreLocation = 'LocalMachine'; Thumbprint = $cert.Thumbprint; Subject = $cert.Subject } }
            $binding = [ordered]@{ Host = $ServerHostname; IpAddress = $ServerIp; Port = $Port; Thumbprint = $cert.Thumbprint; Sha256 = $fingerprint }
            $lanJson = $lan | ConvertTo-Json -Depth 5
            $bindingJson = $binding | ConvertTo-Json -Depth 5
            # CreateNew preserves any independently created configuration in a race.
            $utf8 = New-Object Text.UTF8Encoding($false)
            $output = [IO.File]::Open($override, [IO.FileMode]::CreateNew, [IO.FileAccess]::Write, [IO.FileShare]::None)
            $createdOverride = $true
            try { $writer = New-Object IO.StreamWriter($output, $utf8); try { $writer.Write($lanJson) } finally { $writer.Dispose() } } finally { $output.Dispose() }
            [IO.File]::Move((Join-Path $staging 'gcms-lan-server.cer'), $cerPath)
            $createdExport = $true
            $output = [IO.File]::Open($statePath, [IO.FileMode]::CreateNew, [IO.FileAccess]::Write, [IO.FileShare]::None)
            $createdState = $true
            try { $writer = New-Object IO.StreamWriter($output, $utf8); try { $writer.Write($bindingJson) } finally { $writer.Dispose() } } finally { $output.Dispose() }
            $committed = $true
        } finally { $root.Dispose() }
    } finally {
        if (-not $committed) {
            # Delete only artifacts created by this attempt whose contents still match exactly.
            # If an artifact was changed or only partially written, leave it and the key for
            # inspection rather than risking another process's configuration or a live binding.
            $clean = $true
            foreach ($item in @(@{ Path = $statePath; Owned = $createdState; Text = $bindingJson }, @{ Path = $override; Owned = $createdOverride; Text = $lanJson })) {
                $expected = if ($null -ne $item.Text) { [Text.Encoding]::UTF8.GetBytes($item.Text) } else { $null }
                if (-not (Remove-GcmsOwnedFileIfUnchanged -Path $item.Path -Owned $item.Owned -ExpectedBytes $expected)) { $clean = $false }
            }
            $expectedCert = if ($cert) { $cert.RawData } else { $null }
            if (-not (Remove-GcmsOwnedFileIfUnchanged -Path $cerPath -Owned $createdExport -ExpectedBytes $expectedCert)) { $clean = $false }
            if ([IO.File]::Exists($statePath) -or [IO.File]::Exists($override) -or [IO.File]::Exists($cerPath)) { $clean = $false }
            if ($generationAttempted -and -not $cert) { $clean = $false }
            if ($clean -and $cert) {
                try {
                    if ($rootAdded) {
                        $cleanupRoot = New-Object Security.Cryptography.X509Certificates.X509Store('Root','LocalMachine')
                        try { $cleanupRoot.Open([Security.Cryptography.X509Certificates.OpenFlags]::ReadWrite); $cleanupRoot.Remove($cert) }
                        finally { $cleanupRoot.Dispose() }
                    }
                    Remove-Item -LiteralPath ('Cert:\LocalMachine\My\' + $cert.Thumbprint) -DeleteKey -ErrorAction Stop
                } catch { $clean = $false }
            }
            if ($clean) { Write-Warning 'Setup did not complete; newly created certificate and trust were rolled back.' }
            else { Write-Warning 'Setup did not complete. Some new or changed artifacts remain for administrator inspection; no existing certificate was removed.' }
        }
        if (Test-Path -LiteralPath $staging) {
            $resolved = (Resolve-Path -LiteralPath $staging).Path
            if ($resolved -ne [IO.Path]::GetFullPath($staging) -or -not $resolved.StartsWith(([IO.Path]::GetFullPath($dir).TrimEnd('\') + '\'), [StringComparison]::OrdinalIgnoreCase)) {
                throw 'Unexpected certificate staging path; refusing cleanup.'
            }
            Remove-Item -LiteralPath $resolved -Recurse -Force
        }
    }
}

if ($Action -eq 'Provision') {
    # The Backend usually runs as the person who starts it from VS Code, not as the elevated installer identity.
    if (-not $BackendAccount) { $BackendAccount = [Security.Principal.WindowsIdentity]::GetCurrent().Name }
    $null = Grant-GcmsPrivateKeyRead -Certificate $cert -Account $BackendAccount
    Write-Output "Backend account '$BackendAccount' can read the server private key (non-exportable, read-only)."
}
$sha = [Security.Cryptography.SHA256]::Create()
try { $fingerprint = [BitConverter]::ToString($sha.ComputeHash($cert.RawData)).Replace('-','') } finally { $sha.Dispose() }
Write-Output "Subject: $($cert.Subject)"
Write-Output "Windows thumbprint: $($cert.Thumbprint)"
Write-Output "Public certificate SHA-256: $fingerprint"
Write-Output "Expires: $($cert.NotAfter.ToUniversalTime().ToString('u'))"
$expiryNotice = Get-GcmsCertificateExpiryNotice -NotAfter $cert.NotAfter
if ($expiryNotice.Level -ne 'None') { Write-Warning $expiryNotice.Text }
Write-Output "Public certificate: $cerPath"
if ($Action -eq 'Verify' -or $Action -eq 'Provision') {
    try {
        if (-not ('GcmsPinnedHealthCheck' -as [type])) {
            Add-Type -TypeDefinition @'
using System;
using System.Net;
using System.Net.Security;
using System.Security.Cryptography;
public static class GcmsPinnedHealthCheck {
    public static int Get(string url, string expectedSha256) {
        var request = (HttpWebRequest)WebRequest.Create(url);
        request.Timeout = 6000;
        request.AllowAutoRedirect = false;
        request.ServerCertificateValidationCallback = (sender, remote, chain, errors) => {
            if (errors != SslPolicyErrors.None || remote == null) return false;
            using (var hash = SHA256.Create()) {
                string actual = BitConverter.ToString(hash.ComputeHash(remote.GetRawCertData())).Replace("-", "");
                return String.Equals(actual, expectedSha256, StringComparison.Ordinal);
            }
        };
        using (var response = (HttpWebResponse)request.GetResponse()) return (int)response.StatusCode;
    }
}
'@
        }
        foreach ($target in @($ServerHostname, $ServerIp)) {
            $code = [GcmsPinnedHealthCheck]::Get("https://${target}:${Port}/api/health/ready", $fingerprint)
            if ($code -lt 200 -or $code -ge 300) { throw "HTTP $code" }
            Write-Output "HTTPS health verified for ${target}: $code, approved certificate matches."
        }
    } catch {
        $message = 'HTTPS health not verified. Start or restart the Backend with this binding, check hostname resolution and certificate trust, then select Verify connection.'
        if ($Action -eq 'Verify') { throw $message }
        Write-Warning $message
    }
}
} finally { if ($processLock) { $processLock.Dispose() } }
