<#
.SYNOPSIS
    Authorized endpoint migration of an enrolled gaming PC (server IP, hostname or port changed). Keeps the device identity,
    registration and approval; no reinstall or re-enrollment.
.DESCRIPTION
    Runs on the gaming PC in an elevated Windows PowerShell 5.1 (or later) console.
    1. Refuses while a paid session is active or cannot be ruled out (unless -AllowSessionInterruption).
    2. Optional: installs the server's new PUBLIC certificate into LocalMachine\Root, only when its SHA-256 equals the
       fingerprint the administrator read from the GCMS Server Certificate Manager on the server (-ExpectedSha256), it is a
       server-authentication certificate for -ServerHost, and it is not a certificate authority. Never a private key.
    3. Runs GamingCafe.ClientAgent.exe --set-endpoint, which verifies https://<ServerHost>:<ServerPort>/api/health with normal
       certificate validation and only then updates the protected identity binding and agent_config.json together.
    4. Restarts the GamingCafeClientAgent service and waits for it.
    A trust certificate added by this run is removed again if the migration fails.
.EXAMPLE
    .\Set-AgentEndpoint.ps1 -ServerHost cafe-server -ServerPort 5022 -FetchFromServer -PairingCode BD97-7E18-CC86-B2BE-6556
    Easiest: no file to copy. Reads the certificate the server presents (without trusting it) and installs it only when it
    matches the pairing code shown on the Admin PC (Start-LanGCMS.ps1, Certificate Manager > Certificate details).
.EXAMPLE
    .\Set-AgentEndpoint.ps1 -ServerHost cafe-server -ServerPort 5022
.EXAMPLE
    .\Set-AgentEndpoint.ps1 -ServerHost 172.20.10.3 -PublicCertificate D:\gcms-lan-server.cer -ExpectedSha256 3D93...7D68
#>
[CmdletBinding()]
param(
    [Parameter(Mandatory = $true)][string]$ServerHost,
    [ValidateRange(1, 65535)][int]$ServerPort = 5022,
    [string]$PublicCertificate,
    [string]$ExpectedSha256,
    # Read the certificate from https://<ServerHost>:<ServerPort> instead of a .cer file (needs -PairingCode or -ExpectedSha256).
    [switch]$FetchFromServer,
    # The 20-character pairing code shown on the Admin PC (first 80 bits of the SHA-256), e.g. BD97-7E18-CC86-B2BE-6556.
    [string]$PairingCode,
    [switch]$AllowSessionInterruption
)
Set-StrictMode -Version Latest
$ErrorActionPreference = 'Stop'

