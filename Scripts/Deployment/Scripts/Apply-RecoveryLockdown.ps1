<#
.SYNOPSIS
    Applies or reverts the Windows boot-recovery lock-down for Gaming Cafe PCs.
.DESCRIPTION
    A customer who can hold Shift while choosing Restart, or who can interrupt boot twice, reaches the
    Windows Recovery Environment (WinRE) menu: a command prompt, Safe Mode and Startup Settings, all
    outside the lock screen. This script closes that door with three supported, documented settings:

      1. Windows Recovery Environment   reagentc /disable
      2. BCD recoveryenabled            No
      3. BCD bootstatuspolicy           IgnoreAllFailures   (a failed boot no longer opens the recovery menu)

    It does not touch Safe Mode started from a signed-in administrator session, BIOS/UEFI or disk
    encryption: a BIOS password and a locked boot order remain the responsibility of the cafe.

    SAFETY: with WinRE off, "Reset this PC" and Startup Repair are unavailable on this PC. Applying is
    therefore refused unless the installed Agent reports that authorized recovery has been verified
    (GamingCafe.ClientAgent.exe --check-recovery-verified), and it is refused on the GCMS server host.
    There is no override for the recovery check.

    REVERSIBILITY: the first apply records the prior state of all three settings and -Revert restores
    exactly that. If that record is missing or damaged, -Revert -ForceRemove re-enables WinRE and
    returns the two BCD values to the Windows defaults so an administrator is never stuck.
.PARAMETER Status
    Show the current state and whether a backup record exists. Changes nothing.
.PARAMETER Revert
    Restore the state recorded before the first apply.
.PARAMETER ForceRemove
    With -Revert only: do not need the backup record; enable WinRE and delete the two BCD values.
.PARAMETER AgentExecutable
    The installed Agent used to verify recovery before applying.
.PARAMETER StateDirectory
    Folder that holds the backup record. Only change this for isolated testing.
#>
[CmdletBinding()]
param(
    [switch]$Revert,
    [switch]$Status,
    [switch]$ForceRemove,
    [string]$AgentExecutable = (Join-Path $env:ProgramFiles 'GamingCafe\Agent\GamingCafe.ClientAgent.exe'),
    [string]$StateDirectory = (Join-Path $env:ProgramData 'GamingCafe'),
    [switch]$AllowOnServerHost
)

Set-StrictMode -Version Latest
$ErrorActionPreference = 'Stop'

if ($ForceRemove -and -not $Revert) { throw '-ForceRemove is only valid together with -Revert.' }

$statePath = Join-Path $StateDirectory 'recovery-lockdown-backup.json'

# ---- reading the machine -----------------------------------------------------------------------------------------------

function Get-WinReState {
    # 'Enabled', 'Disabled' or 'Unknown' (a Windows language this parser cannot read: never guessed at).
    $text = (& reagentc.exe /info 2>&1 | Out-String)
    $line = ($text -split "`r?`n" | Where-Object { $_ -match 'Windows RE' -and $_ -match ':' } | Select-Object -First 1)
    if (-not $line) { return 'Unknown' }
    if ($line -match '(?i)\bEnabled\b') { return 'Enabled' }
    if ($line -match '(?i)\bDisabled\b') { return 'Disabled' }
    return 'Unknown'
}

function Get-BcdValue {
    # The BCD element names (recoveryenabled, bootstatuspolicy) are not localized. Returns $null when absent.
    param([Parameter(Mandatory = $true)][string]$Name)
    $text = (& bcdedit.exe /enum '{current}' 2>&1 | Out-String)
    foreach ($line in ($text -split "`r?`n")) {
        if ($line -match "^\s*$Name\s+(\S+)\s*$") { return $Matches[1] }
    }
    return $null
}

function Get-CurrentState {
    [pscustomobject]@{
        WinRe            = Get-WinReState
        RecoveryEnabled  = Get-BcdValue 'recoveryenabled'
        BootStatusPolicy = Get-BcdValue 'bootstatuspolicy'
    }
}

