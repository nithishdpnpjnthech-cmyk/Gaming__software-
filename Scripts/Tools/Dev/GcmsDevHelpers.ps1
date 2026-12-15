# Shared helpers for Start-/Stop-LocalGCMS.ps1, Start-/Stop-LanGCMS.ps1 and Test-GCMSConfiguration.ps1 (Windows PowerShell 5.1+).
# HTTPS checks use Windows' curl.exe: Schannel and the Windows certificate store, no proxy, certificate validation always on.

function Read-GcmsEnvFile {
    param([Parameter(Mandatory = $true)][string]$Path)
    $values = @{}
    if (-not (Test-Path -LiteralPath $Path -PathType Leaf)) { return $values }
    foreach ($raw in Get-Content -LiteralPath $Path) {
        $line = $raw.Trim()
        if (-not $line -or $line.StartsWith('#')) { continue }
        $split = $line.IndexOf('=')
        if ($split -lt 1) { continue }
        $value = $line.Substring($split + 1).Trim()
        if ($value.Length -ge 2 -and ($value[0] -eq '"' -or $value[0] -eq "'") -and $value[-1] -eq $value[0]) { $value = $value.Substring(1, $value.Length - 2) }
        $values[$line.Substring(0, $split).Trim()] = $value
    }
    $values
}

function Invoke-GcmsHttp {
    # Returns @{ Code = <int, 0 when unreachable>; Body = <string>; Error = <string> }.
    # -ResolveAddress pins the host name of $Url to one IPv4 address (curl --resolve): the certificate is still checked
    # against the host name, so this tests one address of an ambiguous name without weakening hostname verification.
    param([Parameter(Mandatory = $true)][string]$Url, [string]$Method = 'GET', [string]$JsonBody, [string]$BearerToken, [int]$TimeoutSec = 8, [string[]]$Headers = @(),
          [string]$ResolveAddress)
    $curl = Join-Path $env:SystemRoot 'System32\curl.exe'
    $bodyFile = [IO.Path]::GetTempFileName()
    $arguments = @('-sS', '--noproxy', '*', '--max-time', "$TimeoutSec", '-o', $bodyFile, '-w', '%{http_code}', '-X', $Method)
    if ($BearerToken) { $arguments += @('-H', "Authorization: Bearer $BearerToken") }
    if ($ResolveAddress) { $u = [Uri]$Url; $arguments += @('--resolve', "$($u.Host):$($u.Port):$ResolveAddress") }
    foreach ($header in $Headers) { $arguments += @('-H', $header) }
    $requestFile = $null
    if ($JsonBody) {
        $requestFile = [IO.Path]::GetTempFileName()
        [IO.File]::WriteAllText($requestFile, $JsonBody, (New-Object Text.UTF8Encoding($false)))
        $arguments += @('-H', 'Content-Type: application/json', '--data-binary', "@$requestFile")
    }
    try {
        $written = & { $ErrorActionPreference = 'Continue'; & $curl @arguments $Url 2>$null }
        $exit = $LASTEXITCODE
        $code = 0
        [void][int]::TryParse((($written | Select-Object -Last 1) -as [string]), [ref]$code)
        $reason = switch ($exit) { 0 { '' } 6 { 'name not resolved' } 7 { 'connection refused' } 28 { 'timed out' } 35 { 'TLS handshake failed' } 60 { 'certificate not trusted or name mismatch' } default { "curl exit $exit" } }
        @{ Code = $code; Body = [IO.File]::ReadAllText($bodyFile); Error = $reason; ExitCode = $exit }
    } finally {
        foreach ($f in @($bodyFile, $requestFile)) { if ($f -and (Test-Path -LiteralPath $f)) { Remove-Item -LiteralPath $f -Force } }
    }
}

function Wait-GcmsUrl {
    param([Parameter(Mandatory = $true)][string]$Url, $Process, [int]$TimeoutSec = 60, [string]$LogDirectory)
    $deadline = (Get-Date).AddSeconds($TimeoutSec)
    $last = $null
    while ((Get-Date) -lt $deadline) {
        if ($Process) { $Process.Refresh(); if ($Process.HasExited) { throw "The process exited before $Url answered. Logs: $LogDirectory" } }
        $last = Invoke-GcmsHttp -Url $Url -TimeoutSec 3
        if ($last.Code -ge 200 -and $last.Code -lt 300) { return $last }
        Start-Sleep -Seconds 1
    }
    throw "Timed out waiting for $Url (last: HTTP $($last.Code) $($last.Error)). Logs: $LogDirectory"
}

