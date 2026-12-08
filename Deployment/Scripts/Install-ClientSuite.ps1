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
    [switch]$ForceOverwriteConfig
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
if (-not (Test-Path $lockSourceExe) -or -not (Test-Path (Join-Path $lockSourceDir 'GamingCafe.LockScreen.dll'))) {
    Write-Error "LockScreen companion executable and assembly are required in $lockSourceDir."
    exit 1
}

$identityCheck = & {
    $PSNativeCommandUseErrorActionPreference = $false
    & $agentSourceExe --check-identity | Out-Host
    $LASTEXITCODE
}
if ($identityCheck -notin @(0, 2, 3)) {
    throw "Agent identity preflight failed with exit code $identityCheck. Existing installation was left in place."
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
if ($svc) {
    Set-Service -Name $serviceName -StartupType Disabled
}
if ($svc -and $svc.Status -ne "Stopped") {
    Write-Host "Stopping existing $serviceName service..." -ForegroundColor Yellow
    Stop-Service -Name $serviceName -Force
    $svc.WaitForStatus("Stopped", [TimeSpan]::FromSeconds(15))
}

Get-Process -Name "GamingCafe.LockScreen" -ErrorAction SilentlyContinue | ForEach-Object {
    Write-Host "Stopping running GamingCafe.LockScreen (PID $($_.Id))..." -ForegroundColor Yellow
    Stop-Process -InputObject $_ -Force
    if (-not $_.WaitForExit(15000)) { throw "Lock Screen process did not exit." }
}

# 2. Create target directories and copy binaries
New-Item -ItemType Directory -Path $agentInstallDir -Force | Out-Null
New-Item -ItemType Directory -Path $lockInstallDir -Force | Out-Null
New-Item -ItemType Directory -Path $dataDir -Force | Out-Null
if ((Get-Item -LiteralPath $dataDir -Force).Attributes -band [IO.FileAttributes]::ReparsePoint) {
    throw "The GamingCafe data directory must be a local directory."
}

# The service trusts maintenance data only under a directory owned and writable by SYSTEM or Administrators.
$systemSid = [Security.Principal.SecurityIdentifier]::new("S-1-5-18")
$adminSid = [Security.Principal.SecurityIdentifier]::new("S-1-5-32-544")
$dataAcl = [Security.AccessControl.DirectorySecurity]::new()
$dataAcl.SetOwner($adminSid)
$dataAcl.SetAccessRuleProtection($true, $false)
foreach ($sid in @($systemSid, $adminSid)) {
    $rule = [Security.AccessControl.FileSystemAccessRule]::new(
        $sid, "FullControl", "ContainerInherit, ObjectInherit", "None", "Allow")
    $dataAcl.AddAccessRule($rule)
}
Set-Acl -LiteralPath $dataDir -AclObject $dataAcl

& $agentSourceExe --stage-lockscreen
if ($LASTEXITCODE -ne 0) { throw 'Could not prepare staged Lock Screen installation.' }

$backupDir = $null
if ((Test-Path $agentInstallDir) -or (Test-Path $lockInstallDir)) {
    $backupDir = Join-Path (Join-Path $baseInstallDir "Backup") (Get-Date -Format "yyyyMMdd-HHmmss")
    New-Item -ItemType Directory -Path $backupDir -Force | Out-Null
    if (Test-Path $agentInstallDir) { Copy-Item -Path $agentInstallDir -Destination (Join-Path $backupDir "Agent") -Recurse -Force }
    if (Test-Path $lockInstallDir) { Copy-Item -Path $lockInstallDir -Destination (Join-Path $backupDir "LockScreen") -Recurse -Force }
    Write-Host "[OK] Backed up existing client binaries to $backupDir (identity.bin and agent_config.json preserved)." -ForegroundColor Cyan
}

try {
    Get-ChildItem -Path $agentSourceDir -File | ForEach-Object {
        Copy-Item -Path $_.FullName -Destination (Join-Path $agentInstallDir $_.Name) -Force
    }
    Get-ChildItem -Path $lockSourceDir -File | ForEach-Object {
        Copy-Item -Path $_.FullName -Destination (Join-Path $lockInstallDir $_.Name) -Force
    }
    Write-Host "[OK] Deployed Agent to $agentInstallDir and LockScreen to $lockInstallDir" -ForegroundColor Green
}
catch {
    Write-Warning "Client deployment failed: $($_.Exception.Message). Attempting automatic rollback from $backupDir..."
    if ($backupDir -and (Test-Path $backupDir)) {
        $bakAgent = Join-Path $backupDir "Agent"
        $bakLock = Join-Path $backupDir "LockScreen"
        if (Test-Path $bakAgent) { Copy-Item -Path "$bakAgent\*" -Destination $agentInstallDir -Recurse -Force }
        if (Test-Path $bakLock) { Copy-Item -Path "$bakLock\*" -Destination $lockInstallDir -Recurse -Force }
        Write-Warning "Rolled back Agent and LockScreen binaries from $backupDir (identity.bin and agent_config.json untouched)."
    }
    throw
}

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
        MaintenanceTimeoutMinutes = 30
        TokenRefreshMarginSeconds = 180
        BackendDeviceId = $null
    }
    $cfgObj | ConvertTo-Json -Depth 4 | Set-Content -Path $configPath -Encoding UTF8
    Write-Host "[OK] Wrote $configPath -> ${scheme}://${ServerHost}:${ServerPort}" -ForegroundColor Green
}

