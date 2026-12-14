<#
.SYNOPSIS
    Blocks the command prompt and PowerShell for the gaming CUSTOMER account (never for administrators), reversibly.
.DESCRIPTION
    Applies supported per-user Windows policies to the customer account's own registry hive (HKEY_USERS\<SID>), so
    administrators and the maintenance/recovery path keep full access:
      - Software\Policies\Microsoft\Windows\System  DisableCMD = 2   (command prompt disabled; batch files still run,
        so game launchers that use them keep working)
      - Software\Microsoft\Windows\CurrentVersion\Policies\Explorer  DisallowRun = 1 with the list cmd.exe,
        powershell.exe, powershell_ise.exe, pwsh.exe, wt.exe (Explorer refuses to start them for this user)
    Works on every Windows edition, Home included. Limits: DisallowRun is enforced by Explorer (the Start menu, Run box,
    File Explorer), not by Windows itself; a program that starts a shell directly is not stopped. AppLocker
    (Enterprise/Education, site policy) is the stronger control where available.
    The previous values are saved once to %ProgramData%\GamingCafe\customer-shell-policy-<SID>.json; -Revert restores
    them exactly. -Status reports the current state. If the customer is not signed in, the hive is loaded and unloaded.
    Effective at the customer's next sign-in (Explorer reads DisallowRun at start).
.EXAMPLE
    .\Set-GcmsCustomerShellRestrictions.ps1 -CustomerAccount Gamer
    .\Set-GcmsCustomerShellRestrictions.ps1 -CustomerAccount Gamer -Status
    .\Set-GcmsCustomerShellRestrictions.ps1 -CustomerAccount Gamer -Revert
#>
[CmdletBinding()]
param(
    [Parameter(Mandatory = $true)][string]$CustomerAccount,
    [switch]$Revert,
    [switch]$Status,
    # This PC hosts the GCMS server or its approved LAN certificate: refuse unless explicitly overridden (test machines).
    [switch]$AllowOnServerHost
)
Set-StrictMode -Version Latest
$ErrorActionPreference = 'Stop'

function Get-GcmsCustomerShellPolicyPlan {
    # Pure: the per-user values this script owns. Paths are relative to the user's hive root.
    $blocked = @('cmd.exe', 'powershell.exe', 'powershell_ise.exe', 'pwsh.exe', 'wt.exe')
    $plan = @(
        [pscustomobject]@{ Key = 'Software\Policies\Microsoft\Windows\System'; Name = 'DisableCMD'; Value = 2; Type = 'DWord' },
        [pscustomobject]@{ Key = 'Software\Microsoft\Windows\CurrentVersion\Policies\Explorer'; Name = 'DisallowRun'; Value = 1; Type = 'DWord' })
    for ($i = 0; $i -lt $blocked.Count; $i++) {
        $plan += [pscustomobject]@{ Key = 'Software\Microsoft\Windows\CurrentVersion\Policies\Explorer\DisallowRun'; Name = "Gcms$($i + 1)"; Value = $blocked[$i]; Type = 'String' }
    }
    $plan
}

function Test-GcmsCustomerShellPolicyApplied {
    # Pure: given the current values (hashtable "Key|Name" -> value), is every planned value in place?
    param([Parameter(Mandatory = $true)][hashtable]$Current)
    foreach ($entry in @(Get-GcmsCustomerShellPolicyPlan)) {
        $key = "$($entry.Key)|$($entry.Name)"
        if (-not $Current.ContainsKey($key) -or [string]$Current[$key] -ne [string]$entry.Value) { return $false }
    }
    $true
}

if ($env:GCMS_SHELL_POLICY_FUNCTIONS_ONLY -eq '1') { return }

if (-not ([Security.Principal.WindowsPrincipal][Security.Principal.WindowsIdentity]::GetCurrent()).IsInRole([Security.Principal.WindowsBuiltInRole]::Administrator)) {
    throw 'Run from an elevated PowerShell (administrator).'
}
if (-not $AllowOnServerHost -and ((Get-Service -Name 'GamingCafeServer' -ErrorAction SilentlyContinue) -or
        (Test-Path -LiteralPath (Join-Path $env:ProgramData 'GamingCafe\Certs\approved-lan-binding.json')))) {
    throw 'This PC hosts the GCMS server or its approved LAN certificate. Customer shell restrictions belong on gaming PCs only; nothing was changed.'
}
try { $sid = (New-Object Security.Principal.NTAccount($CustomerAccount)).Translate([Security.Principal.SecurityIdentifier]).Value }
catch { throw "Account '$CustomerAccount' was not found on this PC." }
if ($sid -eq [Security.Principal.WindowsIdentity]::GetCurrent().User.Value) { throw 'Do not restrict the account you are signed in with: use the customer account name.' }
$admins = @(Get-LocalGroupMember -SID 'S-1-5-32-544' -ErrorAction SilentlyContinue | ForEach-Object { $_.SID.Value })
if ($admins -contains $sid) { throw "'$CustomerAccount' is a local administrator. Shell restrictions apply only to standard customer accounts (administrators keep recovery access)." }

