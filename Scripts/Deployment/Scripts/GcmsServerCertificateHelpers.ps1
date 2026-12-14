# Shared validation for the local certificate manager; no certificate-store mutation.
function Assert-GcmsServerSelection {
    param([string]$Hostname, [string]$IpAddress, [int]$Port)
    if ([Uri]::CheckHostName($Hostname) -ne [UriHostNameType]::Dns) { throw 'Enter a DNS hostname for the server.' }
    $ip = $null
    if (-not [Net.IPAddress]::TryParse($IpAddress, [ref]$ip) -or
        $ip.AddressFamily -ne [Net.Sockets.AddressFamily]::InterNetwork -or
        [Net.IPAddress]::IsLoopback($ip) -or $ip.ToString() -match '^(0\.|169\.254\.|255\.)') {
        throw 'Select a usable LAN IPv4 address.'
    }
    if ($Port -lt 1 -or $Port -gt 65535) { throw 'HTTPS port must be between 1 and 65535.' }
}

function Assert-GcmsExistingBinding {
    param($Binding, [string]$Hostname, [string]$IpAddress, [int]$Port)
    if (-not $Binding -or $Binding.Host -ine $Hostname -or $Binding.IpAddress -ne $IpAddress -or
        [int]$Binding.Port -ne $Port -or $Binding.Thumbprint -notmatch '^[A-Fa-f0-9]{40}$') {
        throw 'The existing approved binding differs. Certificate rotation requires a separate authorized migration; the existing certificate was not changed.'
    }
}

function Remove-GcmsOwnedFileIfUnchanged {
    param([string]$Path, [bool]$Owned, [byte[]]$ExpectedBytes)
    if (-not $Owned -or -not [IO.File]::Exists($Path)) { return $true }
    try {
        if ($null -eq $ExpectedBytes -or [Convert]::ToBase64String([IO.File]::ReadAllBytes($Path)) -cne [Convert]::ToBase64String($ExpectedBytes)) { return $false }
        [IO.File]::Delete($Path)
        return $true
    } catch { return $false }
}

# ---- Startup readiness and Backend-identity key access (no certificate-store mutation except the explicit grant) ----

function Get-GcmsBindingProblems {
    <# Pure comparison of the approved binding with this machine; returns a list of plain-language problems. #>
    param($Binding, [string]$CurrentHostname, [string[]]$LocalIpAddresses, [string[]]$ResolvedHostAddresses = @())
    $problems = New-Object System.Collections.Generic.List[string]
    $approvedLabel = ([string]$Binding.Host).Split('.')[0]
    $currentLabel = ([string]$CurrentHostname).Split('.')[0]
    $resolvesLocally = @($ResolvedHostAddresses | Where-Object {
        $candidate = $null
        [Net.IPAddress]::TryParse($_, [ref]$candidate) -and $candidate.AddressFamily -eq [Net.Sockets.AddressFamily]::InterNetwork -and
            -not [Net.IPAddress]::IsLoopback($candidate) -and $LocalIpAddresses -contains $candidate.ToString()
    }).Count -gt 0
    if ($approvedLabel -ine $currentLabel -and -not $resolvesLocally) {
        $problems.Add("The Windows hostname is now '$CurrentHostname' but the approved certificate was issued for '$($Binding.Host)'. Rotate the certificate in the GCMS Server Certificate Manager.")
    }
    if ($LocalIpAddresses -notcontains [string]$Binding.IpAddress -and -not $resolvesLocally) {
        $problems.Add("The approved LAN address $($Binding.IpAddress) is not on any active network adapter. Reconnect the adapter or rotate the certificate for the new address in the GCMS Server Certificate Manager.")
    }
    return ,$problems.ToArray()
}

function Get-GcmsCertificateExpiryNotice {
    param([Parameter(Mandatory=$true)][datetime]$NotAfter, [datetime]$Now = (Get-Date))
    $remaining = [Math]::Floor(($NotAfter.ToUniversalTime() - $Now.ToUniversalTime()).TotalDays)
    if ($remaining -lt 0) { return @{ Level = 'Expired'; Text = 'The server certificate has expired.' } }
    if ($remaining -le 7) { return @{ Level = 'Critical'; Text = "The server certificate expires in $remaining day(s). Renew it now." } }
    if ($remaining -le 30) { return @{ Level = 'Warning'; Text = "The server certificate expires in $remaining day(s). Plan an authorized renewal." } }
    return @{ Level = 'None'; Text = '' }
}

function Assert-GcmsBackendAccount {
    <# The account that runs the Backend may read the private key. Broad groups are never acceptable. #>
    param([Parameter(Mandatory=$true)][string]$Account)
    try { $sid = (New-Object Security.Principal.NTAccount($Account)).Translate([Security.Principal.SecurityIdentifier]) }
    catch { throw "The Backend account '$Account' could not be resolved on this computer." }
    $broad = @('S-1-1-0', 'S-1-5-11', 'S-1-5-32-545', 'S-1-5-32-546', 'S-1-5-7', 'S-1-5-4', 'S-1-2-0')
    if ($broad -contains $sid.Value) { throw "Refusing to grant private-key access to the broad group '$Account'. Name the exact Backend account." }
    return $sid
}

