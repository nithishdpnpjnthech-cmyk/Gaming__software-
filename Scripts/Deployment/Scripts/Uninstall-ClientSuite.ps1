<#
.SYNOPSIS
    Uninstalls the GamingCafe Client Suite (ClientAgent Service + LockScreen Companion).
#>
[CmdletBinding()]
param(
    [switch]$KeepConfig,
    [switch]$RevertHardening
)

Set-StrictMode -Version Latest
$ErrorActionPreference = "Stop"

$isAdmin = ([Security.Principal.WindowsPrincipal][Security.Principal.WindowsIdentity]::GetCurrent()).IsInRole([Security.Principal.WindowsBuiltInRole]::Administrator)
if (-not $isAdmin) {
    Write-Error "Administrator privileges are required to uninstall the GamingCafe Client Suite."
    exit 1
}

$serviceName = "GamingCafeClientAgent"
$baseInstallDir = Join-Path $env:ProgramFiles "GamingCafe"
$agentInstallDir = Join-Path $baseInstallDir "Agent"
$lockInstallDir = Join-Path $baseInstallDir "LockScreen"
$dataDir = Join-Path $env:ProgramData "GamingCafe"
$fwName = "Gaming Cafe Client Agent (Outbound)"

# 1. Stop and remove service
$svc = Get-Service -Name $serviceName -ErrorAction SilentlyContinue
if ($svc) {
    if ($svc.Status -eq "Running") {
        Write-Host "Stopping $serviceName..." -ForegroundColor Yellow
        Stop-Service -Name $serviceName -Force
        $svc.WaitForStatus("Stopped", [TimeSpan]::FromSeconds(15))
    }
    & sc.exe delete $serviceName | Out-Null
    Write-Host "[OK] Removed Windows Service '$serviceName'." -ForegroundColor Green
}

# 2. Stop LockScreen UI processes
Get-Process -Name "GamingCafe.LockScreen" -ErrorAction SilentlyContinue | ForEach-Object {
    Stop-Process -Id $_.Id -Force -ErrorAction SilentlyContinue
}
Start-Sleep -Milliseconds 500

# 3. Remove firewall rule
$fwExisting = Get-NetFirewallRule -DisplayName $fwName -ErrorAction SilentlyContinue
if ($fwExisting) {
    Remove-NetFirewallRule -DisplayName $fwName | Out-Null
    Write-Host "[OK] Removed firewall rule '$fwName'." -ForegroundColor Green
}

# 4. Optionally revert hardening policies
if ($RevertHardening) {
    $hardenScript = Join-Path $PSScriptRoot "Apply-LockScreenHardening.ps1"
    if (Test-Path $hardenScript) {
        & $hardenScript -Revert
    }
}

# 5. Clean up binaries and optionally config
if (Test-Path $agentInstallDir) { Remove-Item -Path $agentInstallDir -Recurse -Force }
if (Test-Path $lockInstallDir) { Remove-Item -Path $lockInstallDir -Recurse -Force }
if ((Test-Path $baseInstallDir) -and ((Get-ChildItem -Path $baseInstallDir -Force | Measure-Object).Count -eq 0)) {
    Remove-Item -Path $baseInstallDir -Force
}

if (-not $KeepConfig -and (Test-Path $dataDir)) {
    Remove-Item -Path $dataDir -Recurse -Force
    Write-Host "[OK] Removed $dataDir." -ForegroundColor Green
} elseif ($KeepConfig) {
    Write-Host "[SKIP] Preserved configuration in $dataDir." -ForegroundColor Yellow
}

Write-Host "[OK] GamingCafe Client Suite uninstalled." -ForegroundColor Green