function Test-GcmsEndpointTrustCertificate {
    # Pure validation of a candidate public trust certificate. Returns $null when acceptable, otherwise the reason.
    param([Parameter(Mandatory = $true)][byte[]]$Bytes, [Parameter(Mandatory = $true)][string]$ExpectedSha256, [Parameter(Mandatory = $true)][string]$HostName)
    $type = try { [Security.Cryptography.X509Certificates.X509Certificate2]::GetCertContentType($Bytes) } catch { [Security.Cryptography.X509Certificates.X509ContentType]::Unknown }
    if ($type -ne [Security.Cryptography.X509Certificates.X509ContentType]::Cert) {
        return 'Only a single public X.509 certificate (.cer) is accepted; private-key containers are refused.'
    }
    $certificate = New-Object Security.Cryptography.X509Certificates.X509Certificate2 -ArgumentList @(, $Bytes)
    try {
        if ($certificate.HasPrivateKey) { return 'The file contains a private key; only the public certificate may be installed on a gaming PC.' }
        $sha = [Security.Cryptography.SHA256]::Create()
        try { $actual = [BitConverter]::ToString($sha.ComputeHash($certificate.RawData)).Replace('-', '') } finally { $sha.Dispose() }
        # The full fingerprint (64 hex digits) or the pairing code (its first 20 hex digits) from the Admin PC.
        $expected = ($ExpectedSha256 -replace '[\s:-]', '').ToUpperInvariant()
        if ($expected.Length -ne 64 -and $expected.Length -ne 20) {
            return 'Give the 20-character pairing code (e.g. BD97-7E18-CC86-B2BE-6556) or the full 64-character SHA-256 fingerprint.'
        }
        if (-not $actual.StartsWith($expected, [StringComparison]::Ordinal)) {
            return "The certificate (SHA-256 $actual) does not match the pairing code / fingerprint from the Admin PC. It was not installed: check the server name and ask the administrator."
        }
        $now = Get-Date
        if ($certificate.NotBefore -gt $now -or $certificate.NotAfter -le $now) { return 'The certificate is not currently valid.' }
        $serverAuth = @($certificate.Extensions | Where-Object { $_ -is [Security.Cryptography.X509Certificates.X509EnhancedKeyUsageExtension] } |
            ForEach-Object { $_.EnhancedKeyUsages } | Where-Object { $_.Value -eq '1.3.6.1.5.5.7.3.1' })
        if ($serverAuth.Count -eq 0) { return 'The certificate does not permit Server Authentication.' }
        if (@($certificate.Extensions | Where-Object { $_ -is [Security.Cryptography.X509Certificates.X509BasicConstraintsExtension] -and $_.CertificateAuthority }).Count -gt 0) {
            return 'A certificate authority cannot be installed through endpoint migration.'
        }
        $sanNames = @()
        foreach ($extension in @($certificate.Extensions | Where-Object { $_.Oid.Value -eq '2.5.29.17' })) {
            $sanNames += @($extension.Format($false) -split ',\s*' | ForEach-Object { ($_ -replace '^[^=]+=', '').Trim() })   # labels are localized; keep only the value
        }
        if ($sanNames -notcontains $HostName) { return "The certificate does not name '$HostName' (it names: $($sanNames -join ', '))." }
        return $null
    } finally { $certificate.Dispose() }
}

function Get-GcmsPresentedCertificate {
    # Reads the certificate the server presents WITHOUT trusting it: the validation callback records it and rejects the
    # connection, so no request is ever sent. Returns the DER bytes, or $null. IPv4 addresses are tried first.
    param([Parameter(Mandatory = $true)][string]$HostName, [Parameter(Mandatory = $true)][int]$Port)
    $addresses = @([Net.Dns]::GetHostAddresses($HostName) | Sort-Object { if ($_.AddressFamily -eq 'InterNetwork') { 0 } else { 1 } })
    foreach ($address in $addresses) {
        $box = @{ Bytes = $null }
        $client = New-Object Net.Sockets.TcpClient($address.AddressFamily)
        try {
            $connect = $client.ConnectAsync($address, $Port)
            if (-not $connect.Wait(4000) -or -not $client.Connected) { continue }
            $callback = [Net.Security.RemoteCertificateValidationCallback]{
                param($sender, $certificate, $chain, $errors)
                if ($certificate) { $box.Bytes = $certificate.GetRawCertData() }
                return $false   # capture only: never trusted, never used
            }.GetNewClosure()
            $ssl = New-Object Net.Security.SslStream($client.GetStream(), $false, $callback)
            $ssl.ReadTimeout = 6000; $ssl.WriteTimeout = 6000
            try { $ssl.AuthenticateAsClient($HostName) } catch { }   # expected: the callback rejects every certificate
            finally { $ssl.Dispose() }
        } catch { } finally { $client.Dispose() }
        if ($box.Bytes) { return , $box.Bytes }
    }
    $null
}

if ($env:GCMS_SET_ENDPOINT_FUNCTIONS_ONLY -eq '1') { return }

