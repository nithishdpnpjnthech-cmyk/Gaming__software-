<#
.SYNOPSIS
    One place to configure GCMS on PC1: writes Backend\.env and Frontend\.env together for Local, Lan or Production, from one
    selected hostname / IP / port, and checks the selection against the approved server certificate.
.DESCRIPTION
    Local       Backend https://localhost:7071 (+ http://localhost:5268) with the trusted .NET development certificate, Vite
                http://localhost:5173, in-memory development database. Independent of Wi-Fi/LAN IP; never uses LAN certificates.
    Lan         Two-PC testing from this workspace: Backend https://<host>:5022 with the approved LAN certificate, Vite proxies to it
                and trusts the exported public PEM. The adapter list detects Wi-Fi and Ethernet IPv4 addresses (virtual
                adapters excluded unless -IncludeVirtualAdapters). When the selection differs from the approved certificate the
                script says so and, with -ApplyCertificateChange in an elevated console, runs the authorized Certificate Manager
                endpoint change (reusing the certificate when it already covers the name and address).
    Production  The installed Server (Production environment); endpoints and secrets come from the protected server configuration.
    The previous files are backed up to .local\config-backups\<time>, and each mode's files are saved in
    .local\config-profiles\<mode> so switching back restores them. Settings not managed by this script (for example a
    development Jwt__SecretKey) are kept. Values are never printed.
.EXAMPLE
    .\Configure-GCMS.ps1 -Mode Local
.EXAMPLE
    .\Configure-GCMS.ps1 -Mode Lan                     # choose the Wi-Fi/Ethernet address interactively
.EXAMPLE
    .\Configure-GCMS.ps1 -Mode Lan -ServerIp 172.20.10.3 -ApplyCertificateChange   # elevated: also update the approved certificate
.EXAMPLE
    .\Configure-GCMS.ps1 -ListAdapters
#>
[CmdletBinding()]
param(
    [ValidateSet('Local', 'Lan', 'Production')][string]$Mode = 'Local',
    [string]$ServerHost,
    [string]$ServerIp,
    [ValidateRange(1, 65535)][int]$HttpsPort,
    [ValidateRange(0, 65535)][int]$HttpPort = 5268,
    [ValidateRange(1, 65535)][int]$FrontendPort = 5173,
    [switch]$ListAdapters,
    [switch]$IncludeVirtualAdapters,
    [switch]$NonInteractive,
    [switch]$ApplyCertificateChange,
    # Lan mode prefers the approved hostname (no certificate change when the network/IP changes). Force an IP-based endpoint:
    [switch]$UseIpAddress,
    [string]$BackendAccount,
    # LAN mode: create/update the LAN-scoped inbound rule for the HTTPS port (administrator; asks for confirmation unless
    # -ApproveFirewallChange). Never disables Windows Firewall; never opens PostgreSQL. Undo: the printed Rollback command.
    [switch]$ConfigureFirewall,
    [switch]$ApproveFirewallChange
)
Set-StrictMode -Version Latest
$ErrorActionPreference = 'Stop'

function Get-GcmsAdapterCandidates {
    # Active IPv4 addresses a gaming PC can reach. Virtual switches (Hyper-V/WSL vEthernet, VMware, VirtualBox, VPN TAP) are
    # excluded by default; adapters with a default gateway are listed first.
    param([switch]$IncludeVirtual)
    $virtual = 'Hyper-V|vEthernet|VMware|VirtualBox|WSL|TAP-|Npcap|Bluetooth|Virtual'
    $result = foreach ($nic in [Net.NetworkInformation.NetworkInterface]::GetAllNetworkInterfaces()) {
        if ($nic.OperationalStatus -ne 'Up' -or $nic.NetworkInterfaceType -in @('Loopback', 'Tunnel')) { continue }
        $isVirtual = ($nic.Description -match $virtual) -or ($nic.Name -match $virtual)
        if ($isVirtual -and -not $IncludeVirtual) { continue }
        $properties = $nic.GetIPProperties()
        foreach ($unicast in $properties.UnicastAddresses) {
            $address = $unicast.Address
            if ($address.AddressFamily -ne 'InterNetwork' -or [Net.IPAddress]::IsLoopback($address) -or $address.ToString().StartsWith('169.254.')) { continue }
            [pscustomobject]@{
                Kind = if ($nic.NetworkInterfaceType -eq 'Wireless80211') { 'Wi-Fi' } elseif ($isVirtual) { 'Virtual' } else { 'Ethernet' }
                Name = $nic.Name; Address = $address.ToString(); Prefix = $unicast.PrefixLength
                HasGateway = @($properties.GatewayAddresses | Where-Object { $_.Address.AddressFamily -eq 'InterNetwork' }).Count -gt 0
            }
        }
    }
    @($result | Sort-Object @{ Expression = { if ($_.HasGateway) { 0 } else { 1 } } }, Kind, Name)
}

