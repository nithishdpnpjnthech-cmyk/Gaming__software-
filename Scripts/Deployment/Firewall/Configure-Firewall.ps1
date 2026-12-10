[CmdletBinding(SupportsShouldProcess)]
param(
    [ValidateRange(1,65535)][int]$Port = 5022,
    [Parameter(Mandatory)][string]$ServerBinaryPath,
    [Parameter(Mandatory)][string]$InterfaceAlias,
    [Parameter(Mandatory)][string[]]$RemoteAddress,
    [ValidateSet('Private','Domain')][string[]]$Profile = @('Private','Domain'),
    [switch]$ApproveFirewallChange
)
Set-StrictMode -Version Latest
$ErrorActionPreference = 'Stop'

if (-not $ApproveFirewallChange) { throw 'Explicit approval is required. Review the interface and CIDRs, then use -ApproveFirewallChange.' }
$principal = [Security.Principal.WindowsPrincipal]::new([Security.Principal.WindowsIdentity]::GetCurrent())
if (-not $principal.IsInRole([Security.Principal.WindowsBuiltInRole]::Administrator)) {
    throw 'Administrator privileges required. Open an elevated PowerShell console.'
}
foreach ($network in $RemoteAddress) {
    if ($network -notmatch '^\d{1,3}(\.\d{1,3}){3}/(\d|[12]\d|3[0-2])$') { throw 'Use explicit authorized IPv4 CIDRs.' }
    $parts = $network.Split('/')
    $address = $null
    if ([int]$parts[1] -lt 8 -or -not [Net.IPAddress]::TryParse($parts[0], [ref]$address) -or
        $address.ToString() -ne $parts[0]) { throw "Invalid or overly broad IPv4 CIDR: $network." }
}
$adapter = @(Get-NetAdapter | Where-Object { $_.Name -eq $InterfaceAlias -and $_.Status -eq 'Up' })
if ($adapter.Count -ne 1) { throw 'Select the exact alias of an active authorized LAN interface.' }
$path = (Resolve-Path -LiteralPath $ServerBinaryPath).Path
if (-not (Test-Path -LiteralPath $path -PathType Leaf) -or [IO.Path]::GetExtension($path) -ne '.exe') {
    throw 'Specify the exact backend executable path.'
}

$name = "GamingCafe-LanHttps-$Port"
$rule = @{
    Name = $name
    PolicyStore = 'PersistentStore'
    Description = 'GamingCafe managed local LAN HTTPS rule'
    Direction = 'Inbound'
    Action = 'Allow'
    Enabled = 'True'
    Protocol = 'TCP'
    LocalPort = [string]$Port
    Program = $path
    Profile = $Profile
    InterfaceAlias = $InterfaceAlias
    RemoteAddress = $RemoteAddress
}
$existing = Get-NetFirewallRule -PolicyStore PersistentStore -Name $name -ErrorAction SilentlyContinue
if ($existing -and $existing.Description -ne $rule.Description) {
    throw 'A local rule with the reserved name exists and has a different owner marker.'
}
$effective = Get-NetFirewallRule -PolicyStore ActiveStore -Name $name -ErrorAction SilentlyContinue
if ($effective | Where-Object PolicyStoreSourceType -eq 'GroupPolicy') {
    throw 'The matching firewall rule is organization-managed. Contact your firewall administrator.'
}
if ($PSCmdlet.ShouldProcess("$InterfaceAlias TCP $Port from $($RemoteAddress -join ', ')", 'Configure local LAN firewall rule')) {
    if ($existing) { Set-NetFirewallRule @rule | Out-Null }
    else { New-NetFirewallRule @rule -DisplayName "Gaming Cafe LAN HTTPS ($Port)" | Out-Null }

    if (-not (Get-NetFirewallRule -PolicyStore ActiveStore -Name $name -ErrorAction SilentlyContinue)) {
        Write-Warning 'The local rule is absent from effective policy. Local rules may be disabled by Group Policy.'
    }
}
