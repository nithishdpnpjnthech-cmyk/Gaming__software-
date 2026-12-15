<#
.SYNOPSIS
    Authorized uninstall of the GamingCafe Client Suite (ClientAgent service + Lock Screen companion).
.DESCRIPTION
    By default the device data in %ProgramData%\GamingCafe is PRESERVED: the device identity (identity.bin), its server
    registration, the configuration, the maintenance credential and audit outbox, and any policy backups. Reinstalling or
    upgrading later then continues as the same registered device. Uninstall is not needed before an upgrade: run
    GamingCafe.ClientSetup.exe (or Install-ClientSuite.ps1) and an older Agent is upgraded in place.

    -RemoveData deletes only the Client's own files in that folder (never other GamingCafe data such as server
    certificates or database backups) and clears the kiosk protection ledger, so a later installation starts as a new,
    unprotected device that must be enrolled and approved again. It asks for confirmation (use -Confirm:$false only
    in an authorized, scripted decommissioning).

    The uninstall is refused while a paid session is active or paused on this PC unless -AllowSessionInterruption is passed.
.PARAMETER KeepConfig
    Accepted for compatibility; preserving the data is now the default.
#>
[CmdletBinding(SupportsShouldProcess = $true, ConfirmImpact = 'High')]
param(
    [switch]$KeepConfig,
    [switch]$RemoveData,
    [switch]$RevertHardening,
    [switch]$AllowSessionInterruption
)

Set-StrictMode -Version Latest
$ErrorActionPreference = "Stop"

$isAdmin = ([Security.Principal.WindowsPrincipal][Security.Principal.WindowsIdentity]::GetCurrent()).IsInRole([Security.Principal.WindowsBuiltInRole]::Administrator)
if (-not $isAdmin) {
    Write-Error "Administrator privileges are required to uninstall the GamingCafe Client Suite."
    exit 1
}
if ($KeepConfig -and $RemoveData) { throw '-KeepConfig and -RemoveData contradict each other.' }

$serviceName = "GamingCafeClientAgent"
$baseInstallDir = Join-Path $env:ProgramFiles "GamingCafe"
$agentInstallDir = Join-Path $baseInstallDir "Agent"
$lockInstallDir = Join-Path $baseInstallDir "LockScreen"
$agentExe = Join-Path $agentInstallDir "GamingCafe.ClientAgent.exe"
$dataDir = Join-Path $env:ProgramData "GamingCafe"
$fwName = "Gaming Cafe Client Agent (Outbound)"
# Only these Client files and folders are ever removed with -RemoveData.
$clientDataItems = @('identity.bin', 'agent_config.json', 'maintenance', 'logs', 'updates', 'session-ordering.bin',
    'session-recovery.bin', 'administrative-lock.bin', 'command-journal.bin', 'update-state.json', 'diagnostics-summary.json')

# 0. Do not cut off a paying customer. Read-only question to the installed Agent (exit 0 clear, 3 in progress, 4 unknown).
if (Test-Path -LiteralPath $agentExe -PathType Leaf) {
    $sessionGuard = & {
        $ErrorActionPreference = 'Continue'
        & $agentExe --check-session-guard | Out-Host
        $LASTEXITCODE
    }
    if ($sessionGuard -ne 0 -and -not $AllowSessionInterruption) {
        throw "A paid gaming session is active, paused or cannot be ruled out on this PC (guard exit code $sessionGuard). Nothing was changed. End the session first, or pass -AllowSessionInterruption for an authorized interruption."
    }
}

# 1. Stop and remove service
$svc = Get-Service -Name $serviceName -ErrorAction SilentlyContinue
if ($svc) {
    if ($svc.Status -ne "Stopped") {
        Write-Host "Stopping $serviceName..." -ForegroundColor Yellow
        Stop-Service -Name $serviceName -Force
        $svc.WaitForStatus("Stopped", [TimeSpan]::FromSeconds(15))
    }
    & sc.exe delete $serviceName | Out-Null
    if ($LASTEXITCODE -ne 0) { throw "Could not remove the Windows service '$serviceName'." }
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

# 4. Optionally revert hardening policies (before the policy backup could be removed with the data)
if ($RevertHardening) {
    $hardenScript = Join-Path $PSScriptRoot "Apply-LockScreenHardening.ps1"
    if (Test-Path $hardenScript) {
        & $hardenScript -Revert
    }
}

# 5. Remove binaries
if (Test-Path $agentInstallDir) { Remove-Item -Path $agentInstallDir -Recurse -Force }
if (Test-Path $lockInstallDir) { Remove-Item -Path $lockInstallDir -Recurse -Force }
if ((Test-Path $baseInstallDir) -and ((Get-ChildItem -Path $baseInstallDir -Force | Measure-Object).Count -eq 0)) {
    Remove-Item -Path $baseInstallDir -Force
}

# 6. Device data: preserved unless explicitly removed
if ($RemoveData -and (Test-Path -LiteralPath $dataDir)) {
    if ($PSCmdlet.ShouldProcess($dataDir, 'Delete the Client device identity, configuration, maintenance credential and logs')) {
        foreach ($name in $clientDataItems) {
            $item = Join-Path $dataDir $name
            if (Test-Path -LiteralPath $item) {
                if ((Get-Item -LiteralPath $item -Force).Attributes -band [IO.FileAttributes]::ReparsePoint) { throw "Refusing to follow a link: $item" }
                Remove-Item -LiteralPath $item -Recurse -Force
            }
        }
        # The protection ledger records that kiosk enforcement was enabled. With the markers and the credential gone it
        # would make a later installation enforce a Lock Screen that nobody can unlock, so clear it in the same step.
        $ledgerKey = 'HKLM:\SOFTWARE\GamingCafe\ClientAgent'
        if (Test-Path -LiteralPath $ledgerKey) {
            Remove-ItemProperty -LiteralPath $ledgerKey -Name 'KioskProtectionEnabled', 'RecordedAtUtc' -ErrorAction SilentlyContinue
        }
        Write-Host "[OK] Removed the Client device data from $dataDir and cleared the kiosk protection ledger. Other GamingCafe data was left in place." -ForegroundColor Green
        Write-Host "     A reinstall creates a new device that must be approved again in Admin; retire the old device record there." -ForegroundColor Yellow
    }
} else {
    Write-Host "[SKIP] Preserved the device identity, registration, configuration and maintenance data in $dataDir (reinstall continues as the same device)." -ForegroundColor Yellow
}

Write-Host "[OK] GamingCafe Client Suite uninstalled." -ForegroundColor Green