function Start-GcmsRecordedProcess {
    # Starts a process with temporary environment variables and records PID + start time for a safe stop later.
    param([Parameter(Mandatory = $true)][string]$FilePath, [string[]]$Arguments = @(), [Parameter(Mandatory = $true)][string]$WorkingDirectory,
          [Parameter(Mandatory = $true)][string]$LogDirectory, [Parameter(Mandatory = $true)][string]$Kind, [Parameter(Mandatory = $true)][string]$StateFile,
          [hashtable]$Environment = @{})
    $previous = @{}
    foreach ($key in $Environment.Keys) { $previous[$key] = [Environment]::GetEnvironmentVariable($key, 'Process'); [Environment]::SetEnvironmentVariable($key, $Environment[$key], 'Process') }
    try {
        $start = @{ FilePath = $FilePath; WorkingDirectory = $WorkingDirectory; WindowStyle = 'Hidden'; PassThru = $true
                    RedirectStandardOutput = (Join-Path $LogDirectory "$Kind.out.log"); RedirectStandardError = (Join-Path $LogDirectory "$Kind.err.log") }
        if ($Arguments.Count -gt 0) { $start.ArgumentList = $Arguments }
        $process = Start-Process @start
    } finally {
        foreach ($key in $Environment.Keys) { [Environment]::SetEnvironmentVariable($key, $previous[$key], 'Process') }
    }
    $process.Refresh()
    $entries = @(Read-GcmsProcessRecords -StateFile $StateFile)
    $entries += [pscustomobject]@{ Id = $process.Id; StartTimeUtcTicks = $process.StartTime.ToUniversalTime().Ticks; Path = $process.Path; Kind = $Kind }
    ConvertTo-Json -InputObject @($entries) | Set-Content -LiteralPath $StateFile -Encoding UTF8
    $process
}

function Read-GcmsProcessRecords {
    # Windows PowerShell 5.1 returns a JSON array from ConvertFrom-Json as one object; enumerate it explicitly.
    param([Parameter(Mandatory = $true)][string]$StateFile)
    if (-not (Test-Path -LiteralPath $StateFile -PathType Leaf)) { return }
    (Get-Content -LiteralPath $StateFile -Raw | ConvertFrom-Json) | ForEach-Object { $_ }
}

function Stop-GcmsRecordedProcesses {
    # Stops only the processes this workflow recorded; a reused PID (different start time or path) is never stopped.
    param([Parameter(Mandatory = $true)][string]$StateFile)
    if (-not (Test-Path -LiteralPath $StateFile -PathType Leaf)) { return 'No recorded GCMS processes.' }
    foreach ($entry in @(Read-GcmsProcessRecords -StateFile $StateFile)) {
        $process = Get-Process -Id ([int]$entry.Id) -ErrorAction SilentlyContinue
        if (-not $process) { continue }
        if ($process.StartTime.ToUniversalTime().Ticks -ne [long]$entry.StartTimeUtcTicks -or $process.Path -ne $entry.Path) {
            Write-Warning "PID $($entry.Id) no longer identifies the recorded $($entry.Kind) process; it was not stopped."
            continue
        }
        Stop-Process -Id $process.Id -Force
        "Stopped $($entry.Kind) (PID $($process.Id))."
    }
    Remove-Item -LiteralPath $StateFile -Force
}

function Get-GcmsLatestClientSetup {
    param([Parameter(Mandatory = $true)][string]$RepositoryRoot)
    Get-ChildItem -LiteralPath (Join-Path $RepositoryRoot 'Release') -Directory -ErrorAction SilentlyContinue |
        ForEach-Object { Join-Path $_.FullName 'Client\GamingCafe.ClientSetup.exe' } | Where-Object { Test-Path -LiteralPath $_ } |
        Sort-Object { (Get-Item -LiteralPath $_).LastWriteTimeUtc } -Descending | Select-Object -First 1
}