$profilePath = (Get-ItemProperty -LiteralPath "HKLM:\SOFTWARE\Microsoft\Windows NT\CurrentVersion\ProfileList\$sid" -Name ProfileImagePath -ErrorAction SilentlyContinue).ProfileImagePath
$loadedHere = $false
$hiveName = $sid
if (-not (Test-Path -LiteralPath "Registry::HKEY_USERS\$sid")) {
    if (-not $profilePath) { throw "'$CustomerAccount' has never signed in on this PC (no profile). Sign in as the customer once, sign out, then run this again." }
    $hiveName = "GCMS_$($sid -replace '[^0-9A-Za-z]', '_')"
    & reg.exe load "HKU\$hiveName" (Join-Path $profilePath 'NTUSER.DAT') | Out-Null
    if ($LASTEXITCODE -ne 0) { throw "Could not load the registry hive of '$CustomerAccount' (is the account signed in elsewhere?)." }
    $loadedHere = $true
}
$hive = "Registry::HKEY_USERS\$hiveName"
$backupPath = Join-Path $env:ProgramData "GamingCafe\customer-shell-policy-$sid.json"

function Read-GcmsCurrentValues {
    $current = @{}
    foreach ($entry in @(Get-GcmsCustomerShellPolicyPlan)) {
        $item = Get-ItemProperty -LiteralPath "$hive\$($entry.Key)" -Name $entry.Name -ErrorAction SilentlyContinue
        if ($null -ne $item) { $current["$($entry.Key)|$($entry.Name)"] = $item.($entry.Name) }
    }
    $current
}

try {
    if ($Status) {
        $current = Read-GcmsCurrentValues
        $applied = Test-GcmsCustomerShellPolicyApplied -Current $current
        "Customer '$CustomerAccount' ($sid): command prompt and PowerShell restrictions $(if ($applied) { 'APPLIED' } else { 'NOT APPLIED' })."
        if (Test-Path -LiteralPath $backupPath) { "Previous values recorded: $backupPath (used by -Revert)." }
        return
    }
    if ($Revert) {
        if (-not (Test-Path -LiteralPath $backupPath)) { throw "No record of the previous values for '$CustomerAccount' ($backupPath); nothing was changed." }
        $saved = @((Get-Content -LiteralPath $backupPath -Raw | ConvertFrom-Json) | ForEach-Object { $_ })
        $planned = @(Get-GcmsCustomerShellPolicyPlan | ForEach-Object { "$($_.Key)|$($_.Name)" })
        foreach ($entry in $saved) {
            if ($planned -notcontains "$($entry.Key)|$($entry.Name)") { throw 'The saved record contains a value this script does not own; nothing further was changed.' }
            $path = "$hive\$($entry.Key)"
            if ([bool]$entry.Existed) {
                if (-not (Test-Path -LiteralPath $path)) { New-Item -Path $path -Force | Out-Null }
                Set-ItemProperty -LiteralPath $path -Name $entry.Name -Value $entry.Value -Type $entry.Type
            } else { Remove-ItemProperty -LiteralPath $path -Name $entry.Name -ErrorAction SilentlyContinue }
        }
        Remove-Item -LiteralPath $backupPath -Force
        "[OK] Restored the previous command prompt / PowerShell settings of '$CustomerAccount' (effective at the next sign-in)."
        return
    }
    $plan = @(Get-GcmsCustomerShellPolicyPlan)
    if (-not (Test-Path -LiteralPath $backupPath)) {
        $record = foreach ($entry in $plan) {
            $item = Get-ItemProperty -LiteralPath "$hive\$($entry.Key)" -Name $entry.Name -ErrorAction SilentlyContinue
            [pscustomobject]@{ Key = $entry.Key; Name = $entry.Name; Type = $entry.Type; Existed = ($null -ne $item); Value = $(if ($null -ne $item) { $item.($entry.Name) } else { $null }) }
        }
        New-Item -ItemType Directory -Path (Split-Path -Parent $backupPath) -Force | Out-Null
        ConvertTo-Json -InputObject @($record) -Depth 3 | Set-Content -LiteralPath $backupPath -Encoding UTF8
    }
    try {
        foreach ($entry in $plan) {
            $path = "$hive\$($entry.Key)"
            if (-not (Test-Path -LiteralPath $path)) { New-Item -Path $path -Force | Out-Null }
            Set-ItemProperty -LiteralPath $path -Name $entry.Name -Value $entry.Value -Type $entry.Type
        }
    } catch {
        throw "Applying failed part-way ($($_.Exception.Message)). Run with -Revert to restore the recorded values."
    }
    if (-not (Test-GcmsCustomerShellPolicyApplied -Current (Read-GcmsCurrentValues))) { throw 'The values were written but do not read back as applied.' }
    "[OK] '$CustomerAccount': command prompt disabled; cmd, PowerShell, PowerShell ISE, pwsh and Windows Terminal blocked from Explorer (next sign-in)."
    "     Undo: .\Set-GcmsCustomerShellRestrictions.ps1 -CustomerAccount '$CustomerAccount' -Revert"
} finally {
    if ($loadedHere) {
        [GC]::Collect(); [GC]::WaitForPendingFinalizers()
        & reg.exe unload "HKU\$hiveName" | Out-Null
        if ($LASTEXITCODE -ne 0) { Write-Warning "The customer hive HKU\$hiveName could not be unloaded yet; it is released at the next restart." }
    }
}