# 4. Harden directory ACLs (Users: ReadAndExecute on LockScreen, no Write; Admins/SYSTEM: FullControl)
& icacls.exe $agentInstallDir /inheritance:r /grant:r "*S-1-5-18:(OI)(CI)F" "*S-1-5-32-544:(OI)(CI)F" | Out-Null
if ($LASTEXITCODE -ne 0) { throw "Could not secure $agentInstallDir." }
& icacls.exe $lockInstallDir /inheritance:r /grant:r "*S-1-5-18:(OI)(CI)F" "*S-1-5-32-544:(OI)(CI)F" "*S-1-5-32-545:(OI)(CI)RX" | Out-Null
if ($LASTEXITCODE -ne 0) { throw "Could not secure $lockInstallDir." }
Write-Host "[OK] Applied restrictive NTFS ACLs on install and data directories." -ForegroundColor Green

# 5. Create/update Windows Service with automatic failure recovery
if (-not $svc) {
    & sc.exe create $serviceName binPath= "`"$targetAgentExe`"" start= demand DisplayName= "Gaming Cafe Client Agent" | Out-Null
} else {
    & sc.exe config $serviceName binPath= "`"$targetAgentExe`"" start= demand | Out-Null
}
if ($LASTEXITCODE -ne 0) { throw "Could not configure Windows service '$serviceName'." }
& sc.exe failure $serviceName reset= 86400 actions= restart/5000/restart/10000/restart/30000 | Out-Null
& sc.exe failureflag $serviceName 1 | Out-Null

# 6. Outbound-only firewall rule (0 inbound ports on gaming PC)
$fwName = "Gaming Cafe Client Agent (Outbound)"
$fwExisting = Get-NetFirewallRule -DisplayName $fwName -ErrorAction SilentlyContinue
if ($fwExisting) { Remove-NetFirewallRule -DisplayName $fwName | Out-Null }
New-NetFirewallRule -DisplayName $fwName -Direction Outbound -Action Allow -Program $targetAgentExe -Profile @("Domain", "Private") -Enabled True | Out-Null

# 7. Start the service with persistent Lock Screen enforcement staged off.
Start-Service -Name $serviceName
$service = Get-Service -Name $serviceName
$service.WaitForStatus('Running', [TimeSpan]::FromSeconds(15))
Start-Sleep -Seconds 6
$service.Refresh()
if ($service.Status -ne 'Running') {
    & sc.exe queryex $serviceName
    throw "Service '$serviceName' did not stay running. Check the Application event log and ProgramData GamingCafe logs."
}
Set-Service -Name $serviceName -StartupType Automatic
if ($identityCheck -eq 2) {
    Write-Warning "Service is running in RE_ENROLLMENT_REQUIRED. Preserve the stored identity and complete supervised administrator recovery."
} else {
    Write-Host "[OK] Service '$serviceName' installed and remained running during the startup check." -ForegroundColor Green
}
Write-Host 'Lock Screen enforcement is staged off. Complete the recovery verification before running --enable-lockscreen.'
