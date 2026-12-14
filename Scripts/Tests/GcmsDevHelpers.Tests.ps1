# Process records of the start/stop scripts survive several entries on Windows PowerShell 5.1; .env reading.
Set-StrictMode -Version Latest
$ErrorActionPreference = 'Stop'
$checks = 0
function Assert-True([bool]$Condition, [string]$Message) { $script:checks++; if (-not $Condition) { throw "FAILED: $Message" } }
. (Join-Path $PSScriptRoot '..\Tools\Dev\GcmsDevHelpers.ps1')
$dir = Join-Path ([IO.Path]::GetTempPath()) ('gcms-helpers-' + [Guid]::NewGuid().ToString('N'))
New-Item -ItemType Directory -Path $dir | Out-Null
try {
    $state = Join-Path $dir 'state.json'
    foreach ($kind in 'first', 'second', 'third') {
        $null = Start-GcmsRecordedProcess -FilePath (Join-Path $env:SystemRoot 'System32\cmd.exe') -Arguments @('/c', 'ping -n 30 127.0.0.1 >nul') -WorkingDirectory $dir -LogDirectory $dir -Kind $kind -StateFile $state
    }
    $records = @(Read-GcmsProcessRecords -StateFile $state)
    Assert-True ($records.Count -eq 3 -and (($records | ForEach-Object { $_.Kind }) -join ',') -eq 'first,second,third') 'every recorded process keeps its own entry'
    Assert-True (@($records | Where-Object { $_.Id -gt 0 -and $_.StartTimeUtcTicks -gt 0 }).Count -eq 3) 'each record has the PID and start time used for PID-reuse protection'
    $stopped = @(Stop-GcmsRecordedProcesses -StateFile $state)
    Assert-True ($stopped.Count -eq 3 -and -not (Test-Path -LiteralPath $state)) 'stop stops exactly the recorded processes and clears the record'
    [IO.File]::WriteAllText((Join-Path $dir '.env'), "# c`r`nA=1`r`nB='x # y'`r`nC=`"q`"`r`n")
    $values = Read-GcmsEnvFile (Join-Path $dir '.env')
    Assert-True ($values['A'] -eq '1' -and $values['B'] -eq 'x # y' -and $values['C'] -eq 'q') '.env values are read with quotes removed'
} finally { Remove-Item -LiteralPath $dir -Recurse -Force -ErrorAction SilentlyContinue }
# ---------------------------------------------------------------- firewall coverage (pure)
Assert-True ((Test-GcmsPortInList -Ports '5022' -Port 5022) -and (Test-GcmsPortInList -Ports '5000-5100,443' -Port 5022) -and (Test-GcmsPortInList -Ports '*' -Port 5022)) 'port lists: single, range, wildcard'
Assert-True (-not (Test-GcmsPortInList -Ports '5023,443' -Port 5022)) 'port lists: other ports do not match'
Assert-True ((ConvertTo-GcmsFirewallProfile -Mask 2) -eq 'Private' -and (ConvertTo-GcmsFirewallProfile -Mask 3) -eq 'Domain, Private' -and (ConvertTo-GcmsFirewallProfile -Mask 2147483647) -eq 'Any') 'profile bitmask names'
$exe = 'C:\GCMS\Backend\GamingCafe.Api.exe'
Assert-True (Test-GcmsFirewallRuleAdmits -Rule ([pscustomobject]@{ LocalPorts = '*'; Program = $exe }) -Port 5022 -Program $exe) 'an all-ports rule for the Backend program admits the Backend'
Assert-True (-not (Test-GcmsFirewallRuleAdmits -Rule ([pscustomobject]@{ LocalPorts = '*'; Program = 'C:\AnyDesk\AnyDesk.exe' }) -Port 5022 -Program $exe)) 'an all-ports rule for another program does not open the Backend'
Assert-True (Test-GcmsFirewallRuleAdmits -Rule ([pscustomobject]@{ LocalPorts = '5022'; Program = '' }) -Port 5022 -Program $exe) 'a port rule without a program admits the Backend'
Assert-True (-not (Test-GcmsFirewallRuleAdmits -Rule ([pscustomobject]@{ LocalPorts = '*'; Program = '' }) -Port 5022 -Program $exe)) 'an any-program any-port rule is not treated as an intended GCMS rule'
$private = [pscustomobject]@{ DisplayName = 'GCMS HTTPS 5022'; Profile = 'Private'; Description = ''; RemoteAddresses = 'LocalSubnet' }
$managed = [pscustomobject]@{ DisplayName = 'Gaming Cafe LAN HTTPS (5022)'; Profile = 'Domain, Private'; Description = 'GamingCafe managed local LAN HTTPS rule'; RemoteAddresses = '192.168.1.0/255.255.255.0' }
$broad = [pscustomobject]@{ DisplayName = 'gamingcafe.api.exe'; Profile = 'Public'; Description = ''; RemoteAddresses = '*' }
$c = Resolve-GcmsFirewallCoverage -Rules @($private) -Category 'Public' -Port 5022
Assert-True ($c.Status -eq 'NotForThisNetwork') 'a Private-only rule does not open the port on a Public network (the name alone never counts)'
$c = Resolve-GcmsFirewallCoverage -Rules @($managed) -Category 'Private' -Port 5022
Assert-True ($c.Status -eq 'Open' -and $c.Managed -and $c.Broad.Count -eq 0) 'the managed LAN-scoped rule opens the port on a Private network'
$c = Resolve-GcmsFirewallCoverage -Rules @($broad, $private) -Category 'Public' -Port 5022
Assert-True ($c.Status -eq 'Open' -and $c.Broad.Count -eq 1) 'an any-address rule is reported as broad'
Assert-True ((Resolve-GcmsFirewallCoverage -Rules @() -Category 'Private' -Port 5022).Status -eq 'Closed') 'no rule: closed'

# ---------------------------------------------------------------- host name resolution (pure)
$adapters = @(
    [pscustomobject]@{ Kind = 'Wi-Fi'; Name = 'Wi-Fi'; Address = '172.20.10.3'; Prefix = 28; HasGateway = $true },
    [pscustomobject]@{ Kind = 'Virtual'; Name = 'vEthernet (WSL)'; Address = '172.25.48.1'; Prefix = 20; HasGateway = $false },
    [pscustomobject]@{ Kind = 'Ethernet'; Name = 'Ethernet'; Address = '192.168.1.20'; Prefix = 24; HasGateway = $true })
$r = Get-GcmsHostResolutionReport -HostName 'ROOPESH' -ResolvedAddresses @('172.20.10.3', '172.25.48.1') -Adapters $adapters
Assert-True ($r.Status -eq 'Ambiguous' -and $r.Virtual.Count -eq 1 -and $r.Selected.Address -eq '172.20.10.3' -and $r.Selected.Adapter -eq 'Wi-Fi') 'a name that also resolves to the WSL adapter is ambiguous; the Wi-Fi address is selected'
Assert-True ($r.Advice.Count -eq 3 -and ($r.Advice -join ' ') -match 'hosts' -and ($r.Advice -join ' ') -match 'ChangeEndpoint') 'ambiguity comes with the DNS, hosts-file and authorized IP-endpoint alternatives'
Assert-True ((Get-GcmsHostResolutionReport -HostName 'S' -ResolvedAddresses @('172.20.10.3') -Adapters $adapters).Status -eq 'Clear') 'one physical address: clear'
$two = Get-GcmsHostResolutionReport -HostName 'S' -ResolvedAddresses @('172.20.10.3', '192.168.1.20') -Adapters $adapters -PreferredIp '192.168.1.20'
Assert-True ($two.Status -eq 'Ambiguous' -and $two.Selected.Address -eq '192.168.1.20') 'two physical addresses: ambiguous; the configured IP is preferred'
Assert-True ((Get-GcmsHostResolutionReport -HostName 'S' -ResolvedAddresses @('10.9.9.9') -Adapters $adapters).Status -eq 'NotLocal') 'an address of another PC: not local'
Assert-True ((Get-GcmsHostResolutionReport -HostName 'S' -ResolvedAddresses @() -Adapters $adapters).Status -eq 'Unresolved') 'no answer: unresolved'
Assert-True ((Get-GcmsHostResolutionReport -HostName 'S' -ResolvedAddresses @('fe80::1', '172.20.10.3') -Adapters $adapters).Status -eq 'Clear') 'IPv6 answers are ignored (the Agent connects over IPv4 first)'

# ---------------------------------------------------------------- Configure-Firewall.ps1 (functions only, no firewall change)
$env:GCMS_FIREWALL_FUNCTIONS_ONLY = '1'
try { . (Join-Path $PSScriptRoot '..\Deployment\Firewall\Configure-Firewall.ps1') } finally { Remove-Item Env:GCMS_FIREWALL_FUNCTIONS_ONLY }
Assert-True ((Test-GcmsFirewallCidr -Network '192.168.1.0/24') -and (Test-GcmsFirewallCidr -Network '172.20.10.0/28')) 'LAN CIDRs are accepted'
Assert-True (-not (Test-GcmsFirewallCidr -Network '0.0.0.0/0') -and -not (Test-GcmsFirewallCidr -Network '10.0.0.0/7') -and -not (Test-GcmsFirewallCidr -Network 'Any') -and -not (Test-GcmsFirewallCidr -Network '192.168.1.0')) 'any-address, overly broad and malformed scopes are refused'
Assert-True ((Test-GcmsFirewallPortListed -Ports '5022' -Port 5022) -and -not (Test-GcmsFirewallPortListed -Ports '*' -Port 5022)) 'explicit port listing'
$fw = Get-Content -Raw -LiteralPath (Join-Path $PSScriptRoot '..\Deployment\Firewall\Configure-Firewall.ps1')
Assert-True ($fw -notmatch 'Set-NetFirewallProfile|-Enabled\s+False|netsh\s+advfirewall\s+set') 'the firewall script never disables Windows Firewall'
Assert-True ($fw -match 'backup-\{0\}-\{1\}\.json' -and $fw -match "Action -eq 'Rollback'" -and $fw -match 'Restore-GcmsManagedFirewallState -State \$before') 'the previous rule state is saved and restored on failure or on request'
Assert-True ($fw -notmatch "LocalPort\s*=\s*'?5432") 'the firewall script never opens PostgreSQL'

"PASS: $checks dev helper checks"