function Get-GcmsLocalAdapters {
    # Every active IPv4 address of this PC with its adapter, kind (Wi-Fi, Ethernet or Virtual) and default-gateway flag.
    # Virtual switches (Hyper-V/WSL vEthernet, VMware, VirtualBox, VPN TAP) are addresses gaming PCs normally cannot reach.
    $virtual = 'Hyper-V|vEthernet|VMware|VirtualBox|WSL|TAP-|Npcap|Bluetooth|Virtual|Wintun|Tailscale|ZeroTier'
    foreach ($nic in [Net.NetworkInformation.NetworkInterface]::GetAllNetworkInterfaces()) {
        if ($nic.OperationalStatus -ne 'Up' -or $nic.NetworkInterfaceType -in @('Loopback', 'Tunnel')) { continue }
        $isVirtual = ($nic.Description -match $virtual) -or ($nic.Name -match $virtual)
        $properties = $nic.GetIPProperties()
        foreach ($unicast in $properties.UnicastAddresses) {
            $address = $unicast.Address
            if ($address.AddressFamily -ne 'InterNetwork' -or [Net.IPAddress]::IsLoopback($address) -or $address.ToString().StartsWith('169.254.')) { continue }
            [pscustomobject]@{
                Kind = if ($isVirtual) { 'Virtual' } elseif ($nic.NetworkInterfaceType -eq 'Wireless80211') { 'Wi-Fi' } else { 'Ethernet' }
                Name = $nic.Name; Address = $address.ToString(); Prefix = $unicast.PrefixLength
                HasGateway = @($properties.GatewayAddresses | Where-Object { $_.Address.AddressFamily -eq 'InterNetwork' }).Count -gt 0
            }
        }
    }
}

function Get-GcmsHostResolutionReport {
    # Pure: how a server name resolves on this PC, classified against its adapters. Status:
    #   Clear      every IPv4 answer is one physical (Wi-Fi/Ethernet) address of this PC
    #   Ambiguous  the name also resolves to virtual-adapter or several addresses; gaming PCs may be given an unreachable one
    #   NotLocal   no answer is an address of this PC
    #   Unresolved no IPv4 answer at all
    param([Parameter(Mandatory = $true)][string]$HostName, [string[]]$ResolvedAddresses = @(), [object[]]$Adapters = @(), [string]$PreferredIp)
    $entries = @(foreach ($a in @($ResolvedAddresses | Where-Object { $_ -match '^\d{1,3}(\.\d{1,3}){3}$' } | Select-Object -Unique)) {
        $adapter = @($Adapters | Where-Object Address -eq $a) | Select-Object -First 1
        [pscustomobject]@{ Address = $a; Local = [bool]$adapter; Kind = $(if ($adapter) { $adapter.Kind } else { 'Remote' }); Adapter = $(if ($adapter) { $adapter.Name } else { '' })
            Prefix = $(if ($adapter) { $adapter.Prefix } else { 0 }) }
    })
    $physical = @($entries | Where-Object { $_.Local -and $_.Kind -ne 'Virtual' })
    $virtual = @($entries | Where-Object { $_.Kind -eq 'Virtual' })
    $selected = @($physical | Where-Object { $PreferredIp -and $_.Address -eq $PreferredIp }) + @($physical) | Select-Object -First 1
    $status = if ($entries.Count -eq 0) { 'Unresolved' } elseif ($physical.Count -eq 0) { 'NotLocal' }
        elseif ($virtual.Count -gt 0 -or $physical.Count -gt 1 -or @($entries | Where-Object { -not $_.Local }).Count -gt 0) { 'Ambiguous' } else { 'Clear' }
    $advice = @()
    if ($status -ne 'Clear') {
        $ip = if ($selected) { $selected.Address } elseif ($PreferredIp) { $PreferredIp } else { '<server LAN IP>' }
        $advice = @(
            "Best: give this PC a fixed address (DHCP reservation in the router) and a DNS entry '$HostName -> $ip' in the router; gaming PCs then always get the right address.",
            "Per gaming PC (administrator): add '$ip $HostName' to C:\Windows\System32\drivers\etc\hosts. The certificate stays valid because the name is unchanged; update the entry if the server address changes.",
            "IP endpoint instead of the name: an administrator moves the approved certificate to the IP (Certificate Manager > Change endpoint, or Invoke-GcmsCertificateLifecycle.ps1 -Action ChangeEndpoint -ServerIp $ip -AdministratorAuthorized), then .\Configure-GCMS.ps1 -Mode Lan -UseIpAddress, then each gaming PC runs Set-AgentEndpoint.ps1 with the new values.")
    }
    [pscustomobject]@{ HostName = $HostName; Status = $status; Entries = $entries; Physical = $physical; Virtual = $virtual; Selected = $selected; Advice = $advice
        Text = ($entries | ForEach-Object { if ($_.Local) { "$($_.Address) ($($_.Kind): $($_.Adapter))" } else { "$($_.Address) (not this PC)" } }) -join ', ' }
}

