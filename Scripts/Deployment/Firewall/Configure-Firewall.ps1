<#
.SYNOPSIS
    Opens (or rolls back) the one inbound Windows Firewall rule the GCMS Backend needs: TCP <Port> to the Backend
    executable, on one LAN adapter, from the LAN CIDR(s) only. Never disables Windows Firewall and never opens PostgreSQL.
.DESCRIPTION
    -Action Apply (default) creates or updates the managed rule "Gaming Cafe LAN HTTPS (<Port>)" (name
    GamingCafe-LanHttps-<Port>; one rule per port, so re-running never duplicates it). The previous state of that rule is
    saved first to %ProgramData%\GamingCafe\Firewall\backup-<time>.json; a failure while changing it restores that state.
    -Action Rollback -BackupFile <file> restores a saved state (removes the rule if it did not exist before).
    -Action Status reports the managed rule, other rules that already allow the port, PostgreSQL exposure and the network
    category of the adapter (rules for Private/Domain do not apply on a Public network).
    Apply and Rollback require an elevated console and -ApproveFirewallChange.
#>
[CmdletBinding(SupportsShouldProcess)]
param(
    [ValidateSet('Apply', 'Rollback', 'Status')][string]$Action = 'Apply',
    [ValidateRange(1,65535)][int]$Port = 5022,
    [string]$ServerBinaryPath,
    [string]$InterfaceAlias,
    [string[]]$RemoteAddress,
    [ValidateSet('Private','Domain')][string[]]$Profile = @('Private','Domain'),
    [string]$BackupFile,
    [switch]$ApproveFirewallChange
)
Set-StrictMode -Version Latest
$ErrorActionPreference = 'Stop'

function Test-GcmsFirewallCidr {
    # Explicit IPv4 CIDR, /8 or narrower (never 0.0.0.0/0 or "Any").
    param([Parameter(Mandatory)][string]$Network)
    if ($Network -notmatch '^\d{1,3}(\.\d{1,3}){3}/(\d|[12]\d|3[0-2])$') { return $false }
    $parts = $Network.Split('/')
    $address = $null
    return ([int]$parts[1] -ge 8 -and [Net.IPAddress]::TryParse($parts[0], [ref]$address) -and $address.ToString() -eq $parts[0])
}

function Get-GcmsManagedFirewallState {
    # The managed rule as a plain object (for the backup), or $null when it does not exist.
    param([Parameter(Mandatory)][string]$Name)
    $rule = Get-NetFirewallRule -PolicyStore PersistentStore -Name $Name -ErrorAction SilentlyContinue
    if (-not $rule) { return $null }
    [pscustomobject]@{
        Name = $rule.Name; DisplayName = $rule.DisplayName; Description = $rule.Description; Enabled = [string]$rule.Enabled
        Profile = @(([string]$rule.Profile).Split(',') | ForEach-Object { $_.Trim() } | Where-Object { $_ })
        LocalPort = [string](($rule | Get-NetFirewallPortFilter).LocalPort)
        Program = [string](($rule | Get-NetFirewallApplicationFilter).Program)
        InterfaceAlias = @(($rule | Get-NetFirewallInterfaceFilter).InterfaceAlias)
        RemoteAddress = @(($rule | Get-NetFirewallAddressFilter).RemoteAddress)
    }
}

function Test-GcmsFirewallPortListed {
    # Pure: an explicit port or range in a LocalPorts value (a "*" program rule is judged by its program instead).
    param([string]$Ports, [int]$Port)
    foreach ($part in @(([string]$Ports).Split(',') | ForEach-Object { $_.Trim() } | Where-Object { $_ })) {
        if ($part -match '^(\d+)-(\d+)$' -and $Port -ge [int]$Matches[1] -and $Port -le [int]$Matches[2]) { return $true }
        if ($part -match '^\d+$' -and [int]$part -eq $Port) { return $true }
    }
    $false
}

