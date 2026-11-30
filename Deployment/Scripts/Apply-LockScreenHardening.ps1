<#
.SYNOPSIS
    Applies or reverts supported Windows Group Policy / Registry kiosk hardening for Gaming Cafe PCs.
.DESCRIPTION
    Standard gaming customers MUST run under a non-administrator (Standard User) Windows account.
    This script configures supported Windows Policy registry values to prevent standard users from
    terminating GamingCafe.LockScreen via Task Manager, switching users, or locking the workstation
    via Win+L / Ctrl+Alt+Del options.

    NOTE: Ctrl+Alt+Del (Secure Attention Sequence) is handled by the Windows kernel/Winlogon and is
    NOT intercepted or blocked by user-mode hooks. This script configures the supported Windows
    policies that control which options appear on the Ctrl+Alt+Del screen.
#>
[CmdletBinding()]
param(
    [switch]$Revert
)

Set-StrictMode -Version Latest
$ErrorActionPreference = "Stop"

$isAdmin = ([Security.Principal.WindowsPrincipal][Security.Principal.WindowsIdentity]::GetCurrent()).IsInRole([Security.Principal.WindowsBuiltInRole]::Administrator)
if (-not $isAdmin) {
    Write-Error "Administrator privileges are required to modify Windows policy registry keys."
    exit 1
}

$hklmSystemPolicies = "HKLM:\SOFTWARE\Microsoft\Windows\CurrentVersion\Policies\System"
$hklmExplorerPolicies = "HKLM:\SOFTWARE\Microsoft\Windows\CurrentVersion\Policies\Explorer"

if (-not (Test-Path $hklmSystemPolicies)) { New-Item -Path $hklmSystemPolicies -Force | Out-Null }
if (-not (Test-Path $hklmExplorerPolicies)) { New-Item -Path $hklmExplorerPolicies -Force | Out-Null }

if ($Revert) {
    $propsSystem = @("DisableTaskMgr", "DisableLockWorkstation", "DisableChangePassword", "HideFastUserSwitching")
    foreach ($p in $propsSystem) {
        Remove-ItemProperty -Path $hklmSystemPolicies -Name $p -ErrorAction SilentlyContinue
    }
    Remove-ItemProperty -Path $hklmExplorerPolicies -Name "NoLogoff" -ErrorAction SilentlyContinue
    Write-Host "[OK] Reverted GamingCafe LockScreen Windows policy hardening." -ForegroundColor Green
} else {
    # Disable Task Manager, Lock Workstation (Win+L / SAS), Change Password, and Fast User Switching
    Set-ItemProperty -Path $hklmSystemPolicies -Name "DisableTaskMgr" -Value 1 -Type DWord
    Set-ItemProperty -Path $hklmSystemPolicies -Name "DisableLockWorkstation" -Value 1 -Type DWord
    Set-ItemProperty -Path $hklmSystemPolicies -Name "DisableChangePassword" -Value 1 -Type DWord
    Set-ItemProperty -Path $hklmSystemPolicies -Name "HideFastUserSwitching" -Value 1 -Type DWord
    # Optionally prevent casual Sign Out from Start/SAS
    Set-ItemProperty -Path $hklmExplorerPolicies -Name "NoLogoff" -Value 1 -Type DWord

    Write-Host "[OK] Applied Windows Kiosk/LockScreen policies under HKLM Policies." -ForegroundColor Green
    Write-Host "     Ensure gaming customers sign in as a Standard User (non-Admin) account." -ForegroundColor Cyan
}
