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
    [switch]$Revert,
    [switch]$Status
)

Set-StrictMode -Version Latest
$ErrorActionPreference = "Stop"

$hklmSystemPolicies = "HKLM:\SOFTWARE\Microsoft\Windows\CurrentVersion\Policies\System"
$hklmExplorerPolicies = "HKLM:\SOFTWARE\Microsoft\Windows\CurrentVersion\Policies\Explorer"
$statePath = Join-Path (Join-Path $env:ProgramData 'GamingCafe') 'lockscreen-policy-backup.json'
$policyEntries = @(
    @{ Path = $hklmSystemPolicies; Name = "DisableTaskMgr" },
    @{ Path = $hklmSystemPolicies; Name = "DisableLockWorkstation" },
    @{ Path = $hklmSystemPolicies; Name = "DisableChangePassword" },
    @{ Path = $hklmSystemPolicies; Name = "HideFastUserSwitching" },
    @{ Path = $hklmExplorerPolicies; Name = "NoLogoff" }
)

function Get-PolicyValueState {
    param([Parameter(Mandatory=$true)][string]$Path, [Parameter(Mandatory=$true)][string]$Name)
    $property = Get-ItemProperty -Path $Path -Name $Name -ErrorAction SilentlyContinue
    if ($null -eq $property) {
        return [pscustomobject]@{ Path = $Path; Name = $Name; Exists = $false; Value = $null }
    }
    return [pscustomobject]@{ Path = $Path; Name = $Name; Exists = $true; Value = [int]$property.$Name }
}

function Save-PolicyBackup {
    if (Test-Path -LiteralPath $statePath) { return }
    $stateDirectory = Split-Path -Parent $statePath
    if (-not (Test-Path -LiteralPath $stateDirectory)) { New-Item -ItemType Directory -Path $stateDirectory -Force | Out-Null }
    $backup = [pscustomobject]@{
        SchemaVersion = 1
        CreatedAtUtc = [DateTime]::UtcNow
        Entries = @($policyEntries | ForEach-Object { Get-PolicyValueState -Path $_.Path -Name $_.Name })
    }
    $temporary = "$statePath.$([Guid]::NewGuid().ToString('N')).tmp"
    try {
        $backup | ConvertTo-Json -Depth 4 | Set-Content -LiteralPath $temporary -Encoding UTF8 -NoNewline
        Move-Item -LiteralPath $temporary -Destination $statePath -Force
    } finally {
        Remove-Item -LiteralPath $temporary -Force -ErrorAction SilentlyContinue
    }
}

function Restore-PolicyBackup {
    if (-not (Test-Path -LiteralPath $statePath -PathType Leaf)) {
        throw "No GamingCafe LockScreen policy backup exists. Refusing to remove policies that may pre-date this installation."
    }
    $backup = Get-Content -LiteralPath $statePath -Raw | ConvertFrom-Json -ErrorAction Stop
    if ($backup.SchemaVersion -ne 1 -or $null -eq $backup.Entries) { throw 'The GamingCafe LockScreen policy backup is invalid.' }
    foreach ($entry in $backup.Entries) {
        if ($entry.Path -notin @($hklmSystemPolicies, $hklmExplorerPolicies) -or
            $entry.Name -notin @('DisableTaskMgr', 'DisableLockWorkstation', 'DisableChangePassword', 'HideFastUserSwitching', 'NoLogoff')) {
            throw 'The GamingCafe LockScreen policy backup contains an unexpected registry value.'
        }
        if (-not (Test-Path -LiteralPath $entry.Path)) { New-Item -Path $entry.Path -Force | Out-Null }
        if ([bool]$entry.Exists) {
            Set-ItemProperty -Path $entry.Path -Name $entry.Name -Value ([int]$entry.Value) -Type DWord
        } else {
            Remove-ItemProperty -Path $entry.Path -Name $entry.Name -ErrorAction SilentlyContinue
        }
    }
    Remove-Item -LiteralPath $statePath -Force
}

if ($Status) {
    foreach ($item in $policyEntries) {
        $prop = Get-ItemProperty -Path $item.Path -Name $item.Name -ErrorAction SilentlyContinue
        $val = if ($null -ne $prop) { $prop.($item.Name) } else { $null }
        $state = if ($val -eq 1) { "ENABLED" } else { "DISABLED" }
        Write-Host ("{0}: {1}" -f $item.Name, $state)
    }
    Write-Host ("GamingCafe policy backup: {0}" -f $(if (Test-Path -LiteralPath $statePath) { 'PRESENT' } else { 'NOT PRESENT' }))
    exit 0
}

$isAdmin = ([Security.Principal.WindowsPrincipal][Security.Principal.WindowsIdentity]::GetCurrent()).IsInRole([Security.Principal.WindowsBuiltInRole]::Administrator)
if (-not $isAdmin) {
    Write-Error "Administrator privileges are required to modify Windows policy registry keys."
    exit 1
}

if (-not (Test-Path $hklmSystemPolicies)) { New-Item -Path $hklmSystemPolicies -Force | Out-Null }
if (-not (Test-Path $hklmExplorerPolicies)) { New-Item -Path $hklmExplorerPolicies -Force | Out-Null }

if ($Revert) {
    Restore-PolicyBackup
    Write-Host "[OK] Restored the pre-GamingCafe LockScreen Windows policy values." -ForegroundColor Green
} else {
    Save-PolicyBackup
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