$principal = New-Object Security.Principal.WindowsPrincipal([Security.Principal.WindowsIdentity]::GetCurrent())
if (-not $principal.IsInRole([Security.Principal.WindowsBuiltInRole]::Administrator)) { throw 'Open an elevated PowerShell console (Run as administrator).' }
if ([Uri]::CheckHostName($ServerHost) -eq [UriHostNameType]::Unknown) { throw 'Specify a valid server hostname or IP address.' }
$agentExe = Join-Path $env:ProgramFiles 'GamingCafe\Agent\GamingCafe.ClientAgent.exe'
if (-not (Test-Path -LiteralPath $agentExe -PathType Leaf)) { throw 'The GamingCafe Client Agent is not installed on this PC. Run GamingCafe.ClientSetup.exe.' }

$guard = & { $ErrorActionPreference = 'Continue'; & $agentExe --check-session-guard | Out-Host; $LASTEXITCODE }
if ($guard -ne 0 -and -not $AllowSessionInterruption) {
    throw "A paid session is active or cannot be ruled out on this PC (guard exit $guard). Nothing was changed. End the session first."
}

$addedThumbprint = $null
if ($PairingCode -and -not $ExpectedSha256) { $ExpectedSha256 = $PairingCode }
if ($FetchFromServer -and $PublicCertificate) { throw 'Use either -FetchFromServer or -PublicCertificate, not both.' }
if ($PublicCertificate -or $FetchFromServer) {
    if (-not $ExpectedSha256) { throw 'Give -PairingCode (shown on the Admin PC by Start-LanGCMS.ps1 or the Certificate Manager) or -ExpectedSha256.' }
    if ($FetchFromServer) {
        $bytes = Get-GcmsPresentedCertificate -HostName $ServerHost -Port $ServerPort
        if (-not $bytes) { throw "No HTTPS certificate could be read from ${ServerHost}:$ServerPort. Check that the server is running and the firewall allows the port. Nothing was changed." }
    } else {
        $bytes = [IO.File]::ReadAllBytes((Resolve-Path -LiteralPath $PublicCertificate).Path)
    }
    $problem = Test-GcmsEndpointTrustCertificate -Bytes $bytes -ExpectedSha256 $ExpectedSha256 -HostName $ServerHost
    if ($problem) { throw $problem }
    $certificate = New-Object Security.Cryptography.X509Certificates.X509Certificate2 -ArgumentList @(, $bytes)
    $store = New-Object Security.Cryptography.X509Certificates.X509Store('Root', 'LocalMachine')
    try {
        $store.Open([Security.Cryptography.X509Certificates.OpenFlags]::ReadWrite)
        if ($store.Certificates.Find('FindByThumbprint', $certificate.Thumbprint, $false).Count -eq 0) {
            $store.Add($certificate)
            $addedThumbprint = $certificate.Thumbprint
            Write-Host "[OK] Installed the verified public server certificate (thumbprint $($certificate.Thumbprint); matches the Admin PC code)." -ForegroundColor Green
        } else {
            Write-Host '[SKIP] The verified public server certificate is already trusted.' -ForegroundColor Yellow
        }
    } finally { $store.Dispose(); $certificate.Dispose() }
}

$exit = & { $ErrorActionPreference = 'Continue'; & $agentExe --set-endpoint "https://${ServerHost}:${ServerPort}" | Out-Host; $LASTEXITCODE }
if ($exit -ne 0) {
    if ($addedThumbprint) {
        $store = New-Object Security.Cryptography.X509Certificates.X509Store('Root', 'LocalMachine')
        try {
            $store.Open([Security.Cryptography.X509Certificates.OpenFlags]::ReadWrite)
            foreach ($match in $store.Certificates.Find('FindByThumbprint', $addedThumbprint, $false)) { $store.Remove($match) }
        } finally { $store.Dispose() }
        Write-Warning 'The certificate added by this run was removed again.'
    }
    throw "Endpoint migration failed (Agent exit code $exit). The PC keeps its previous endpoint; see the message above."
}
Restart-Service -Name GamingCafeClientAgent
(Get-Service -Name GamingCafeClientAgent).WaitForStatus('Running', [TimeSpan]::FromSeconds(30))
Write-Host "[OK] This PC now uses https://${ServerHost}:${ServerPort} with its existing device identity. Confirm it shows Online in Admin." -ForegroundColor Green
