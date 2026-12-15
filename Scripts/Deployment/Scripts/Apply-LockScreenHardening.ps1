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

    SAFETY (AF01): these policies remove Task Manager, Win+L and user switching, so applying them
    before an administrator can recover the PC would lock the workstation out. Applying is therefore
    refused unless the installed Agent reports that authorized recovery has been verified
    (GamingCafe.ClientAgent.exe --check-recovery-verified). There is no override switch.

    REVERSIBILITY: the first apply records the prior value (or absence) of each managed policy and
    -Revert restores exactly that. If that record is missing or damaged, -Revert -ForceRemove removes
    just the five values this script manages so an administrator is never stuck.
.PARAMETER ForceRemove
    With -Revert only: removes the five managed policy values without needing the backup record.
.PARAMETER AgentExecutable
    The installed Agent used to verify recovery before applying.
.PARAMETER PolicyRoot
    Registry location of the Windows policy keys. Only change this for isolated testing.
.PARAMETER StateDirectory
    Folder that holds the policy backup record. Only change this for isolated testing.
#>
[CmdletBinding()]
param(
    [switch]$Revert,
    [switch]$Status,
    [switch]$ForceRemove,
    [string]$AgentExecutable = (Join-Path $env:ProgramFiles 'GamingCafe\Agent\GamingCafe.ClientAgent.exe'),
    [ValidatePattern('^(HKLM|HKCU):\\')]
    [string]$PolicyRoot = 'HKLM:\SOFTWARE\Microsoft\Windows\CurrentVersion\Policies',
    [string]$StateDirectory = (Join-Path $env:ProgramData 'GamingCafe'),
    # This PC hosts the GCMS server (or its approved LAN certificate): refuse unless explicitly overridden.
    [switch]$AllowOnServerHost
)

Set-StrictMode -Version Latest
$ErrorActionPreference = "Stop"

function Get-GcmsWindowsKioskCapability {
    # Which supported Windows lockdown technologies this edition offers. Read-only; decides nothing by itself.
    param([AllowNull()][string]$EditionId = (Get-ItemProperty -LiteralPath 'HKLM:\SOFTWARE\Microsoft\Windows NT\CurrentVersion' -Name EditionID -ErrorAction SilentlyContinue).EditionID)
    $edition = [string]$EditionId
    $isHome = $edition -match '^Core'
    $isPro = $edition -match '^Professional'
    $isEnterprise = $edition -match '^(Enterprise|Education|IoTEnterprise)'
    [pscustomobject]@{
        EditionId        = $(if ($edition) { $edition } else { 'Unknown' })
        RegistryPolicies = $true                       # Policies\System and Policies\Explorer values: every edition
        AssignedAccess   = ($isPro -or $isEnterprise)  # Assigned Access / restricted user experience
        AppLocker        = $isEnterprise               # AppLocker enforcement is not assumed outside Enterprise/Education
        ShellLauncher    = $isEnterprise
        KeyboardFilter   = $isEnterprise
        IsHome           = $isHome
    }
}

function Test-GcmsServerHost {
    # Kiosk restrictions belong on a dedicated gaming client, never on the Admin server or a development workstation.
    [bool](Get-Service -Name 'GamingCafeServer' -ErrorAction SilentlyContinue) -or
        (Test-Path -LiteralPath (Join-Path $env:ProgramData 'GamingCafe\Certs\approved-lan-binding.json') -PathType Leaf)
}

if ($ForceRemove -and -not $Revert) { throw '-ForceRemove is only valid together with -Revert.' }

$hklmSystemPolicies = "$PolicyRoot\System"
$hklmExplorerPolicies = "$PolicyRoot\Explorer"
$statePath = Join-Path $StateDirectory 'lockscreen-policy-backup.json'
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

function Assert-RecoveryVerified {
    if (-not (Test-Path -LiteralPath $AgentExecutable -PathType Leaf)) {
        throw "Refusing to apply restrictive Windows policy: the installed Agent was not found at '$AgentExecutable', so authorized recovery cannot be verified."
    }
    & $AgentExecutable --check-recovery-verified | Out-Null
    if ($LASTEXITCODE -ne 0) {
        throw 'Refusing to apply restrictive Windows policy: authorized recovery has not been verified on this PC. Provision the maintenance credential, then verify unlock and re-lock with the LockScreen first (Documentation/Production/AgentLockScreenRecoveryVerification.md).'
    }
}

function Remove-ManagedPolicyValues {
    foreach ($item in $policyEntries) {
        if (Test-Path -LiteralPath $item.Path) {
            Remove-ItemProperty -LiteralPath $item.Path -Name $item.Name -ErrorAction SilentlyContinue
        }
    }
    Remove-Item -LiteralPath $statePath -Force -ErrorAction SilentlyContinue
}

function Restore-PolicyBackup {
    if (-not (Test-Path -LiteralPath $statePath -PathType Leaf)) {
        throw "No GamingCafe LockScreen policy backup exists. Refusing to remove policies that may pre-date this installation. If the five GamingCafe-managed policy values must be removed anyway, run with -Revert -ForceRemove."
    }
    try {
        $backup = Get-Content -LiteralPath $statePath -Raw | ConvertFrom-Json -ErrorAction Stop
    } catch {
        throw "The GamingCafe LockScreen policy backup cannot be read ($($_.Exception.Message)). Run with -Revert -ForceRemove to remove the five managed policy values."
    }
    if ($backup.SchemaVersion -ne 1 -or $null -eq $backup.Entries) { throw 'The GamingCafe LockScreen policy backup is invalid. Run with -Revert -ForceRemove to remove the five managed policy values.' }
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
if (-not $isAdmin -and $PolicyRoot -like 'HKLM:*') {
    Write-Error "Administrator privileges are required to modify Windows policy registry keys."
    exit 1
}

if ($Revert) {
    if ($ForceRemove) {
        Remove-ManagedPolicyValues
        Write-Host "[OK] Removed the five GamingCafe-managed LockScreen Windows policy values (-ForceRemove)." -ForegroundColor Yellow
    } else {
        Restore-PolicyBackup
        Write-Host "[OK] Restored the pre-GamingCafe LockScreen Windows policy values." -ForegroundColor Green
    }
} else {
    $capability = Get-GcmsWindowsKioskCapability
    Write-Host ("Windows edition: {0}. Registry kiosk policies: supported. Assigned Access: {1}. AppLocker: {2}. Shell Launcher / Keyboard Filter: {3}." -f `
        $capability.EditionId, $capability.AssignedAccess, $capability.AppLocker, $capability.ShellLauncher)
    if ($PolicyRoot -like 'HKLM:*' -and -not $AllowOnServerHost -and (Test-GcmsServerHost)) {
        throw 'This PC hosts the GCMS server or its approved LAN certificate. Kiosk restrictions are applied only on a dedicated gaming client; nothing was changed.'
    }
    # Verify BEFORE any registry or backup write, so a refusal changes nothing.
    Assert-RecoveryVerified
    if (-not (Test-Path $hklmSystemPolicies)) { New-Item -Path $hklmSystemPolicies -Force | Out-Null }
    if (-not (Test-Path $hklmExplorerPolicies)) { New-Item -Path $hklmExplorerPolicies -Force | Out-Null }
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