function Get-GcmsFirewallFindings {
    # Read-only (Windows Firewall COM API: fast, and complete without elevation): other enabled inbound rules that admit
    # the port, PostgreSQL exposure, and the adapter's network category.
    param([int]$Port, [string]$ManagedName, [string]$InterfaceAlias)
    $marker = 'GamingCafe managed local LAN HTTPS rule'
    $policy = New-Object -ComObject HNetCfg.FwPolicy2
    foreach ($rule in $policy.Rules) {
        if (-not $rule.Enabled -or $rule.Direction -ne 1 -or $rule.Action -ne 1 -or $rule.Protocol -ne 6) { continue }
        $program = [string]$rule.ApplicationName
        if ($rule.Description -ne $marker -and (Test-GcmsFirewallPortListed -Ports $rule.LocalPorts -Port $Port) -and
            (-not $program -or $program -like '*\GamingCafe.Api.exe')) {
            "Another enabled inbound rule also allows TCP ${Port}: '$($rule.Name)' (remote $($rule.RemoteAddresses)). Review it; GCMS does not change rules it does not own."
        } elseif ($program -like '*\GamingCafe.Api.exe' -and [string]$rule.LocalPorts -in @('*', '') -and [string]$rule.RemoteAddresses -eq '*') {
            "Rule '$($rule.Name)' admits $program on ALL ports from ANY address (typically created by the Windows 'Allow access' prompt). Disable it once the managed rule is in place."
        }
        if ((Test-GcmsFirewallPortListed -Ports $rule.LocalPorts -Port 5432) -or $program -like '*\postgres.exe') {
            "PostgreSQL is reachable through inbound rule '$($rule.Name)'. GCMS never needs that from the LAN; disable it unless another system requires it."
        }
    }
    if ($InterfaceAlias) {
        $category = (Get-NetConnectionProfile -InterfaceAlias $InterfaceAlias -ErrorAction SilentlyContinue).NetworkCategory
        if ([string]$category -eq 'Public') {
            "The network on '$InterfaceAlias' is Public; the GCMS rule applies to Private/Domain networks only. If this is the cafe LAN, an administrator can run: Set-NetConnectionProfile -InterfaceAlias '$InterfaceAlias' -NetworkCategory Private"
        }
    }
}

if ($env:GCMS_FIREWALL_FUNCTIONS_ONLY -eq '1') { return }

$name = "GamingCafe-LanHttps-$Port"
$marker = 'GamingCafe managed local LAN HTTPS rule'

if ($Action -eq 'Status') {
    $state = Get-GcmsManagedFirewallState -Name $name
    if ($state) { "Managed rule '$($state.DisplayName)': enabled $($state.Enabled); program $($state.Program); adapter $($state.InterfaceAlias -join ', '); from $($state.RemoteAddress -join ', '); profiles $($state.Profile -join ', ')." }
    else { "No managed GCMS rule for TCP $Port." }
    foreach ($finding in @(Get-GcmsFirewallFindings -Port $Port -ManagedName $name -InterfaceAlias $InterfaceAlias)) { "NOTE: $finding" }
    return
}

if (-not $ApproveFirewallChange) { throw 'Explicit approval is required. Review the interface and CIDRs, then use -ApproveFirewallChange.' }
$principal = [Security.Principal.WindowsPrincipal]::new([Security.Principal.WindowsIdentity]::GetCurrent())
if (-not $principal.IsInRole([Security.Principal.WindowsBuiltInRole]::Administrator)) {
    throw 'Administrator privileges required. Open an elevated PowerShell console.'
}
$backupDirectory = Join-Path $env:ProgramData 'GamingCafe\Firewall'

function Restore-GcmsManagedFirewallState {
    param([AllowNull()]$State, [Parameter(Mandatory)][string]$Name)
    if (Get-NetFirewallRule -PolicyStore PersistentStore -Name $Name -ErrorAction SilentlyContinue) {
        Remove-NetFirewallRule -PolicyStore PersistentStore -Name $Name
    }
    if ($State) {
        $restore = @{ Name = $State.Name; DisplayName = $State.DisplayName; Description = $State.Description; PolicyStore = 'PersistentStore'
            Direction = 'Inbound'; Action = 'Allow'; Protocol = 'TCP'; Enabled = $State.Enabled; LocalPort = $State.LocalPort }
        if ($State.Program) { $restore.Program = $State.Program }
        if (@($State.InterfaceAlias | Where-Object { $_ -and $_ -ne 'Any' }).Count) { $restore.InterfaceAlias = @($State.InterfaceAlias) }
        if (@($State.RemoteAddress | Where-Object { $_ -and $_ -ne 'Any' }).Count) { $restore.RemoteAddress = @($State.RemoteAddress) }
        if (@($State.Profile | Where-Object { $_ -and $_ -ne 'Any' }).Count) { $restore.Profile = @($State.Profile) }
        New-NetFirewallRule @restore | Out-Null
    }
}