function Get-GcmsNetworkCidr {
    # The IPv4 network of an address, e.g. 172.20.10.3 /28 -> 172.20.10.0/28 (the firewall rule admits only this LAN).
    param([Parameter(Mandatory = $true)][string]$Address, [Parameter(Mandatory = $true)][int]$Prefix)
    $bytes = [Net.IPAddress]::Parse($Address).GetAddressBytes()
    for ($i = 0; $i -lt 4; $i++) {
        $bits = [Math]::Max(0, [Math]::Min(8, $Prefix - 8 * $i))
        $bytes[$i] = $bytes[$i] -band [byte]((0xFF -shl (8 - $bits)) -band 0xFF)
    }
    "$(([Net.IPAddress]::new($bytes)).ToString())/$Prefix"
}

function New-GcmsEnvironmentProfile {
    # The settings both files receive for one mode. Pure: the same inputs always give the same files.
    param([Parameter(Mandatory = $true)][string]$Mode, [string]$ServerHost, [string]$ServerIp, [int]$HttpsPort, [int]$HttpPort,
          [int]$FrontendPort, [string]$RepositoryRoot, [string]$TrustPem)
    $backend = [ordered]@{}; $frontend = [ordered]@{}
    switch ($Mode) {
        'Local' {
            if (-not $HttpsPort) { $HttpsPort = 7071 }
            $backend['GCMS_ENVIRONMENT'] = 'Development'
            $backend['GCMS_TLS_MODE'] = 'DevelopmentCertificate'
            $backend['GCMS_SERVER_HOST'] = 'localhost'
            $backend['GCMS_BACKEND_HTTPS_PORT'] = "$HttpsPort"
            $backend['GCMS_BACKEND_HTTP_PORT'] = if ($HttpPort -gt 0) { "$HttpPort" } else { 'off' }
            $backend['GCMS_DATABASE_PROVIDER'] = 'InMemory'
            $backend['GCMS_ALLOWED_ORIGINS'] = "http://localhost:$FrontendPort,http://127.0.0.1:$FrontendPort"
            $backend['GCMS_LOG_LEVEL'] = 'Information'
            $backend['GCMS_DATA_PROTECTION_KEYS'] = (Join-Path $RepositoryRoot '.local\dev-keyring')
            $frontend['VITE_APP_ENVIRONMENT'] = 'Local'
            $frontend['VITE_DEV_PORT'] = "$FrontendPort"
            $frontend['VITE_DEV_PROXY_TARGET'] = "https://localhost:$HttpsPort"
            $frontend['GCMS_NODE_EXTRA_CA_CERTS'] = ''
        }
        'Lan' {
            if (-not $HttpsPort) { $HttpsPort = 5022 }
            $backend['GCMS_ENVIRONMENT'] = 'Development'
            $backend['GCMS_TLS_MODE'] = 'LanCertificate'
            $backend['GCMS_SERVER_HOST'] = $ServerHost
            if ($ServerIp) { $backend['GCMS_SERVER_IP'] = $ServerIp }   # omitted for a hostname-only endpoint
            $backend['GCMS_LISTEN_ADDRESS'] = '0.0.0.0'
            $backend['GCMS_BACKEND_HTTPS_PORT'] = "$HttpsPort"
            $backend['GCMS_DATABASE_PROVIDER'] = 'PostgreSql'
            $backend['GCMS_ALLOWED_ORIGINS'] = "http://localhost:$FrontendPort,https://${ServerHost}:$HttpsPort"
            $backend['GCMS_LOG_LEVEL'] = 'Information'
            $frontend['VITE_APP_ENVIRONMENT'] = 'Lan'
            $frontend['VITE_DEV_PORT'] = "$FrontendPort"
            $frontend['VITE_DEV_PROXY_TARGET'] = "https://${ServerHost}:$HttpsPort"
            $frontend['GCMS_NODE_EXTRA_CA_CERTS'] = $TrustPem
        }
        'Production' {
            $backend['GCMS_ENVIRONMENT'] = 'Production'
            $backend['GCMS_TLS_MODE'] = 'Production'
            if ($ServerHost) { $backend['GCMS_SERVER_HOST'] = $ServerHost }
            $backend['GCMS_LOG_LEVEL'] = 'Information'
            $frontend['VITE_APP_ENVIRONMENT'] = 'Production'
            $frontend['VITE_DEV_PORT'] = "$FrontendPort"
            $frontend['VITE_DEV_PROXY_TARGET'] = if ($ServerHost) { "https://${ServerHost}:$(if ($HttpsPort) { $HttpsPort } else { 5022 })" } else { '' }
            $frontend['GCMS_NODE_EXTRA_CA_CERTS'] = $TrustPem
        }
    }
    [pscustomobject]@{ Backend = $backend; Frontend = $frontend; HttpsPort = $HttpsPort }
}

