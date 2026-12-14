#Requires -Version 7.4
[CmdletBinding(SupportsShouldProcess)]
param(
    [Parameter(Mandatory)][string]$ServerHost,
    [ValidateRange(1,65535)][int]$ServerPort = 5022,
    [switch]$RestartAgentService
)
Set-StrictMode -Version Latest
$ErrorActionPreference = 'Stop'
if ([Uri]::CheckHostName($ServerHost) -eq 'Unknown') { throw 'Specify a valid server hostname or IP address.' }
$principal = [Security.Principal.WindowsPrincipal]::new([Security.Principal.WindowsIdentity]::GetCurrent())
if (-not $principal.IsInRole([Security.Principal.WindowsBuiltInRole]::Administrator)) { throw 'Open an elevated PowerShell console.' }
$path = Join-Path $env:ProgramData 'GamingCafe/agent_config.json'
$config = Get-Content -LiteralPath $path -Raw | ConvertFrom-Json -AsHashtable
if ($null -eq $config -or $config -isnot [System.Collections.IDictionary]) { throw 'Agent configuration must be a JSON object.' }
$config['ServerHost'] = $ServerHost
$config['ServerPort'] = $ServerPort
$config['UseHttps'] = $true
if ($PSCmdlet.ShouldProcess($path, 'Update the Agent HTTPS endpoint')) {
    $temporary = "$path.$([guid]::NewGuid().ToString('N')).tmp"
    try {
        [IO.File]::WriteAllText($temporary, ($config | ConvertTo-Json -Depth 100))
        [IO.File]::Replace($temporary,$path,[NullString]::Value)
    } finally {
        if ([IO.File]::Exists($temporary)) { [IO.File]::Delete($temporary) }
    }
}
if ($RestartAgentService -and $PSCmdlet.ShouldProcess('GamingCafeClientAgent','Restart the Agent service')) {
    Restart-Service -Name GamingCafeClientAgent
    $agentService = Get-Service -Name GamingCafeClientAgent
    $agentService.WaitForStatus('Running',[TimeSpan]::FromSeconds(15))
    $agentService | Select-Object Name, Status, StartType
}
try { Resolve-DnsName -Name $ServerHost -ErrorAction Stop | Out-Null }
catch { Write-Warning 'The configured Admin hostname did not resolve from this station. Check LAN DNS.' }