function Get-GcmsHostResolution {
    # Live wrapper: resolves the name now and classifies it against this PC's adapters.
    param([Parameter(Mandatory = $true)][string]$HostName, [string]$PreferredIp)
    $resolved = @(try { [Net.Dns]::GetHostAddresses($HostName) | Where-Object { $_.AddressFamily -eq 'InterNetwork' } | ForEach-Object { $_.ToString() } } catch { })
    Get-GcmsHostResolutionReport -HostName $HostName -ResolvedAddresses $resolved -Adapters @(Get-GcmsLocalAdapters) -PreferredIp $PreferredIp
}

function Test-GcmsPortInList {
    # Pure: does a firewall LocalPorts value ("5022", "5000-5100,5022", "*", "Any") include the port?
    param([string]$Ports, [Parameter(Mandatory = $true)][int]$Port)
    foreach ($part in @(([string]$Ports).Split(',') | ForEach-Object { $_.Trim() } | Where-Object { $_ })) {
        if ($part -eq '*' -or $part -eq 'Any') { return $true }
        if ($part -match '^(\d+)-(\d+)$') { if ($Port -ge [int]$Matches[1] -and $Port -le [int]$Matches[2]) { return $true }; continue }
        if ($part -match '^\d+$' -and [int]$part -eq $Port) { return $true }
    }
    $false
}

function ConvertTo-GcmsFirewallProfile {
    # Pure: NET_FW_PROFILE2 bitmask (1 Domain, 2 Private, 4 Public) -> "Domain, Private" / "Any".
    param([int]$Mask)
    if (($Mask -band 7) -eq 7) { return 'Any' }
    (@(if ($Mask -band 1) { 'Domain' }; if ($Mask -band 2) { 'Private' }; if ($Mask -band 4) { 'Public' }) -join ', ')
}

function Test-GcmsFirewallRuleAdmits {
    # Pure: does an inbound allow rule admit TCP <Port> to <Program>? A program-bound rule admits only that program (an
    # "any port" rule for AnyDesk does not open the Backend); a rule without a program must list the port itself.
    param([Parameter(Mandatory = $true)]$Rule, [Parameter(Mandatory = $true)][int]$Port, [string]$Program)
    if (-not (Test-GcmsPortInList -Ports $Rule.LocalPorts -Port $Port)) { return $false }
    $ruleProgram = [string]$Rule.Program
    if ($ruleProgram) { return [bool]($Program -and [Environment]::ExpandEnvironmentVariables($ruleProgram) -ieq $Program) }
    return ([string]$Rule.LocalPorts -notin @('*', 'Any', ''))
}

function Resolve-GcmsFirewallCoverage {
    # Pure: given the enabled inbound TCP allow rules for the port (DisplayName, Profile, Description) and the adapter's
    # network category, says whether gaming PCs can reach the port now. A rule limited to Private/Domain does not apply on
    # a Public network: a rule is never counted by its name alone.
    param([object[]]$Rules = @(), [string]$Category, [int]$Port)
    $profileName = switch ($Category) { 'DomainAuthenticated' { 'Domain' } 'Private' { 'Private' } 'Public' { 'Public' } default { '' } }
    $applicable = @($Rules | Where-Object { $p = [string]$_.Profile; $p -eq 'Any' -or -not $profileName -or ($p -split ',\s*') -contains $profileName })
    $managed = @($Rules | Where-Object { $_.Description -eq 'GamingCafe managed local LAN HTTPS rule' })
    $status = if ($applicable.Count -gt 0) { 'Open' } elseif ($Rules.Count -gt 0) { 'NotForThisNetwork' } else { 'Closed' }
    # Rules that admit the port from any address (not LocalSubnet or a LAN CIDR): reachable, but wider than GCMS needs.
    $broad = @($applicable | Where-Object { [string]$_.RemoteAddresses -in @('*', 'Any', '') })
    [pscustomobject]@{
        Status = $status; Category = $Category; Managed = ($managed.Count -gt 0); Broad = @($broad | ForEach-Object { "$($_.DisplayName) [$($_.Profile)]" })
        Rules = @($Rules | ForEach-Object { "$($_.DisplayName) [$($_.Profile)]" }); Applicable = @($applicable | ForEach-Object { $_.DisplayName })
    }
}