function Format-GcmsEnvFile {
    # Managed settings first, then every unmanaged setting of the existing file unchanged (secrets included, never shown).
    param([Parameter(Mandatory = $true)][System.Collections.IDictionary]$Settings, [string[]]$Header, [AllowNull()][string]$ExistingText)
    $lines = New-Object System.Collections.Generic.List[string]
    foreach ($h in $Header) { $lines.Add("# $h") }
    $lines.Add('')
    foreach ($key in $Settings.Keys) { $lines.Add("$key=$($Settings[$key])") }
    $preserved = @()
    foreach ($raw in (($ExistingText -as [string]) -split "`r?`n")) {
        $line = $raw.Trim()
        if (-not $line -or $line.StartsWith('#')) { continue }
        $split = $line.IndexOf('=')
        if ($split -lt 1) { continue }
        $key = $line.Substring(0, $split).Trim()
        # GCMS_ and VITE_ settings belong to this script and follow the selected mode; everything else is kept.
        if (-not $Settings.Contains($key) -and $key -notmatch '^(GCMS_|VITE_)') { $preserved += $raw }
    }
    if ($preserved.Count -gt 0) {
        $lines.Add(''); $lines.Add('# Preserved settings (not managed by Configure-GCMS.ps1)')
        foreach ($p in $preserved) { $lines.Add($p) }
    }
    ($lines -join "`r`n") + "`r`n"
}

if ($MyInvocation.InvocationName -eq '.' -or $env:GCMS_CONFIGURE_FUNCTIONS_ONLY -eq '1') { return }

$root = $PSScriptRoot
. (Join-Path $root 'Scripts\Tools\Dev\GcmsDevHelpers.ps1')
$backendEnv = Join-Path $root 'Backend\.env'
$frontendEnv = Join-Path $root 'Frontend\.env'
$candidates = @(Get-GcmsAdapterCandidates -IncludeVirtual:$IncludeVirtualAdapters)
if ($ListAdapters) {
    "Hostname: $env:COMPUTERNAME"
    if ($candidates.Count -eq 0) { 'No active IPv4 network address.' }
    $i = 0; foreach ($c in $candidates) { $i++; "{0}. {1,-8} {2,-15} /{3}  {4}{5}" -f $i, $c.Kind, $c.Address, $c.Prefix, $c.Name, $(if ($c.HasGateway) { '  (default gateway)' } else { '' }) }
    return
}