if ($Action -eq 'Rollback') {
    if (-not $BackupFile -or -not (Test-Path -LiteralPath $BackupFile -PathType Leaf)) { throw 'Rollback needs -BackupFile <backup-*.json> from %ProgramData%\GamingCafe\Firewall.' }
    $saved = Get-Content -LiteralPath $BackupFile -Raw | ConvertFrom-Json
    if ([string]$saved.Name -ne $name) { throw "The backup is for $($saved.Name), not $name." }
    $previous = if ($saved.Existed) { $saved.State } else { $null }
    if ($PSCmdlet.ShouldProcess($name, 'Restore the saved firewall rule state')) {
        Restore-GcmsManagedFirewallState -State $previous -Name $name
        "[OK] Firewall rule $name restored to the state saved in $BackupFile ($(if ($previous) { 'rule restored' } else { 'rule removed: it did not exist before' }))."
    }
    return
}

# Apply
if (-not $ServerBinaryPath -or -not $InterfaceAlias -or -not $RemoteAddress) { throw 'Apply needs -ServerBinaryPath, -InterfaceAlias and -RemoteAddress.' }
foreach ($network in $RemoteAddress) { if (-not (Test-GcmsFirewallCidr -Network $network)) { throw "Invalid or overly broad IPv4 CIDR: $network. Use the explicit LAN network, e.g. 192.168.1.0/24." } }
$adapter = @(Get-NetAdapter | Where-Object { $_.Name -eq $InterfaceAlias -and $_.Status -eq 'Up' })
if ($adapter.Count -ne 1) { throw 'Select the exact alias of an active authorized LAN interface.' }
$path = (Resolve-Path -LiteralPath $ServerBinaryPath).Path
if (-not (Test-Path -LiteralPath $path -PathType Leaf) -or [IO.Path]::GetExtension($path) -ne '.exe') {
    throw 'Specify the exact backend executable path.'
}
$existing = Get-NetFirewallRule -PolicyStore PersistentStore -Name $name -ErrorAction SilentlyContinue
if ($existing -and $existing.Description -ne $marker) {
    throw 'A local rule with the reserved name exists and has a different owner marker.'
}
$effective = Get-NetFirewallRule -PolicyStore ActiveStore -Name $name -ErrorAction SilentlyContinue
if ($effective | Where-Object PolicyStoreSourceType -eq 'GroupPolicy') {
    throw 'The matching firewall rule is organization-managed. Contact your firewall administrator.'
}
$rule = @{
    Name = $name; PolicyStore = 'PersistentStore'; Description = $marker; Direction = 'Inbound'; Action = 'Allow'; Enabled = 'True'
    Protocol = 'TCP'; LocalPort = [string]$Port; Program = $path; Profile = $Profile; InterfaceAlias = $InterfaceAlias; RemoteAddress = $RemoteAddress
}
if ($PSCmdlet.ShouldProcess("$InterfaceAlias TCP $Port from $($RemoteAddress -join ', ')", 'Configure local LAN firewall rule')) {
    $before = Get-GcmsManagedFirewallState -Name $name
    New-Item -ItemType Directory -Path $backupDirectory -Force | Out-Null
    $backupPath = Join-Path $backupDirectory ("backup-{0}-{1}.json" -f $Port, (Get-Date -Format 'yyyyMMdd-HHmmss'))
    [pscustomobject]@{ Name = $name; Existed = [bool]$before; State = $before; SavedAt = (Get-Date).ToString('o') } |
        ConvertTo-Json -Depth 5 | Set-Content -LiteralPath $backupPath -Encoding UTF8
    try {
        if ($existing) {
            $update = $rule.Clone(); $update.Remove('Name'); $update.Remove('PolicyStore')
            Set-NetFirewallRule -PolicyStore PersistentStore -Name $name @update | Out-Null
        } else { New-NetFirewallRule @rule -DisplayName "Gaming Cafe LAN HTTPS ($Port)" | Out-Null }
    } catch {
        Restore-GcmsManagedFirewallState -State $before -Name $name
        throw "The firewall change failed and the previous state was restored: $($_.Exception.Message)"
    }
    "[OK] Inbound TCP $Port allowed to $path on '$InterfaceAlias' from $($RemoteAddress -join ', ') (profiles $($Profile -join ', '))."
    "     Previous state saved: $backupPath"
    "     Undo: & '$PSCommandPath' -Action Rollback -Port $Port -BackupFile '$backupPath' -ApproveFirewallChange"
    if (-not (Get-NetFirewallRule -PolicyStore ActiveStore -Name $name -ErrorAction SilentlyContinue)) {
        Write-Warning 'The local rule is absent from effective policy. Local rules may be disabled by Group Policy.'
    }
    foreach ($finding in @(Get-GcmsFirewallFindings -Port $Port -ManagedName $name -InterfaceAlias $InterfaceAlias)) { Write-Warning $finding }
}