function Get-GcmsPrivateKeyFilePath {
    param([Parameter(Mandatory=$true)]$Certificate)
    $rsa = [Security.Cryptography.X509Certificates.RSACertificateExtensions]::GetRSAPrivateKey($Certificate)
    if (-not $rsa) { throw 'The certificate has no accessible RSA private key.' }
    try {
        $name = if ($rsa -is [Security.Cryptography.RSACng]) { $rsa.Key.UniqueName } else { $rsa.CspKeyContainerInfo.UniqueKeyContainerName }
    } finally { $rsa.Dispose() }
    foreach ($folder in @((Join-Path $env:ProgramData 'Microsoft\Crypto\Keys'), (Join-Path $env:ProgramData 'Microsoft\Crypto\RSA\MachineKeys'))) {
        $candidate = Join-Path $folder $name
        if (Test-Path -LiteralPath $candidate -PathType Leaf) { return $candidate }
    }
    throw 'The private-key file for the certificate could not be located.'
}

function Grant-GcmsPrivateKeyRead {
    <# Gives the Backend account read access to the server key, and nothing else. The key stays non-exportable. #>
    param([Parameter(Mandatory=$true)]$Certificate, [Parameter(Mandatory=$true)][string]$Account)
    $sid = Assert-GcmsBackendAccount -Account $Account
    $path = Get-GcmsPrivateKeyFilePath -Certificate $Certificate
    $acl = Get-Acl -LiteralPath $path
    $rule = New-Object Security.AccessControl.FileSystemAccessRule($sid, [Security.AccessControl.FileSystemRights]::Read, [Security.AccessControl.AccessControlType]::Allow)
    $acl.AddAccessRule($rule)
    Set-Acl -LiteralPath $path -AclObject $acl
    return $path
}

function Test-GcmsCurrentIdentityCanUsePrivateKey {
    <# The real check, run as the identity that will start the Backend (for example the non-elevated VS Code user). #>
    param([Parameter(Mandatory=$true)]$Certificate)
    try {
        $key = [Security.Cryptography.X509Certificates.RSACertificateExtensions]::GetRSAPrivateKey($Certificate)
        if (-not $key) { return $false }
        try { $null = $key.SignData([byte[]](1,2,3), [Security.Cryptography.HashAlgorithmName]::SHA256, [Security.Cryptography.RSASignaturePadding]::Pkcs1); return $true }
        finally { $key.Dispose() }
    } catch { return $false }
}

function Test-GcmsServerStartupReadiness {
    <#
    Verifies the approved binding before the Backend starts: certificate present, unexpired, name/SAN compatible, key
    usable by the current identity, hostname and LAN address unchanged. Returns Problems (blocking) and Warnings.
    #>
    param(
        [Parameter(Mandatory=$true)]$Binding,
        [string]$CurrentHostname = $env:COMPUTERNAME,
        [string[]]$LocalIpAddresses,
        [string[]]$ResolvedHostAddresses,
        $Certificate
    )
    if (-not $LocalIpAddresses) {
        $LocalIpAddresses = @([Net.NetworkInformation.NetworkInterface]::GetAllNetworkInterfaces() | Where-Object {
            $_.OperationalStatus -eq [Net.NetworkInformation.OperationalStatus]::Up
        } | ForEach-Object { $_.GetIPProperties().UnicastAddresses | ForEach-Object { $_.Address.ToString() } })
    }
    $problems = New-Object System.Collections.Generic.List[string]
    $warnings = New-Object System.Collections.Generic.List[string]
    if (-not $PSBoundParameters.ContainsKey('ResolvedHostAddresses')) {
        $ResolvedHostAddresses = @()
        if ($LocalIpAddresses -notcontains [string]$Binding.IpAddress -or ([string]$Binding.Host).Split('.')[0] -ine ([string]$CurrentHostname).Split('.')[0]) {
            try { $ResolvedHostAddresses = @([Net.Dns]::GetHostAddresses([string]$Binding.Host) | ForEach-Object { $_.ToString() }) } catch { }
        }
    }
    foreach ($p in (Get-GcmsBindingProblems -Binding $Binding -CurrentHostname $CurrentHostname -LocalIpAddresses $LocalIpAddresses -ResolvedHostAddresses $ResolvedHostAddresses)) { $problems.Add($p) }
    if ($LocalIpAddresses -notcontains [string]$Binding.IpAddress -and $problems.Count -eq 0) {
        $warnings.Add('The approved hostname resolves to this server at a different IP. Clients using the previous IP require authorized endpoint migration.')
    }
    if (-not $Certificate) {
        $path = 'Cert:\LocalMachine\My\' + ([string]$Binding.Thumbprint).ToUpperInvariant()
        if (Test-Path -LiteralPath $path) { $Certificate = Get-Item -LiteralPath $path }
    }
    if (-not $Certificate) {
        $problems.Add('The approved server certificate is not in the LocalMachine certificate store. Run the GCMS Server Certificate Manager as an administrator and choose Generate and Configure.')
    } else {
        $notice = Get-GcmsCertificateExpiryNotice -NotAfter $Certificate.NotAfter
        if ($notice.Level -eq 'Expired') { $problems.Add($notice.Text + ' Renew it in the GCMS Server Certificate Manager.') }
        elseif ($notice.Level -ne 'None') { $warnings.Add($notice.Text) }
        try { Assert-LanCertificate -Certificate $Certificate -ServerHostname ([string]$Binding.Host) -ServerIp ([Net.IPAddress]::Parse([string]$Binding.IpAddress)) }
        catch { $problems.Add("The certificate no longer matches the approved name and address: $($_.Exception.Message)") }
        if (-not (Test-GcmsCurrentIdentityCanUsePrivateKey -Certificate $Certificate)) {
            $problems.Add("The account starting the Backend ($([Security.Principal.WindowsIdentity]::GetCurrent().Name)) cannot use the server private key. Run the GCMS Server Certificate Manager as an administrator, enter this account as the Backend account and choose Generate and Configure.")
        }
    }
    return [pscustomobject]@{ Problems = $problems.ToArray(); Warnings = $warnings.ToArray() }
}