function Test-LockedDown {
    param($State)
    $State.WinRe -eq 'Disabled' -and
        $State.RecoveryEnabled -eq 'No' -and
        $State.BootStatusPolicy -eq 'IgnoreAllFailures'
}

# ---- writing the machine -----------------------------------------------------------------------------------------------

function Invoke-Checked {
    param([Parameter(Mandatory = $true)][string]$File, [Parameter(Mandatory = $true)][string[]]$Arguments)
    $output = & $File @Arguments 2>&1 | Out-String
    if ($LASTEXITCODE -ne 0) { throw "$File $($Arguments -join ' ') failed (exit $LASTEXITCODE): $($output.Trim())" }
}

function Set-BcdValue {
    # [object], not [string]: a [string] parameter turns $null into '' and "absent" would be written as an empty value.
    param([string]$Name, [AllowNull()][object]$Value)
    if ($null -eq $Value) {
        # Absent before: put it back to absent. A value that is already absent is not an error.
        & bcdedit.exe /deletevalue '{current}' $Name 2>&1 | Out-Null
    } else {
        Invoke-Checked 'bcdedit.exe' @('/set', '{current}', $Name, $Value)
    }
}

function Set-WinReState {
    param([string]$State)
    if ($State -eq 'Enabled') { Invoke-Checked 'reagentc.exe' @('/enable') }
    elseif ($State -eq 'Disabled') { Invoke-Checked 'reagentc.exe' @('/disable') }
    # 'Unknown' is left alone on purpose.
}

function Save-Backup {
    param($State)
    if (Test-Path -LiteralPath $statePath) { return }
    if (-not (Test-Path -LiteralPath $StateDirectory)) { New-Item -ItemType Directory -Path $StateDirectory -Force | Out-Null }
    $backup = [pscustomobject]@{
        SchemaVersion    = 1
        CreatedAtUtc     = [DateTime]::UtcNow
        WinRe            = $State.WinRe
        RecoveryEnabled  = $State.RecoveryEnabled
        BootStatusPolicy = $State.BootStatusPolicy
    }
    $temporary = "$statePath.$([Guid]::NewGuid().ToString('N')).tmp"
    try {
        $backup | ConvertTo-Json -Depth 3 | Set-Content -LiteralPath $temporary -Encoding UTF8 -NoNewline
        Move-Item -LiteralPath $temporary -Destination $statePath -Force
    } finally {
        Remove-Item -LiteralPath $temporary -Force -ErrorAction SilentlyContinue
    }
}

function Restore-Backup {
    if (-not (Test-Path -LiteralPath $statePath -PathType Leaf)) {
        throw 'No GamingCafe recovery lock-down backup exists. Refusing to change recovery settings that may pre-date this installation. If WinRE must be re-enabled anyway, run with -Revert -ForceRemove.'
    }
    try { $backup = Get-Content -LiteralPath $statePath -Raw | ConvertFrom-Json -ErrorAction Stop }
    catch { throw "The recovery lock-down backup cannot be read ($($_.Exception.Message)). Run with -Revert -ForceRemove." }
    if ($backup.SchemaVersion -ne 1 -or $backup.WinRe -notin @('Enabled', 'Disabled', 'Unknown') -or
        ($null -ne $backup.RecoveryEnabled -and $backup.RecoveryEnabled -notmatch '^(Yes|No)$') -or
        ($null -ne $backup.BootStatusPolicy -and $backup.BootStatusPolicy -notmatch '^[A-Za-z]+$')) {
        throw 'The recovery lock-down backup is invalid. Run with -Revert -ForceRemove.'
    }
    Set-WinReState $backup.WinRe
    Set-BcdValue 'recoveryenabled' $backup.RecoveryEnabled
    Set-BcdValue 'bootstatuspolicy' $backup.BootStatusPolicy
    Remove-Item -LiteralPath $statePath -Force
}