$trustPem = ''
$hostnameOnly = $false
$bindingPath = Join-Path $env:ProgramData 'GamingCafe\Certs\approved-lan-binding.json'
$binding = if (Test-Path -LiteralPath $bindingPath -PathType Leaf) { Get-Content -LiteralPath $bindingPath -Raw | ConvertFrom-Json } else { $null }
if ($Mode -eq 'Lan') {
    if (-not $ServerHost) { $ServerHost = if ($binding) { [string]$binding.Host } else { $env:COMPUTERNAME } }
    if (-not $ServerIp) {
        if ($candidates.Count -eq 0) { throw 'No active Wi-Fi or Ethernet IPv4 address was found. Connect to the network first.' }
        if ($NonInteractive -or $candidates.Count -eq 1) { $ServerIp = $candidates[0].Address }
        else {
            'Select the address gaming PCs will reach this server on:'
            $i = 0; foreach ($c in $candidates) { $i++; "  {0}. {1,-8} {2,-15} {3}{4}" -f $i, $c.Kind, $c.Address, $c.Name, $(if ($c.HasGateway) { '  (default gateway)' } else { '' }) }
            $choice = Read-Host "Number [1]"
            if (-not $choice) { $choice = '1' }
            $index = 0
            if (-not [int]::TryParse($choice, [ref]$index) -or $index -lt 1 -or $index -gt $candidates.Count) { throw 'Invalid selection.' }
            $ServerIp = $candidates[$index - 1].Address
        }
    }
    if (@($candidates | Where-Object { $_.Address -eq $ServerIp }).Count -eq 0 -and @(Get-GcmsAdapterCandidates -IncludeVirtual | Where-Object { $_.Address -eq $ServerIp }).Count -eq 0) {
        throw "$ServerIp is not an active IPv4 address of this PC. Run .\Configure-GCMS.ps1 -ListAdapters."
    }
    # Prefer the stable hostname: when the approved certificate names it and it resolves to the selected address, clients
    # that use the hostname keep working after an IP change and no certificate is regenerated.
    $hostnameOnly = $false
    if (-not $UseIpAddress -and $binding -and [string]$binding.Host -ieq $ServerHost) {
        $resolved = @(try { [Net.Dns]::GetHostAddresses($ServerHost) | ForEach-Object { $_.ToString() } } catch { @() })
        $hostnameOnly = $resolved -contains $ServerIp
    }
    # Public PEM for Node/Vite (NODE_EXTRA_CA_CERTS): exported from the approved certificate, public part only.
    if ($binding) {
        $cert = Get-Item -LiteralPath ('Cert:\LocalMachine\My\' + [string]$binding.Thumbprint) -ErrorAction SilentlyContinue
        if ($cert) {
            $tlsDir = Join-Path $root '.local\tls'
            New-Item -ItemType Directory -Path $tlsDir -Force | Out-Null
            $trustPem = Join-Path $tlsDir 'gcms-server-trust.pem'
            $base64 = [Convert]::ToBase64String($cert.Export('Cert'))
            $body = for ($i = 0; $i -lt $base64.Length; $i += 64) { $base64.Substring($i, [Math]::Min(64, $base64.Length - $i)) }
            [IO.File]::WriteAllText($trustPem, "-----BEGIN CERTIFICATE-----`n" + ($body -join "`n") + "`n-----END CERTIFICATE-----`n", [Text.Encoding]::ASCII)
        }
    }
}

$selection = New-GcmsEnvironmentProfile -Mode $Mode -ServerHost $ServerHost -ServerIp $(if ($Mode -eq 'Lan' -and $hostnameOnly) { $null } else { $ServerIp }) -HttpsPort $HttpsPort -HttpPort $HttpPort `
    -FrontendPort $FrontendPort -RepositoryRoot $root -TrustPem $trustPem
$stamp = Get-Date -Format 'yyyyMMdd-HHmmss'
$backup = Join-Path $root ".local\config-backups\$stamp"
New-Item -ItemType Directory -Path $backup -Force | Out-Null
foreach ($file in $backendEnv, $frontendEnv) { if (Test-Path -LiteralPath $file) { Copy-Item -LiteralPath $file -Destination (Join-Path $backup ((Split-Path (Split-Path $file -Parent) -Leaf) + '.env')) } }
$header = @("GCMS configuration - mode $Mode - written by Configure-GCMS.ps1 on $(Get-Date -Format 'yyyy-MM-dd HH:mm').",
            'Change the endpoint with .\Configure-GCMS.ps1 (not by hand) so Backend and Frontend stay consistent.',
            'Secrets (database password, JWT key, private keys) do not belong here: dotnet user-secrets in Development, protected server configuration in Production.')
$utf8 = New-Object Text.UTF8Encoding($false)
[IO.File]::WriteAllText($backendEnv, (Format-GcmsEnvFile -Settings $selection.Backend -Header ($header + 'Backend settings: Documentation\Production\EnvironmentConfiguration.md') -ExistingText $(if (Test-Path $backendEnv) { [IO.File]::ReadAllText($backendEnv) })), $utf8)
[IO.File]::WriteAllText($frontendEnv, (Format-GcmsEnvFile -Settings $selection.Frontend -Header ($header + 'Only VITE_ settings reach the browser; GCMS_NODE_EXTRA_CA_CERTS is read by the start scripts.') -ExistingText $(if (Test-Path $frontendEnv) { [IO.File]::ReadAllText($frontendEnv) })), $utf8)
$profileDir = Join-Path $root ".local\config-profiles\$Mode"
New-Item -ItemType Directory -Path $profileDir -Force | Out-Null
Copy-Item -LiteralPath $backendEnv -Destination (Join-Path $profileDir 'Backend.env') -Force
Copy-Item -LiteralPath $frontendEnv -Destination (Join-Path $profileDir 'Frontend.env') -Force
"[OK] Wrote Backend\.env and Frontend\.env for $Mode mode (previous files: $backup)."

$localOverride = Join-Path $root 'Frontend\.env.local'
if (Test-Path -LiteralPath $localOverride) {
    $overrides = @(Get-Content -LiteralPath $localOverride | Where-Object { $_ -match '^\s*(VITE_DEV_PROXY_TARGET|VITE_DEV_PORT|VITE_API_BASE_URL)\s*=' })
    if ($overrides.Count -gt 0) { Write-Warning "Frontend\.env.local still sets $(($overrides | ForEach-Object { ($_ -split '=')[0].Trim() }) -join ', '); Vite stops until you remove those lines." }
}

if ($Mode -eq 'Lan') {
    "Endpoint: https://${ServerHost}:$($selection.HttpsPort) (IP $ServerIp). Gaming PCs: enter '$ServerHost' and port $($selection.HttpsPort) in GamingCafe.ClientSetup.exe."
    $selectedAdapter = @(Get-GcmsLocalAdapters | Where-Object Address -eq $ServerIp) | Select-Object -First 1
    if ($selectedAdapter -and $selectedAdapter.Kind -eq 'Virtual') {
        Write-Warning "$ServerIp belongs to the virtual adapter '$($selectedAdapter.Name)'; gaming PCs normally cannot reach it. Choose the Wi-Fi or Ethernet address."
    }
    if (-not $UseIpAddress) {
        $resolution = Get-GcmsHostResolution -HostName $ServerHost -PreferredIp $ServerIp
        "Name resolution on this PC: $ServerHost -> $(if ($resolution.Text) { $resolution.Text } else { 'nothing' }) [$($resolution.Status)]"
        if ($resolution.Status -ne 'Clear') {
            Write-Warning "'$ServerHost' is not an unambiguous name for $ServerIp. Gaming PCs could be given an address they cannot reach. Supported options:"
            foreach ($line in $resolution.Advice) { "  - $line" }
            '  Check from a gaming PC: Resolve-DnsName ' + $ServerHost + ' ; Test-NetConnection ' + $ServerHost + ' -Port ' + $($selection.HttpsPort)
        }
    }
    if (-not $binding) {
        Write-Warning 'No approved server certificate yet. Open the GCMS Server Certificate Manager as administrator and use Generate and Configure.'
    } else {
        # Evaluated in a child scope: dot-sourcing the lifecycle script declares its parameters, which would otherwise
        # overwrite this script's $ServerIp / $BackendAccount with empty values.
        $plan = & {
            param($LifecycleScript, $Binding, $HostName, $Ip, $HttpsPort)
            $env:GCMS_CERT_LIFECYCLE_FUNCTIONS_ONLY = '1'
            try { . $LifecycleScript } finally { Remove-Item Env:GCMS_CERT_LIFECYCLE_FUNCTIONS_ONLY }
            $certificate = Get-Item -LiteralPath ('Cert:\LocalMachine\My\' + [string]$Binding.Thumbprint) -ErrorAction SilentlyContinue
            $sanEntries = if ($certificate) { Get-GcmsSanEntries -Certificate $certificate } else { [pscustomobject]@{ Dns = @(); Ip = @() } }
            Get-GcmsEndpointPlan -Binding $Binding -SanDns $sanEntries.Dns -SanIp $sanEntries.Ip -Hostname $HostName -IpAddress $Ip -Port $HttpsPort -Renew $false
        } (Join-Path $root 'Scripts\Deployment\Scripts\Invoke-GcmsCertificateLifecycle.ps1') $binding $ServerHost $ServerIp $selection.HttpsPort
        $lanTlsFile = Join-Path $root 'Backend\appsettings.LanTls.json'
        $needsSync = -not (Test-Path -LiteralPath $lanTlsFile)
        if ($hostnameOnly -and [int]$binding.Port -eq $selection.HttpsPort) {
            "Hostname endpoint: the approved certificate names '$ServerHost', which resolves to $ServerIp. No certificate change is needed."
            if ($needsSync) { & (Join-Path $root 'Scripts\Deployment\Scripts\Invoke-GcmsCertificateLifecycle.ps1') -Action Sync -BackendDirectory (Join-Path $root 'Backend') -AdministratorAuthorized }
            $plan = 'Unchanged'; $needsSync = $false
        }
        "Certificate check: $(switch ($plan) { 'Unchanged' { 'the approved certificate matches this endpoint.' } 'Rebind' { 'the approved certificate already covers this name and address; only the approval must be updated (no new certificate).' } default { 'a new certificate is required for this name/address (authorized endpoint change).' } })"
        if ($plan -ne 'Unchanged' -or $needsSync) {
            $command = "& '$root\Scripts\Deployment\Scripts\Invoke-GcmsCertificateLifecycle.ps1' -Action ChangeEndpoint -BackendDirectory '$root\Backend' -ServerHostname $ServerHost -ServerIp $ServerIp -Port $($selection.HttpsPort) -BackendAccount '$(if ($BackendAccount) { $BackendAccount } else { [Security.Principal.WindowsIdentity]::GetCurrent().Name })' -AdministratorAuthorized"
            $elevated = ([Security.Principal.WindowsPrincipal][Security.Principal.WindowsIdentity]::GetCurrent()).IsInRole([Security.Principal.WindowsBuiltInRole]::Administrator)
            if ($ApplyCertificateChange -and $elevated) { Invoke-Expression $command }
            else {
                Write-Warning 'The Backend will refuse to start in LAN mode until the approval matches. Authorize the change in an elevated PowerShell:'
                "  $command"
                '  (or: GCMS Server Certificate Manager > Change endpoint)'
            }
        }
        if ($trustPem) { "Frontend trust: $trustPem (public certificate; Start-LanGCMS.ps1 passes it to Node as NODE_EXTRA_CA_CERTS)." }
        if ($binding.Sha256) { "PAIRING CODE for gaming PCs: $(Get-GcmsPairingCode -Sha256 ([string]$binding.Sha256))  (Client Setup: Get certificate from server > type this code > Trust server)" }
    }
    $fwAdapter = @(Get-GcmsLocalAdapters | Where-Object Address -eq $ServerIp) | Select-Object -First 1
    $backendExe = Join-Path $root 'Backend\bin\Debug\net10.0\GamingCafe.Api.exe'
    $fwScript = Join-Path $root 'Scripts\Deployment\Firewall\Configure-Firewall.ps1'
    $cidr = if ($fwAdapter) { Get-GcmsNetworkCidr -Address $fwAdapter.Address -Prefix $fwAdapter.Prefix } else { '<LAN-network>/<prefix>' }
    $alias = if ($fwAdapter) { $fwAdapter.Name } else { '<adapter>' }
    $coverage = Get-GcmsFirewallCoverage -Port $selection.HttpsPort -InterfaceAlias $alias -Program $backendExe
    "Firewall: TCP $($selection.HttpsPort) is $($coverage.Status) for the Backend on '$alias' (network $(if ($coverage.Category) { $coverage.Category } else { 'unknown' }))$(if ($coverage.Applicable.Count) { ' via ' + ($coverage.Applicable -join ', ') })."
    if ($coverage.Broad.Count -gt 0) { Write-Warning "Reachable through $($coverage.Broad -join ', '), which admits ANY remote address. Prefer the LAN-scoped rule (-ConfigureFirewall) and then disable the broad rule." }
    if ($coverage.Category -eq 'Public') { Write-Warning "The network on '$alias' is Public: the GCMS rule (Private/Domain) does not apply there. If this is the cafe LAN, an administrator runs: Set-NetConnectionProfile -InterfaceAlias '$alias' -NetworkCategory Private" }
    $fwCommand = "& '$fwScript' -Port $($selection.HttpsPort) -ServerBinaryPath '$backendExe' -InterfaceAlias '$alias' -RemoteAddress $cidr -ApproveFirewallChange"
    if ($ConfigureFirewall) {
        $elevated = ([Security.Principal.WindowsPrincipal][Security.Principal.WindowsIdentity]::GetCurrent()).IsInRole([Security.Principal.WindowsBuiltInRole]::Administrator)
        if (-not $fwAdapter) { throw "Cannot configure the firewall: $ServerIp is not on an active adapter." }
        if (-not (Test-Path -LiteralPath $backendExe -PathType Leaf)) { throw "Build the Backend first ($backendExe is missing): the rule admits only that program." }
        if (-not $elevated) { throw "Configuring the firewall needs an elevated PowerShell. Run there:`n  $fwCommand" }
        "Planned firewall change: allow inbound TCP $($selection.HttpsPort) to $backendExe on '$alias' from $cidr only (profiles Private, Domain). PostgreSQL stays closed; Windows Firewall stays on."
        $approved = [bool]$ApproveFirewallChange
        if (-not $approved -and -not $NonInteractive) { $approved = (Read-Host 'Type YES to apply this firewall change') -ceq 'YES' }
        if (-not $approved) { Write-Warning 'Firewall change not approved; nothing was changed.' }
        else { & $fwScript -Port $selection.HttpsPort -ServerBinaryPath $backendExe -InterfaceAlias $alias -RemoteAddress $cidr -ApproveFirewallChange }
    } elseif ($coverage.Status -ne 'Open' -or $coverage.Broad.Count -gt 0) {
        'To add the LAN-scoped rule (administrator; shows the plan and asks for confirmation; prints its own rollback command):'
        "  .\Configure-GCMS.ps1 -Mode Lan -ConfigureFirewall    (or directly: $fwCommand)"
    }
}
'Next: .\Test-GCMSConfiguration.ps1, then ' + $(if ($Mode -eq 'Local') { '.\Start-LocalGCMS.ps1' } elseif ($Mode -eq 'Lan') { '.\Start-LanGCMS.ps1' } else { 'install or update the Server package (elevated: Server\Scripts\Install-Server.ps1, then the Certificate Manager).' })