function Get-GcmsInboundTcpAllowRules {
    # Live, read-only, works without elevation: enabled inbound TCP allow rules that admit the port for the program
    # (Windows Firewall COM API; the NetSecurity cmdlets need elevation to enumerate every filter and silently miss rules).
    param([Parameter(Mandatory = $true)][int]$Port, [string]$Program)
    $policy = New-Object -ComObject HNetCfg.FwPolicy2
    foreach ($rule in $policy.Rules) {
        if (-not $rule.Enabled -or $rule.Direction -ne 1 -or $rule.Action -ne 1 -or $rule.Protocol -ne 6) { continue }
        $candidate = [pscustomobject]@{ DisplayName = $rule.Name; Profile = (ConvertTo-GcmsFirewallProfile -Mask $rule.Profiles); Description = $rule.Description
            Program = $rule.ApplicationName; LocalPorts = $rule.LocalPorts; RemoteAddresses = $rule.RemoteAddresses }
        if (Test-GcmsFirewallRuleAdmits -Rule $candidate -Port $Port -Program $Program) { $candidate }
    }
}

function Get-GcmsFirewallCoverage {
    # Live: the rules for TCP <Port> and the network category of the server adapter.
    param([Parameter(Mandatory = $true)][int]$Port, [string]$InterfaceAlias, [string]$Program)
    $category = ''
    if ($InterfaceAlias) { $category = [string](Get-NetConnectionProfile -InterfaceAlias $InterfaceAlias -ErrorAction SilentlyContinue).NetworkCategory }
    Resolve-GcmsFirewallCoverage -Rules @(Get-GcmsInboundTcpAllowRules -Port $Port -Program $Program) -Category $category -Port $Port
}

function Test-GcmsFirewallRule {
    # True when an enabled inbound allow rule for the port applies to the adapter's current network.
    param([Parameter(Mandatory = $true)][int]$Port, [string]$InterfaceAlias, [string]$Program)
    (Get-GcmsFirewallCoverage -Port $Port -InterfaceAlias $InterfaceAlias -Program $Program).Status -eq 'Open'
}

function Get-GcmsCertificateFileSha256 {
    # SHA-256 of the DER certificate in a .cer or .pem file (the value gaming PCs compare before trusting it).
    param([Parameter(Mandatory = $true)][string]$Path)
    $certificate = New-Object Security.Cryptography.X509Certificates.X509Certificate2 -ArgumentList $Path
    try {
        if ($certificate.HasPrivateKey) { throw "$Path contains a private key; only the public certificate may be shared." }
        $sha = [Security.Cryptography.SHA256]::Create()
        try { -join ($sha.ComputeHash($certificate.RawData) | ForEach-Object { $_.ToString('X2') }) } finally { $sha.Dispose() }
    } finally { $certificate.Reset() }
}

function Get-GcmsPairingCode {
    # First 20 hex digits (80 bits) of a SHA-256 fingerprint in groups of four, as Client Setup and Set-AgentEndpoint accept it.
    param([Parameter(Mandatory = $true)][string]$Sha256)
    $hex = ($Sha256 -replace '[^0-9A-Fa-f]', '').ToUpperInvariant().Substring(0, 20)
    ($hex -split '(.{4})' | Where-Object { $_ }) -join '-'
}

function Test-GcmsBackendLogin {
    # Signs in through the given origin (the Vite proxy or the API) and checks the authenticated SignalR negotiate route.
    param([Parameter(Mandatory = $true)][string]$Origin, [Parameter(Mandatory = $true)][string]$Username, [Parameter(Mandatory = $true)][string]$Password)
    $login = Invoke-GcmsHttp -Url "$Origin/api/auth/login" -Method POST -JsonBody (@{ username = $Username; password = $Password } | ConvertTo-Json -Compress)
    if ($login.Code -ne 200) { return [pscustomobject]@{ Login = $login.Code; SignalR = 0 } }
    $token = ($login.Body | ConvertFrom-Json).token
    $negotiate = Invoke-GcmsHttp -Url "$Origin/hubs/agent/negotiate?negotiateVersion=1" -Method POST -BearerToken $token
    [pscustomobject]@{ Login = $login.Code; SignalR = $negotiate.Code }
}