function Assert-RecoveryVerified {
    if (-not (Test-Path -LiteralPath $AgentExecutable -PathType Leaf)) {
        throw "Refusing to lock down Windows recovery: the installed Agent was not found at '$AgentExecutable', so authorized recovery cannot be verified."
    }
    & $AgentExecutable --check-recovery-verified | Out-Null
    if ($LASTEXITCODE -ne 0) {
        throw 'Refusing to lock down Windows recovery: authorized recovery has not been verified on this PC. Provision the maintenance credential, then verify unlock and re-lock with the LockScreen first (Documentation/Production/AgentLockScreenRecoveryVerification.md).'
    }
}

function Test-GcmsServerHost {
    [bool](Get-Service -Name 'GamingCafeServer' -ErrorAction SilentlyContinue) -or
        (Test-Path -LiteralPath (Join-Path $env:ProgramData 'GamingCafe\Certs\approved-lan-binding.json') -PathType Leaf)
}

# ---- main --------------------------------------------------------------------------------------------------------------

$isAdmin = ([Security.Principal.WindowsPrincipal][Security.Principal.WindowsIdentity]::GetCurrent()).IsInRole([Security.Principal.WindowsBuiltInRole]::Administrator)
if (-not $isAdmin) { Write-Error 'Administrator privileges are required to read or change boot recovery settings.'; exit 1 }

if ($Status) {
    $s = Get-CurrentState
    Write-Host ("Windows RE:       {0}" -f $s.WinRe)
    Write-Host ("recoveryenabled:  {0}" -f $(if ($null -eq $s.RecoveryEnabled) { '(not set)' } else { $s.RecoveryEnabled }))
    Write-Host ("bootstatuspolicy: {0}" -f $(if ($null -eq $s.BootStatusPolicy) { '(not set)' } else { $s.BootStatusPolicy }))
    Write-Host ("Recovery lock-down: {0}" -f $(if (Test-LockedDown $s) { 'ENABLED' } else { 'DISABLED' }))
    Write-Host ("GamingCafe recovery backup: {0}" -f $(if (Test-Path -LiteralPath $statePath) { 'PRESENT' } else { 'NOT PRESENT' }))
    exit 0
}

if ($Revert) {
    if ($ForceRemove) {
        Set-WinReState 'Enabled'
        Set-BcdValue 'recoveryenabled' $null
        Set-BcdValue 'bootstatuspolicy' $null
        Remove-Item -LiteralPath $statePath -Force -ErrorAction SilentlyContinue
        Write-Host '[OK] WinRE re-enabled and the two BCD recovery values returned to the Windows defaults (-ForceRemove).' -ForegroundColor Yellow
    } else {
        Restore-Backup
        Write-Host '[OK] Restored the pre-GamingCafe boot recovery settings.' -ForegroundColor Green
    }
    exit 0
}

if (-not $AllowOnServerHost -and (Test-GcmsServerHost)) {
    throw 'This PC hosts the GCMS server or its approved LAN certificate. Recovery lock-down is applied only on a dedicated gaming client; nothing was changed.'
}
# Verify BEFORE any change, so a refusal changes nothing.
Assert-RecoveryVerified

$before = Get-CurrentState
Save-Backup $before
try {
    Set-WinReState 'Disabled'
    Set-BcdValue 'recoveryenabled' 'No'
    Set-BcdValue 'bootstatuspolicy' 'IgnoreAllFailures'
    $after = Get-CurrentState
    # WinRE 'Unknown' (an unreadable Windows language) cannot be proven off, so it is reported, not silently accepted.
    if (-not (Test-LockedDown $after)) {
        throw ("Recovery lock-down could not be verified (WinRE={0}, recoveryenabled={1}, bootstatuspolicy={2})." -f $after.WinRe, $after.RecoveryEnabled, $after.BootStatusPolicy)
    }
} catch {
    Write-Warning "Recovery lock-down failed: $($_.Exception.Message) Restoring the previous settings."
    try { Restore-Backup } catch { Write-Warning "Automatic restore failed: $($_.Exception.Message) Run with -Revert -ForceRemove." }
    throw
}
Write-Host '[OK] Recovery lock-down applied: WinRE off, recovery menu off, failed boots do not open recovery.' -ForegroundColor Green
Write-Host '     Set a BIOS/UEFI password and lock the boot order so customers cannot boot other media.' -ForegroundColor Cyan
