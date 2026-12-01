<#
.SYNOPSIS
    Installs the GamingCafe Client Suite (ClientAgent Windows Service + LockScreen WPF Companion).
.DESCRIPTION
    Deploys GamingCafe.ClientAgent.exe to %ProgramFiles%\GamingCafe\Agent\ and
    GamingCafe.LockScreen.exe (+ WPF native dependencies) to %ProgramFiles%\GamingCafe\LockScreen\.
    Configures the GamingCafeClientAgent Windows Service (Session 0), failure recovery,
    restrictive directory ACLs, and outbound-only Windows Firewall rules.
#>
[CmdletBinding()]
param(
    [Parameter(Mandatory = $true)]
    [string]$ServerHost,
    [int]$ServerPort = 5022,
    [switch]$UseHttps = $true,
    [switch]$ForceOverwriteConfig,
    [switch]$ApplyHardening
)

Set-StrictMode -Version Latest
$ErrorActionPreference = "Stop"
if (-not $UseHttps) { throw "The Client Suite requires HTTPS." }

$isAdmin = ([Security.Principal.WindowsPrincipal][Security.Principal.WindowsIdentity]::GetCurrent()).IsInRole([Security.Principal.WindowsBuiltInRole]::Administrator)
if (-not $isAdmin) {
    Write-Error "Administrator privileges are required to install the GamingCafe Client Suite."
    exit 1
}

$clientRoot = Split-Path -Parent $PSScriptRoot
$agentSourceDir = Join-Path $clientRoot "Agent"
$lockSourceDir = Join-Path $clientRoot "LockScreen"
$agentSourceExe = Join-Path $agentSourceDir "GamingCafe.ClientAgent.exe"
$lockSourceExe = Join-Path $lockSourceDir "GamingCafe.LockScreen.exe"

if (-not (Test-Path $agentSourceExe)) {
    Write-Error "Client Agent binary not found: $agentSourceExe"
    exit 1
}
if (-not (Test-Path $lockSourceExe)) {
    Write-Error "LockScreen companion binary not found: $lockSourceExe"
    exit 1
}

$baseInstallDir = Join-Path $env:ProgramFiles "GamingCafe"
$agentInstallDir = Join-Path $baseInstallDir "Agent"
$lockInstallDir = Join-Path $baseInstallDir "LockScreen"
$targetAgentExe = Join-Path $agentInstallDir "GamingCafe.ClientAgent.exe"
$dataDir = Join-Path $env:ProgramData "GamingCafe"
$configPath = Join-Path $dataDir "agent_config.json"
$serviceName = "GamingCafeClientAgent"

# 1. Stop existing service and LockScreen process before updating binaries
$svc = Get-Service -Name $serviceName -ErrorAction SilentlyContinue
if ($svc -and $svc.Status -eq "Running") {
    Write-Host "Stopping existing $serviceName service..." -ForegroundColor Yellow
    Stop-Service -Name $serviceName -Force
    $svc.WaitForStatus("Stopped", [TimeSpan]::FromSeconds(15))
}

Get-Process -Name "GamingCafe.LockScreen" -ErrorAction SilentlyContinue | ForEach-Object {
    Write-Host "Stopping running GamingCafe.LockScreen (PID $($_.Id))..." -ForegroundColor Yellow
    Stop-Process -Id $_.Id -Force -ErrorAction SilentlyContinue
}
Start-Sleep -Milliseconds 500

# 2. Create target directories and copy binaries
New-Item -ItemType Directory -Path $agentInstallDir -Force | Out-Null
New-Item -ItemType Directory -Path $lockInstallDir -Force | Out-Null
New-Item -ItemType Directory -Path $dataDir -Force | Out-Null

Get-ChildItem -Path $agentSourceDir -File | ForEach-Object {
    Copy-Item -Path $_.FullName -Destination (Join-Path $agentInstallDir $_.Name) -Force
}
Get-ChildItem -Path $lockSourceDir -File | ForEach-Object {
    Copy-Item -Path $_.FullName -Destination (Join-Path $lockInstallDir $_.Name) -Force
}
Write-Host "[OK] Deployed Agent to $agentInstallDir and LockScreen to $lockInstallDir" -ForegroundColor Green

# 3. Write agent_config.json
if ((Test-Path $configPath) -and -not $ForceOverwriteConfig) {
    Write-Host "[SKIP] Existing $configPath preserved. Use -ForceOverwriteConfig to overwrite." -ForegroundColor Yellow
} else {
    $scheme = if ($UseHttps) { "https" } else { "http" }
    $cfgObj = [ordered]@{
        ServerHost = $ServerHost
        ServerPort = $ServerPort
        UseHttps = [bool]$UseHttps
        HeartbeatIntervalSeconds = 5
        TokenRefreshMarginSeconds = 180
        BackendDeviceId = $null
    }
    $cfgObj | ConvertTo-Json -Depth 4 | Set-Content -Path $configPath -Encoding UTF8
    Write-Host "[OK] Wrote $configPath -> ${scheme}://${ServerHost}:${ServerPort}" -ForegroundColor Green
}

# 4. Harden directory ACLs (Users: ReadAndExecute on LockScreen, no Write; Admins/SYSTEM: FullControl)
& icacls.exe $agentInstallDir /inheritance:r /grant "SYSTEM:(OI)(CI)F" "Administrators:(OI)(CI)F" | Out-Null
& icacls.exe $lockInstallDir /inheritance:r /grant "SYSTEM:(OI)(CI)F" "Administrators:(OI)(CI)F" "Users:(OI)(CI)RX" | Out-Null
& icacls.exe $dataDir /inheritance:r /grant "SYSTEM:(OI)(CI)F" "Administrators:(OI)(CI)F" | Out-Null
Write-Host "[OK] Applied restrictive NTFS ACLs on install and data directories." -ForegroundColor Green

# 5. Create/update Windows Service with automatic failure recovery
if (-not $svc) {
    & sc.exe create $serviceName binPath= "`"$targetAgentExe`"" start= auto DisplayName= "Gaming Cafe Client Agent" | Out-Null
} else {
    & sc.exe config $serviceName binPath= "`"$targetAgentExe`"" start= auto | Out-Null
}
& sc.exe failure $serviceName reset= 86400 actions= restart/5000/restart/10000/restart/30000 | Out-Null
& sc.exe failureflag $serviceName 1 | Out-Null

# 6. Outbound-only firewall rule (0 inbound ports on gaming PC)
$fwName = "Gaming Cafe Client Agent (Outbound)"
$fwExisting = Get-NetFirewallRule -DisplayName $fwName -ErrorAction SilentlyContinue
if ($fwExisting) { Remove-NetFirewallRule -DisplayName $fwName | Out-Null }
New-NetFirewallRule -DisplayName $fwName -Direction Outbound -Action Allow -Program $targetAgentExe -Profile @("Domain", "Private") -Enabled True | Out-Null

# 7. Optional Windows Kiosk / LockScreen Hardening
if ($ApplyHardening) {
    $hardenScript = Join-Path $PSScriptRoot "Apply-LockScreenHardening.ps1"
    if (Test-Path $hardenScript) {
        & $hardenScript
    }
}

# 8. Start service (watchdog will launch LockScreen in active interactive console session)
Start-Service -Name $serviceName
Write-Host "[OK] Service '$serviceName' installed and started. LockScreen watchdog is active." -ForegroundColor Green
