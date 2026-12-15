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
    # An upgrade stops the Agent and the Lock Screen. By default it refuses to do that while a paid session is active or paused
    # on this PC; pass this only when the administrator accepts that the customer is cut off.
    [switch]$AllowSessionInterruption,
    # Installing an older Client over a newer one is refused unless an administrator explicitly authorizes the rollback.
    [switch]$AllowDowngrade,
    # After a verified deployment, prompt (masked, interactive console) for the offline maintenance password and start the
    # Lock Screen for recovery verification: the same steps the setup wizard performs.
    [switch]$ProvisionMaintenanceCredential,
    # A registered PC whose server endpoint changed (new IP, hostname or port) is moved to it with the Agent's
    # --set-endpoint command, keeping its device identity and approval. Without this switch the old endpoint is kept.
    [switch]$MigrateEndpoint,
    # SHA-256 fingerprints of the code-signing certificates whose signed client updates this PC may install remotely. They are
    # added to TrustedUpdateSignerSha256 in agent_config.json (existing pins are kept). Only the public certificate hash is
    # given here; the signing key never leaves the build machine. Without a pin the Agent refuses every remote update.
    [string[]]$TrustedUpdateSignerSha256 = @()
)

function Get-ClientEndpointChange {
    # Read-only comparison of the existing configuration with the requested endpoint. A registered device has its server
    # bound in the protected identity, so its endpoint can only change through the Agent's --set-endpoint migration.
    param([AllowNull()][string]$ExistingJson, [string]$HostName, [int]$Port)
    $result = [pscustomobject]@{ Registered = $false; Changed = $false; OldHost = $null; OldPort = $null }
    if ([string]::IsNullOrWhiteSpace($ExistingJson)) { return $result }
    $existing = $ExistingJson | ConvertFrom-Json -ErrorAction Stop
    $result.OldHost = [string]$existing.ServerHost
    $result.OldPort = if ($existing.PSObject.Properties['ServerPort']) { [int]$existing.ServerPort } else { 5022 }
    $id = if ($existing.PSObject.Properties['BackendDeviceId']) { [string]$existing.BackendDeviceId } else { '' }
    $parsed = [Guid]::Empty
    $result.Registered = [Guid]::TryParse($id, [ref]$parsed) -and $parsed -ne [Guid]::Empty
    $result.Changed = ($result.OldHost -ine $HostName) -or ($result.OldPort -ne $Port)
    return $result
}

function Get-ClientComponentVersion {
    # The four-part file version of an installed or packaged component, or $null when it is missing or unversioned.
    param([string]$Path)
    if ([string]::IsNullOrWhiteSpace($Path) -or -not (Test-Path -LiteralPath $Path -PathType Leaf)) { return $null }
    $raw = (Get-Item -LiteralPath $Path).VersionInfo.FileVersion
    $parsed = $null
    if ([string]::IsNullOrWhiteSpace($raw) -or -not [Version]::TryParse(($raw -split '[ +]')[0], [ref]$parsed)) { return $null }
    return $parsed
}

function Get-ClientPayloadMismatches {
    # Every packaged file of a component whose installed copy is missing or has a different SHA-256. A same-version repair
    # copies every file, and this proves it: matching version numbers alone never stand in for the installed bytes.
    param([Parameter(Mandatory = $true)][string]$SourceDirectory, [Parameter(Mandatory = $true)][string]$TargetDirectory,
          [Parameter(Mandatory = $true)][string]$Component)
    foreach ($file in @(Get-ChildItem -LiteralPath $SourceDirectory -File)) {
        $target = Join-Path $TargetDirectory $file.Name
        if (-not (Test-Path -LiteralPath $target -PathType Leaf)) { "$Component\$($file.Name) (missing)"; continue }
        if ((Get-FileHash -LiteralPath $file.FullName -Algorithm SHA256).Hash -ne (Get-FileHash -LiteralPath $target -Algorithm SHA256).Hash) {
            "$Component\$($file.Name) (different content)"
        }
    }
}

function Get-ClientInstallMode {
    # Fresh, Upgrade, Repair (same version), RepairDamaged (service or binaries missing/unversioned) or Downgrade.
    param(
        [AllowNull()][Version]$InstalledVersion,
        [Parameter(Mandatory = $true)][Version]$SourceVersion,
        [bool]$ServicePresent,
        [bool]$AgentBinaryPresent,
        [bool]$LockScreenBinaryPresent,
        [bool]$ExistingData
    )
    if (-not $ServicePresent -and -not $AgentBinaryPresent -and -not $LockScreenBinaryPresent) {
        if ($ExistingData) { return 'RepairDamaged' }
        return 'Fresh'
    }
    if (-not $ServicePresent -or -not $AgentBinaryPresent -or -not $LockScreenBinaryPresent -or $null -eq $InstalledVersion) {
        return 'RepairDamaged'
    }
    if ($InstalledVersion -lt $SourceVersion) { return 'Upgrade' }
    if ($InstalledVersion -gt $SourceVersion) { return 'Downgrade' }
    return 'Repair'
}

function Restore-ClientCopySnapshot {
    [CmdletBinding()]
    param(
        [Parameter(Mandatory = $true)][string]$BackupDirectory,
        [Parameter(Mandatory = $true)][string]$AgentDirectory,
        [Parameter(Mandatory = $true)][string]$LockDirectory,
        [Parameter(Mandatory = $true)][AllowEmptyCollection()][object[]]$IntroducedFiles
    )

    foreach ($directory in @($BackupDirectory, $AgentDirectory, $LockDirectory)) {
        $directoryItem = Get-Item -LiteralPath $directory -Force
        if (-not $directoryItem.PSIsContainer -or ($directoryItem.Attributes -band [IO.FileAttributes]::ReparsePoint)) {
            throw 'A rollback directory is not a regular local directory.'
        }
    }

    # Preserve newly introduced files for diagnosis before restoring the old
    # binaries. Only files directly inside the two explicit install paths may
    # be moved; do not follow reparse points or computed directory targets.
    $validatedFiles = [System.Collections.Generic.List[object]]::new()
    foreach ($entry in $IntroducedFiles) {
        $expected = if ($entry.Component -eq 'Agent') { $AgentDirectory }
                    elseif ($entry.Component -eq 'LockScreen') { $LockDirectory }
                    else { throw 'Unknown rollback component.' }
        $target = [IO.Path]::GetFullPath([string]$entry.Path)
        if ([IO.Path]::GetDirectoryName($target) -ine [IO.Path]::GetFullPath($expected).TrimEnd('\')) {
            throw 'A rollback file was outside the expected component directory.'
        }
        if (Test-Path -LiteralPath $target) {
            $item = Get-Item -LiteralPath $target -Force
            if ($item.PSIsContainer -or ($item.Attributes -band [IO.FileAttributes]::ReparsePoint)) {
                throw 'A rollback file was not a regular file.'
            }
            $validatedFiles.Add([pscustomobject]@{ Target = $target; Component = $entry.Component; Name = $item.Name })
        }
    }
    foreach ($entry in $validatedFiles) {
        $quarantine = Join-Path (Join-Path $BackupDirectory 'IntroducedFiles') $entry.Component
        New-Item -ItemType Directory -Path $quarantine -Force | Out-Null
        Move-Item -LiteralPath $entry.Target -Destination (Join-Path $quarantine $entry.Name)
    }

    foreach ($component in @(@{ Name = 'Agent'; Target = $AgentDirectory }, @{ Name = 'LockScreen'; Target = $LockDirectory })) {
        $snapshot = Join-Path $BackupDirectory $component.Name
        if (Test-Path -LiteralPath $snapshot -PathType Container) {
            Get-ChildItem -LiteralPath $snapshot -Force | ForEach-Object {
                Copy-Item -LiteralPath $_.FullName -Destination $component.Target -Recurse -Force
            }
        }
    }
}

function Recover-ClientBeforeCopyCommit {
    [CmdletBinding()]
    param(
        [bool]$BinariesTouched,
        [bool]$BackupComplete,
        [string]$BackupDirectory,
        [string]$AgentDirectory,
        [string]$LockDirectory,
        [AllowEmptyCollection()][object[]]$IntroducedFiles,
        [bool]$StartupChanged,
        [bool]$WasRunning,
        [scriptblock]$RestoreAfterFiles,
        [scriptblock]$RestoreStartup,
        [scriptblock]$RestartService
    )
    if ($BinariesTouched) {
        if (-not $BackupComplete) { throw 'No complete binary snapshot is available for recovery.' }
        Restore-ClientCopySnapshot -BackupDirectory $BackupDirectory -AgentDirectory $AgentDirectory `
            -LockDirectory $LockDirectory -IntroducedFiles $IntroducedFiles
    }
    if ($RestoreAfterFiles) { & $RestoreAfterFiles }
    # A service is never restarted on top of a failed binary restoration.
    if ($StartupChanged) {
        & $RestoreStartup
        if ($WasRunning) { & $RestartService }
    }
}

function Restore-ClientConfigurationSnapshot {
    param([string]$ConfigPath, [string]$BackupDirectory, [bool]$OriginallyPresent)
    $snapshot = Join-Path $BackupDirectory 'agent_config.before-install.json'
    if ($OriginallyPresent) {
        if (-not (Test-Path -LiteralPath $snapshot -PathType Leaf)) { throw 'The configuration snapshot is missing.' }
        Copy-Item -LiteralPath $snapshot -Destination $ConfigPath -Force
    } elseif (Test-Path -LiteralPath $ConfigPath) {
        $item = Get-Item -LiteralPath $ConfigPath -Force
        if ($item.PSIsContainer -or ($item.Attributes -band [IO.FileAttributes]::ReparsePoint)) {
            throw 'The newly created configuration is not a regular file.'
        }
        Move-Item -LiteralPath $ConfigPath -Destination (Join-Path $BackupDirectory 'agent_config.failed-install.json')
    }
}

function Update-ClientEndpointConfiguration {
    param([Parameter(Mandatory=$true)][string]$ExistingJson, [string]$HostName, [int]$Port, [bool]$Https)
    $existing = $ExistingJson | ConvertFrom-Json -ErrorAction Stop
    if ($null -eq $existing -or $existing.GetType() -ne [System.Management.Automation.PSCustomObject]) { throw 'Existing client configuration is not a JSON object.' }
    foreach ($setting in @(@{ Name = 'ServerHost'; Value = $HostName }, @{ Name = 'ServerPort'; Value = $Port }, @{ Name = 'UseHttps'; Value = $Https })) {
        $existing | Add-Member -NotePropertyName $setting.Name -NotePropertyValue $setting.Value -Force
    }
    return ConvertTo-Json -InputObject $existing -Depth 100 -WarningAction Stop
}

function Assert-ClientEndpoint {
    param([string]$HostName, [int]$Port, [bool]$Https)
    if (-not $Https) { throw 'The Client Suite requires HTTPS.' }
    if ([Uri]::CheckHostName($HostName) -eq [UriHostNameType]::Unknown -or $Port -lt 1 -or $Port -gt 65535) {
        throw 'Enter a valid server hostname or IP address and a port between 1 and 65535.'
    }
}

function ConvertFrom-ClientProtectionReport {
    # The Agent's own evaluation, `GamingCafe.ClientAgent.exe --protection-state`: one JSON line, schema 1. Anything else,
    # including a self-contradictory report, is "unverified" ($null) and never "active".
    param([AllowNull()][string]$Output)
    if ([string]::IsNullOrWhiteSpace($Output)) { return $null }
    $lines = @($Output -split "`n" | ForEach-Object { $_.Trim() } | Where-Object { $_ })
    if ($lines.Count -eq 0) { return $null }
    try { $report = $lines[-1] | ConvertFrom-Json -ErrorAction Stop } catch { return $null }
    if ($null -eq $report -or $report.GetType() -ne [System.Management.Automation.PSCustomObject]) { return $null }
    foreach ($name in @('schema', 'enforced', 'healthy', 'reason', 'credentialReadable', 'recoveryVerified')) {
        if ($null -eq $report.PSObject.Properties[$name]) { return $null }
    }
    if (($report.schema -isnot [int] -and $report.schema -isnot [long]) -or $report.schema -ne 1) { return $null }
    foreach ($name in @('enforced', 'healthy', 'credentialReadable', 'recoveryVerified')) {
        if ($report.$name -isnot [bool]) { return $null }
    }
    # The reason is shown to the operator: accept only the Agent's identifier-style names (\z, not $, so a trailing
    # newline cannot slip through).
    if ($report.reason -isnot [string] -or $report.reason -cnotmatch '^[A-Za-z]{1,40}\z') { return $null }
    if ($report.healthy -and -not $report.enforced) { return $null }
    return [pscustomobject]@{
        Enforced           = [bool]$report.enforced
        Healthy            = [bool]$report.healthy
        Reason             = [string]$report.reason
        CredentialReadable = [bool]$report.credentialReadable
        RecoveryVerified   = [bool]$report.recoveryVerified
    }
}

function Test-ClientFailureActions {
    # The crash-recovery policy this installer configures, read from the service's FailureActions registry value so the
    # answer does not depend on the language of `sc.exe qfailure`: reset the count after 86400 s and restart the service
    # after 5 s, 10 s and 30 s. Layout: reset period, reboot message, command, action count, offset (all DWORD), then
    # one { type, delay in ms } pair per action; type 1 is "restart".
    param([AllowNull()][byte[]]$FailureActions)
    if ($null -eq $FailureActions -or $FailureActions.Length -lt 20 + 3 * 8) { return $false }
    $reset = [BitConverter]::ToUInt32($FailureActions, 0)
    $count = [BitConverter]::ToUInt32($FailureActions, 12)
    $offset = [BitConverter]::ToUInt32($FailureActions, 16)
    if ($reset -ne 86400 -or $count -lt 3 -or $offset -lt 20 -or $FailureActions.Length -lt ($offset + 8 * $count)) { return $false }
    $expectedDelays = @(5000, 10000, 30000)
    for ($i = 0; $i -lt 3; $i++) {
        $type = [BitConverter]::ToUInt32($FailureActions, [int]($offset + 8 * $i))
        $delay = [BitConverter]::ToUInt32($FailureActions, [int]($offset + 8 * $i + 4))
        if ($type -ne 1 -or $delay -ne $expectedDelays[$i]) { return $false }
    }
    return $true
}

function Get-ClientInstallVerification {
    # "The service is running" is not "the installation is complete". This judges what a Windows restart and a crash
    # depend on (automatic, non-delayed start; crash recovery), that the binaries and the device identity are in place,
    # and states the kiosk protection exactly as the Agent reported it. Only a healthy report is ever called ACTIVE.
    param(
        [Parameter(Mandatory = $true)][bool]$ServiceRunning,
        [Parameter(Mandatory = $true)][string]$ServiceStartType,
        [Parameter(Mandatory = $true)][bool]$DelayedAutoStart,
        [Parameter(Mandatory = $true)][bool]$FailureActionsConfigured,
        [Parameter(Mandatory = $true)][bool]$NonCrashFailureRecovery,
        [Parameter(Mandatory = $true)][bool]$AgentBinaryPresent,
        [Parameter(Mandatory = $true)][bool]$LockScreenBinaryPresent,
        [Parameter(Mandatory = $true)][bool]$IdentityExpected,
        [Parameter(Mandatory = $true)][bool]$IdentityPresent,
        [AllowNull()]$Protection,
        # Components whose installed version differs from the package that was just deployed.
        [string[]]$VersionMismatches = @(),
        # Installed files whose SHA-256 differs from the package (Get-ClientPayloadMismatches).
        [string[]]$PayloadMismatches = @()
    )
    $problems = [System.Collections.Generic.List[string]]::new()
    foreach ($mismatch in $VersionMismatches) { $problems.Add("the installed $mismatch does not match the package") }
    if ($PayloadMismatches.Count -gt 0) {
        $shown = @($PayloadMismatches | Select-Object -First 5) -join ', '
        $problems.Add("$($PayloadMismatches.Count) installed file(s) do not match the package checksums ($shown)")
    }
    if (-not $AgentBinaryPresent) { $problems.Add('the Agent executable is missing') }
    if (-not $LockScreenBinaryPresent) { $problems.Add('the Lock Screen executable is missing') }
    if (-not $ServiceRunning) { $problems.Add('the service is not running') }
    if ($ServiceStartType -ne 'Automatic') {
        $problems.Add("the service start type is '$ServiceStartType', not Automatic, so this PC would be unprotected after a Windows restart")
    } elseif ($DelayedAutoStart) {
        $problems.Add('the service uses delayed automatic start, so the desktop would stay open for the first minutes after a Windows restart')
    }
    if (-not $FailureActionsConfigured) { $problems.Add('crash recovery (restart after 5, 10 and 30 seconds) is not configured, so one crash would leave the desktop open until the next restart') }
    if (-not $NonCrashFailureRecovery) { $problems.Add('crash recovery does not apply when the service stops with an error exit code') }
    if ($IdentityExpected -and -not $IdentityPresent) { $problems.Add('the device identity that existed before the installation is gone') }

    if ($null -eq $Protection) {
        $state = 'Unverified'
        $text = 'UNVERIFIED (the Agent did not report its state). Do not treat this PC as protected.'
    } elseif ($Protection.Healthy) {
        $state = 'Active'
        $text = 'ACTIVE.'
    } elseif ($Protection.Enforced) {
        $state = 'RecoveryRequired'
        $text = "ENFORCED, RECOVERY REQUIRED ($($Protection.Reason)). The PC stays locked down, but an administrator must repair or re-provision the maintenance credential before it is treated as protected."
    } else {
        $state = 'StagedOff'
        $text = 'NOT ACTIVE (staged off). This PC is not protected yet.'
    }
    [pscustomobject]@{
        Deployed        = ($problems.Count -eq 0)
        Problems        = $problems.ToArray()
        ProtectionState = $state
        ProtectionText  = $text
        Complete        = ($problems.Count -eq 0 -and $state -eq 'Active')
    }
}

function Complete-ClientInstallLog {
    # Stops the transcript and keeps a copy in the protected logs directory (SYSTEM and Administrators only).
    param([AllowNull()][string]$TranscriptPath, [string]$DataDirectory)
    if (-not $TranscriptPath) { return }
    try { Stop-Transcript | Out-Null } catch { }
    try {
        $logs = Join-Path $DataDirectory 'logs'
        if (Test-Path -LiteralPath $DataDirectory -PathType Container) {
            New-Item -ItemType Directory -Path $logs -Force | Out-Null
            Copy-Item -LiteralPath $TranscriptPath -Destination (Join-Path $logs (Split-Path -Leaf $TranscriptPath)) -Force
            Write-Host "Installation log: $(Join-Path $logs (Split-Path -Leaf $TranscriptPath))"
            return
        }
    } catch { }
    Write-Host "Installation log: $TranscriptPath"
}

function Recover-ClientAfterDeploymentFailure {
    param([scriptblock]$StopNewService, [scriptblock]$RestoreConfig,
          [scriptblock]$RestoreServiceConfiguration, [scriptblock]$RestoreFilesAndStartup,
          [scriptblock]$RestoreFirewall)
    # Do not overwrite files while a newly deployed service could be using them.
    try {
        & $StopNewService
        & $RestoreConfig
        & $RestoreServiceConfiguration
        & $RestoreFilesAndStartup
    } finally {
        & $RestoreFirewall
    }
}

Set-StrictMode -Version Latest
$ErrorActionPreference = "Stop"
Assert-ClientEndpoint -HostName $ServerHost -Port $ServerPort -Https ([bool]$UseHttps)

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

# Installation log. The elevated administrator's own temp directory is private to that account; the finished log is copied
# into the protected %ProgramData%\GamingCafe\logs at the end. No secret is ever printed by this script.
$installStamp = Get-Date -Format 'yyyyMMdd-HHmmss'
$transcriptPath = Join-Path ([IO.Path]::GetTempPath()) "GamingCafe-ClientInstall-$installStamp.log"
try { Start-Transcript -LiteralPath $transcriptPath -Force | Out-Null } catch { $transcriptPath = $null }

# Version compatibility: the Agent and the Lock Screen in this package must be the same release.
$sourceAgentVersion = Get-ClientComponentVersion -Path $agentSourceExe
$sourceLockVersion = Get-ClientComponentVersion -Path (Join-Path $lockSourceDir 'GamingCafe.LockScreen.dll')
if ($null -eq $sourceAgentVersion -or $null -eq $sourceLockVersion) {
    throw 'The Client package components carry no version information; use a complete, unmodified release package.'
}
if ($sourceAgentVersion -ne $sourceLockVersion) {
    throw "The Client package is inconsistent: Agent $sourceAgentVersion and Lock Screen $sourceLockVersion are from different releases. Nothing was changed."
}
Write-Host "Client package version: $sourceAgentVersion" -ForegroundColor Cyan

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

# 1. Identify an existing installation before touching its running processes.
$svc = Get-Service -Name $serviceName -ErrorAction SilentlyContinue
$existingEnforcement = Join-Path $dataDir 'maintenance\enforcement.json'
$existingRecoveryTest = Join-Path $dataDir 'maintenance\recovery-test.json'
# The independent protection ledger (HKLM) records that enforcement was enabled even if the marker files are gone.
$ledgerValue = Get-ItemProperty -LiteralPath 'HKLM:\SOFTWARE\GamingCafe\ClientAgent' -Name KioskProtectionEnabled -ErrorAction SilentlyContinue
$preserveEnforcement = [bool]$svc -or $identityCheck -ne 3 -or $null -ne $ledgerValue -or
    (Test-Path -LiteralPath $existingEnforcement) -or (Test-Path -LiteralPath $existingRecoveryTest)

# 1a. Fresh install, upgrade, repair or downgrade. Read-only.
$lockInstallExe = Join-Path $lockInstallDir 'GamingCafe.LockScreen.exe'
$installedAgentVersion = Get-ClientComponentVersion -Path $targetAgentExe
$installMode = Get-ClientInstallMode -InstalledVersion $installedAgentVersion -SourceVersion $sourceAgentVersion `
    -ServicePresent ([bool]$svc) -AgentBinaryPresent (Test-Path -LiteralPath $targetAgentExe -PathType Leaf) `
    -LockScreenBinaryPresent (Test-Path -LiteralPath $lockInstallExe -PathType Leaf) `
    -ExistingData ($identityCheck -ne 3 -or (Test-Path -LiteralPath $configPath -PathType Leaf))
$installedText = if ($installedAgentVersion) { "$installedAgentVersion" } else { 'none' }
Write-Host "Installation mode: $installMode (installed: $installedText, package: $sourceAgentVersion)" -ForegroundColor Cyan
if ($installMode -eq 'Downgrade' -and -not $AllowDowngrade) {
    throw "A newer Client ($installedAgentVersion) is installed than this package ($sourceAgentVersion). Nothing was changed. Use the newer package, or pass -AllowDowngrade only for an authorized rollback."
}

# 1b. Do not cut off a paying customer. This runs before anything is changed or stopped. The new Agent reads the record the
# Agent keeps of its session (read-only). Exit 0 = idle, 3 = active or paused, 4 = missing or unreadable.
# Check existing installations even when the service is stopped: a paid session may still be active on the server.
if ($preserveEnforcement) {
    $sessionGuard = & {
        $PSNativeCommandUseErrorActionPreference = $false
        & $agentSourceExe --check-session-guard | Out-Host
        $LASTEXITCODE
    }
    if ($sessionGuard -eq 3) {
        if (-not $AllowSessionInterruption) {
            throw 'A paid gaming session is active or paused on this PC. The installer did not stop the service or the Lock Screen and changed nothing. End the session (or let it expire), then run the installer again. An administrator who accepts that the customer is cut off can pass -AllowSessionInterruption.'
        }
        Write-Warning 'A paid gaming session is active or paused on this PC; continuing because -AllowSessionInterruption was passed.'
    } elseif ($sessionGuard -eq 4) {
        if (-not $AllowSessionInterruption) {
            throw 'The Agent session record is missing or unreadable, so a paid session cannot be ruled out. Existing installation was left in place. Check the session in Admin before retrying; an administrator authorizing interruption for repair can pass -AllowSessionInterruption.'
        }
        Write-Warning 'The Agent session record is missing or unreadable; continuing because -AllowSessionInterruption was passed.'
    } elseif ($sessionGuard -ne 0) {
        throw "Session guard failed with exit code $sessionGuard. Existing installation was left in place."
    }
}

# 2. Create target directories and copy binaries
New-Item -ItemType Directory -Path $agentInstallDir -Force | Out-Null
New-Item -ItemType Directory -Path $lockInstallDir -Force | Out-Null
New-Item -ItemType Directory -Path $dataDir -Force | Out-Null
foreach ($directory in @($baseInstallDir, $agentInstallDir, $lockInstallDir, $dataDir)) {
    if ((Get-Item -LiteralPath $directory -Force).Attributes -band [IO.FileAttributes]::ReparsePoint) {
        throw "GamingCafe installation and data directories must be local directories."
    }
}
$previousAgentAcl = Get-Acl -LiteralPath $agentInstallDir
$previousLockAcl = Get-Acl -LiteralPath $lockInstallDir
$installAclsChanged = $false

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

if ($preserveEnforcement) {
    # Never erase an existing enforcement or recovery marker during an upgrade.
    & $agentSourceExe --check-maintenance-storage
    if ($LASTEXITCODE -ne 0) {
        throw 'Protected maintenance storage failed verification. The installer did not stop the existing service or Lock Screen; resolve the reported ownership or access issue before upgrading.'
    }
} else {
    & $agentSourceExe --stage-lockscreen
    if ($LASTEXITCODE -ne 0) { throw 'Could not prepare staged Lock Screen installation.' }
}

$backupDir = $null
$backupComplete = $false
$binariesTouched = $false
$startupChanged = $false
$introducedFiles = [System.Collections.Generic.List[object]]::new()
$wasRunning = $false
$previousStartType = $null
$previousDelayedStart = $false
$previousServicePath = $null
$servicePathChanged = $false
$serviceCreated = $false
$configurationTouched = $false
$configOriginallyPresent = Test-Path -LiteralPath $configPath -PathType Leaf
if (Test-Path -LiteralPath $configPath) {
    $configItem = Get-Item -LiteralPath $configPath -Force
    if ($configItem.PSIsContainer -or ($configItem.Attributes -band [IO.FileAttributes]::ReparsePoint)) {
        throw 'The existing client configuration is not a regular file.'
    }
}
if ($configOriginallyPresent -and $ForceOverwriteConfig) {
    # Reject malformed configuration before disabling or stopping the running
    # service. Re-read after the service stops so its last changes are retained.
    try {
        Update-ClientEndpointConfiguration -ExistingJson (Get-Content -LiteralPath $configPath -Raw) `
            -HostName $ServerHost -Port $ServerPort -Https ([bool]$UseHttps) | Out-Null
    } catch {
        throw "Existing client configuration could not be safely updated; the running service was not stopped. $($_.Exception.Message)"
    }
}
$firewallCreatedName = $null
if ($svc) {
    $svc.Refresh()
    $wasRunning = $svc.Status -eq 'Running'
    $previousStartType = $svc.StartType.ToString()
    if ($previousStartType -notin @('Automatic', 'Manual', 'Disabled')) {
        throw "The existing service startup type '$previousStartType' cannot be safely restored."
    }
    $previousServicePath = (Get-CimInstance -ClassName Win32_Service -Filter "Name='$serviceName'").PathName
    if ([string]::IsNullOrWhiteSpace($previousServicePath)) { throw 'The existing service path could not be backed up.' }
    if ($previousStartType -eq 'Automatic') {
        $delayed = Get-ItemProperty -LiteralPath "HKLM:\SYSTEM\CurrentControlSet\Services\$serviceName" -Name DelayedAutoStart -ErrorAction SilentlyContinue
        $previousDelayedStart = $null -ne $delayed -and $delayed.DelayedAutoStart -eq 1
    }
}
try {
    # Stop the old installation only after staging/preflight succeeds.
    if ($svc) {
        Set-Service -Name $serviceName -StartupType Disabled
        $startupChanged = $true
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

    if ((Test-Path $agentInstallDir) -or (Test-Path $lockInstallDir)) {
        $backupRoot = Join-Path $baseInstallDir 'Backup'
        New-Item -ItemType Directory -Path $backupRoot -Force | Out-Null
        if ((Get-Item -LiteralPath $backupRoot -Force).Attributes -band [IO.FileAttributes]::ReparsePoint) {
            throw 'The client backup directory must be a local directory.'
        }
        $backupDir = Join-Path $backupRoot ([Guid]::NewGuid().ToString('N'))
        New-Item -ItemType Directory -Path $backupDir | Out-Null
        & icacls.exe $backupDir /inheritance:r /grant:r "*S-1-5-18:(OI)(CI)F" "*S-1-5-32-544:(OI)(CI)F" | Out-Null
        if ($LASTEXITCODE -ne 0) { throw 'Could not protect the client rollback snapshot.' }
        if (Test-Path $agentInstallDir) { Copy-Item -LiteralPath $agentInstallDir -Destination (Join-Path $backupDir "Agent") -Recurse -Force }
        if (Test-Path $lockInstallDir) { Copy-Item -LiteralPath $lockInstallDir -Destination (Join-Path $backupDir "LockScreen") -Recurse -Force }
        if ($configOriginallyPresent) { Copy-Item -LiteralPath $configPath -Destination (Join-Path $backupDir 'agent_config.before-install.json') }
        $backupComplete = $true
        Write-Host "[OK] Backed up existing client binaries to $backupDir (identity.bin and agent_config.json preserved)." -ForegroundColor Cyan
    }

    Get-ChildItem -Path $agentSourceDir -File | ForEach-Object {
        $target = Join-Path $agentInstallDir $_.Name
        if (-not (Test-Path -LiteralPath $target)) { $introducedFiles.Add([pscustomobject]@{ Component = 'Agent'; Path = $target }) }
        $binariesTouched = $true
        Copy-Item -LiteralPath $_.FullName -Destination $target -Force
    }
    Get-ChildItem -Path $lockSourceDir -File | ForEach-Object {
        $target = Join-Path $lockInstallDir $_.Name
        if (-not (Test-Path -LiteralPath $target)) { $introducedFiles.Add([pscustomobject]@{ Component = 'LockScreen'; Path = $target }) }
        $binariesTouched = $true
        Copy-Item -LiteralPath $_.FullName -Destination $target -Force
    }
    Write-Host "[OK] Deployed Agent to $agentInstallDir and LockScreen to $lockInstallDir" -ForegroundColor Green

# 3. Write agent_config.json
$endpointChange = Get-ClientEndpointChange -ExistingJson $(if ($configOriginallyPresent) { Get-Content -LiteralPath $configPath -Raw } else { $null }) -HostName $ServerHost -Port $ServerPort
$pendingEndpointMigration = $false
if ($endpointChange.Registered -and $endpointChange.Changed) {
    # Writing the new host into the configuration of a registered PC makes the Agent refuse it (the identity binds the server).
    if ($MigrateEndpoint) {
        $pendingEndpointMigration = $true
        Write-Host "Endpoint change requested: $($endpointChange.OldHost):$($endpointChange.OldPort) -> ${ServerHost}:${ServerPort}. It is applied with --set-endpoint after the deployment is verified." -ForegroundColor Cyan
    } else {
        Write-Warning "This registered PC is configured for $($endpointChange.OldHost):$($endpointChange.OldPort), not ${ServerHost}:${ServerPort}. The existing endpoint was kept; rerun with -MigrateEndpoint to move it (device identity and approval are preserved)."
    }
}
if ($endpointChange.Registered -and $endpointChange.Changed) {
    Write-Host "[SKIP] Existing $configPath kept; a registered PC changes endpoint only through --set-endpoint." -ForegroundColor Yellow
} elseif ((Test-Path $configPath) -and -not $ForceOverwriteConfig) {
    Write-Host "[SKIP] Existing $configPath preserved. Use -ForceOverwriteConfig to overwrite." -ForegroundColor Yellow
} else {
    $scheme = if ($UseHttps) { "https" } else { "http" }
    if ($configOriginallyPresent) {
        # A forced endpoint change must not reset device identity or unrelated settings.
        $newConfig = Update-ClientEndpointConfiguration -ExistingJson (Get-Content -LiteralPath $configPath -Raw) `
            -HostName $ServerHost -Port $ServerPort -Https ([bool]$UseHttps)
    } else {
        $cfgObj = [ordered]@{
            ServerHost = $ServerHost
            ServerPort = $ServerPort
            UseHttps = [bool]$UseHttps
            HeartbeatIntervalSeconds = 5
            MaintenanceTimeoutMinutes = 30
            TokenRefreshMarginSeconds = 180
            BackendDeviceId = $null
        }
        $newConfig = $cfgObj | ConvertTo-Json -Depth 4
    }
    $configurationTouched = $true
    $newConfig | Set-Content -LiteralPath $configPath -Encoding UTF8
    Write-Host "[OK] Wrote $configPath -> ${scheme}://${ServerHost}:${ServerPort}" -ForegroundColor Green
}

# 3b. Pin the signers whose client updates this PC accepts (public certificate hashes only; existing pins are kept)
$signerPins = @($TrustedUpdateSignerSha256 | ForEach-Object { ([string]$_).Trim().Replace(':', '').Replace(' ', '').ToUpperInvariant() } | Where-Object { $_ })
foreach ($pin in $signerPins) {
    if ($pin -notmatch '^[0-9A-F]{64}$') { throw "TrustedUpdateSignerSha256 must contain SHA-256 certificate hashes (64 hexadecimal characters). Rejected: '$pin'." }
}
if ($signerPins.Count -gt 0) {
    $configJson = Get-Content -LiteralPath $configPath -Raw | ConvertFrom-Json -ErrorAction Stop
    $current = @()
    if ($configJson.PSObject.Properties['TrustedUpdateSignerSha256']) { $current = @($configJson.TrustedUpdateSignerSha256 | Where-Object { $_ }) }
    $merged = @($current + $signerPins | ForEach-Object { ([string]$_).ToUpperInvariant() } | Select-Object -Unique)
    if ($configJson.PSObject.Properties['TrustedUpdateSignerSha256']) { $configJson.TrustedUpdateSignerSha256 = $merged }
    else { $configJson | Add-Member -NotePropertyName TrustedUpdateSignerSha256 -NotePropertyValue $merged }
    $configurationTouched = $true
    ($configJson | ConvertTo-Json -Depth 6) | Set-Content -LiteralPath $configPath -Encoding UTF8
    Write-Host "[OK] Remote updates are accepted only from $($merged.Count) pinned signer(s)." -ForegroundColor Green
}

# 4. Harden directory ACLs (Users: ReadAndExecute on LockScreen, no Write; Admins/SYSTEM: FullControl)
$installAclsChanged = $true
& icacls.exe $agentInstallDir /inheritance:r /grant:r "*S-1-5-18:(OI)(CI)F" "*S-1-5-32-544:(OI)(CI)F" | Out-Null
if ($LASTEXITCODE -ne 0) { throw "Could not secure $agentInstallDir." }
& icacls.exe $lockInstallDir /inheritance:r /grant:r "*S-1-5-18:(OI)(CI)F" "*S-1-5-32-544:(OI)(CI)F" "*S-1-5-32-545:(OI)(CI)RX" | Out-Null
if ($LASTEXITCODE -ne 0) { throw "Could not secure $lockInstallDir." }
Write-Host "[OK] Applied restrictive NTFS ACLs on install and data directories." -ForegroundColor Green

# 5. Create/update Windows Service with automatic failure recovery
if (-not $svc) {
    & sc.exe create $serviceName binPath= "`"$targetAgentExe`"" start= demand DisplayName= "Gaming Cafe Client Agent" | Out-Null
    if ($LASTEXITCODE -eq 0) { $serviceCreated = $true }
} else {
    $servicePathChanged = $true
    & sc.exe config $serviceName binPath= "`"$targetAgentExe`"" start= demand | Out-Null
}
if ($LASTEXITCODE -ne 0) { throw "Could not configure Windows service '$serviceName'." }
# Applied on every install, not only the first one: an upgrade of a service created by an older installer (or edited by
# hand) must end with the same crash recovery, or one crash would leave the desktop open until the next restart.
& sc.exe failure $serviceName reset= 86400 actions= restart/5000/restart/10000/restart/30000 | Out-Null
if ($LASTEXITCODE -ne 0) { throw "Could not configure service recovery for '$serviceName'." }
& sc.exe failureflag $serviceName 1 | Out-Null
if ($LASTEXITCODE -ne 0) { throw "Could not enable service recovery for '$serviceName'." }

# 6. Outbound-only firewall rule (0 inbound ports on gaming PC)
$fwName = "Gaming Cafe Client Agent (Outbound)"
$fwExisting = @(Get-NetFirewallRule -DisplayName $fwName -ErrorAction SilentlyContinue)
$hasTargetRule = $false
foreach ($rule in $fwExisting) {
    $filter = Get-NetFirewallApplicationFilter -AssociatedNetFirewallRule $rule
    if ($rule.Direction -eq 'Outbound' -and $rule.Action -eq 'Allow' -and $rule.Enabled -eq 'True' -and
        $filter.Program -ieq $targetAgentExe) { $hasTargetRule = $true; break }
}
if (-not $hasTargetRule) {
    $firewallCreatedName = "GamingCafeClientAgent-$([Guid]::NewGuid().ToString('N'))"
    New-NetFirewallRule -Name $firewallCreatedName -DisplayName $fwName -Direction Outbound -Action Allow -Program $targetAgentExe -Profile @("Domain", "Private") -Enabled True | Out-Null
}

# 7. Make the Agent persistent before its first start.  A reboot between an
# on-demand service start and a later StartType change previously left an
# installed station without automatic companion supervision.
Set-Service -Name $serviceName -StartupType Automatic
# Set-Service leaves a delayed-start flag from an earlier configuration in place; protection must begin at boot.
& sc.exe config $serviceName start= auto | Out-Null
if ($LASTEXITCODE -ne 0) { throw "Could not set automatic (non-delayed) startup for '$serviceName'." }
Start-Service -Name $serviceName
$service = Get-Service -Name $serviceName
$service.WaitForStatus('Running', [TimeSpan]::FromSeconds(15))
Start-Sleep -Seconds 6
$service.Refresh()
if ($service.Status -ne 'Running') {
    & sc.exe queryex $serviceName
    throw "Service '$serviceName' did not stay running. Check the Application event log and ProgramData GamingCafe logs."
}
if ($identityCheck -eq 2) {
    Write-Warning "Service is running in RE_ENROLLMENT_REQUIRED. Preserve the stored identity and complete supervised administrator recovery."
} else {
    Write-Host "[OK] Service '$serviceName' started and remained running during the startup check." -ForegroundColor Green
}
if ($preserveEnforcement) {
    Write-Host 'Existing Lock Screen enforcement and recovery markers were preserved.'
}

# 8. A running service is not a finished installation. Check what a Windows restart and a crash depend on, that the device
# identity survived, and report the kiosk protection exactly as the Agent evaluates it. A failed check is treated like any
# other deployment failure above: it rolls the deployment back.
$serviceKey = "HKLM:\SYSTEM\CurrentControlSet\Services\$serviceName"
$failureActionsValue = Get-ItemProperty -LiteralPath $serviceKey -Name FailureActions -ErrorAction SilentlyContinue
$nonCrashValue = Get-ItemProperty -LiteralPath $serviceKey -Name FailureActionsOnNonCrashFailures -ErrorAction SilentlyContinue
$delayedValue = Get-ItemProperty -LiteralPath $serviceKey -Name DelayedAutoStart -ErrorAction SilentlyContinue
$failureActionBytes = $null
if ($failureActionsValue) { $failureActionBytes = [byte[]]$failureActionsValue.FailureActions }
$identityAfter = & {
    $PSNativeCommandUseErrorActionPreference = $false
    & $targetAgentExe --check-identity | Out-Null
    $LASTEXITCODE
}
$protectionReport = & {
    $ErrorActionPreference = 'Continue'
    $reportText = & $targetAgentExe --protection-state 2>$null
    if ($LASTEXITCODE -eq 0) { ConvertFrom-ClientProtectionReport -Output ($reportText -join "`n") } else { $null }
}
$service.Refresh()
$versionMismatches = @()
if ((Get-ClientComponentVersion -Path $targetAgentExe) -ne $sourceAgentVersion) { $versionMismatches += "Agent ($(Get-ClientComponentVersion -Path $targetAgentExe))" }
if ((Get-ClientComponentVersion -Path (Join-Path $lockInstallDir 'GamingCafe.LockScreen.dll')) -ne $sourceLockVersion) {
    $versionMismatches += "Lock Screen ($(Get-ClientComponentVersion -Path (Join-Path $lockInstallDir 'GamingCafe.LockScreen.dll')))"
}
$payloadMismatches = @(Get-ClientPayloadMismatches -SourceDirectory $agentSourceDir -TargetDirectory $agentInstallDir -Component 'Agent') +
    @(Get-ClientPayloadMismatches -SourceDirectory $lockSourceDir -TargetDirectory $lockInstallDir -Component 'LockScreen')
if ($payloadMismatches.Count -eq 0) { Write-Host "[OK] Installed Agent and Lock Screen files match the package (SHA-256)." -ForegroundColor Green }
$verification = Get-ClientInstallVerification `
    -VersionMismatches $versionMismatches `
    -PayloadMismatches $payloadMismatches `
    -ServiceRunning ($service.Status -eq 'Running') `
    -ServiceStartType $service.StartType.ToString() `
    -DelayedAutoStart ($null -ne $delayedValue -and $delayedValue.DelayedAutoStart -eq 1) `
    -FailureActionsConfigured (Test-ClientFailureActions -FailureActions $failureActionBytes) `
    -NonCrashFailureRecovery ($null -ne $nonCrashValue -and $nonCrashValue.FailureActionsOnNonCrashFailures -eq 1) `
    -AgentBinaryPresent (Test-Path -LiteralPath $targetAgentExe -PathType Leaf) `
    -LockScreenBinaryPresent (Test-Path -LiteralPath (Join-Path $lockInstallDir 'GamingCafe.LockScreen.exe') -PathType Leaf) `
    -IdentityExpected ($identityCheck -ne 3) `
    -IdentityPresent ($identityAfter -ne 3) `
    -Protection $protectionReport
if (-not $verification.Deployed) {
    throw "The deployment did not pass verification: $($verification.Problems -join '; ')."
}
Write-Host "[OK] Deployment verified ($installMode to $sourceAgentVersion): automatic start at boot, crash recovery (restart after 5, 10 and 30 seconds), Agent and Lock Screen $sourceAgentVersion installed." -ForegroundColor Green

if ($pendingEndpointMigration) {
    # The Agent verifies the new endpoint over HTTPS with normal certificate validation before changing anything.
    $migrationExit = & {
        $ErrorActionPreference = 'Continue'
        & $targetAgentExe --set-endpoint "https://${ServerHost}:${ServerPort}" | Out-Host
        $LASTEXITCODE
    }
    if ($migrationExit -eq 0) {
        Restart-Service -Name $serviceName
        (Get-Service -Name $serviceName).WaitForStatus('Running', [TimeSpan]::FromSeconds(30))
        Write-Host "ENDPOINT-MIGRATION: OK https://${ServerHost}:${ServerPort}" -ForegroundColor Green
    } else {
        $reason = switch ($migrationExit) { 4 { 'the new server certificate is not trusted on this PC' } 5 { 'the new server could not be reached' } 3 { 'the PC is not registered' } default { "exit code $migrationExit" } }
        Write-Warning "ENDPOINT-MIGRATION: FAILED ($reason). The PC still uses $($endpointChange.OldHost):$($endpointChange.OldPort); the installation itself is complete."
    }
}

if ($ProvisionMaintenanceCredential -and $null -ne $protectionReport -and -not $protectionReport.CredentialReadable) {
    # Same step as the wizard: a masked, interactive prompt in the installed Agent. Nothing is echoed or logged.
    Write-Host 'Set the offline maintenance (recovery) password now (16-128 characters; keep it in the authorized vault).' -ForegroundColor Cyan
    & $targetAgentExe --provision-maintenance
    if ($LASTEXITCODE -ne 0) { Write-Warning 'The maintenance password was not saved. Run GamingCafe.ClientAgent.exe --provision-maintenance from an elevated console.' }
    $protectionReport = & {
        $ErrorActionPreference = 'Continue'
        $reportText = & $targetAgentExe --protection-state 2>$null
        if ($LASTEXITCODE -eq 0) { ConvertFrom-ClientProtectionReport -Output ($reportText -join "`n") } else { $null }
    }
}
if ($null -ne $protectionReport -and -not $protectionReport.Enforced -and $protectionReport.CredentialReadable) {
    # With a credential provisioned the service keeps the Lock Screen running for recovery verification; ask it to start now.
    & $targetAgentExe --launch-staged-lockscreen | Out-Null
    if ($LASTEXITCODE -eq 0) { Write-Host '[OK] The service was asked to start the Lock Screen in the signed-in console session for recovery verification.' -ForegroundColor Green }
}

switch ($verification.ProtectionState) {
    'Active' { Write-Host "[OK] Kiosk protection: $($verification.ProtectionText)" -ForegroundColor Green }
    'StagedOff' {
        if ($null -ne $protectionReport -and $protectionReport.CredentialReadable) {
            Write-Warning "Kiosk protection: $($verification.ProtectionText) NEXT: on the Lock Screen use Admin Recovery, unlock with the maintenance password, click Close & Relock, then run GamingCafe.ClientAgent.exe --enable-lockscreen (or use the setup wizard's Activate button)."
        } else {
            Write-Warning "Kiosk protection: $($verification.ProtectionText) NEXT: provision the maintenance password (rerun with -ProvisionMaintenanceCredential, or GamingCafe.ClientAgent.exe --provision-maintenance). Until then the Lock Screen and session timer are not started on this PC."
        }
    }
    default { Write-Warning "Kiosk protection: $($verification.ProtectionText)" }
}
Write-Host 'Not verified by this installer: the Lock Screen overlay on the interactive desktop and its recovery after a crash or a Windows restart. Confirm both on the PC itself (two-PC acceptance checklist).'
Complete-ClientInstallLog -TranscriptPath $transcriptPath -DataDirectory $dataDir
}
catch {
    $installationError = $_
    Write-Warning "Client deployment failed: $($installationError.Exception.Message). Attempting recovery."
    try {
        Recover-ClientAfterDeploymentFailure -StopNewService {
            if (-not ($binariesTouched -or $serviceCreated -or $servicePathChanged)) { return }
            $current = Get-Service -Name $serviceName -ErrorAction SilentlyContinue
            if ($current -and $current.Status -ne 'Stopped') {
                Stop-Service -Name $serviceName -Force
                $current.WaitForStatus('Stopped', [TimeSpan]::FromSeconds(15))
            }
            Get-Process -Name 'GamingCafe.LockScreen' -ErrorAction SilentlyContinue | ForEach-Object {
                Stop-Process -InputObject $_ -Force
                if (-not $_.WaitForExit(15000)) { throw 'Lock Screen process did not exit for recovery.' }
            }
        } -RestoreConfig {
            if ($configurationTouched) {
                if (-not $backupComplete) { throw 'No configuration snapshot is available for recovery.' }
                Restore-ClientConfigurationSnapshot -ConfigPath $configPath -BackupDirectory $backupDir -OriginallyPresent $configOriginallyPresent
            }
        } -RestoreServiceConfiguration {
            if ($serviceCreated) {
                & sc.exe delete $serviceName | Out-Null
                if ($LASTEXITCODE -ne 0) { throw 'Could not remove the newly created service during recovery.' }
            } elseif ($servicePathChanged) {
                & sc.exe config $serviceName binPath= $previousServicePath | Out-Null
                if ($LASTEXITCODE -ne 0) { throw 'Could not restore the previous service path.' }
            }
        } -RestoreFilesAndStartup {
            Recover-ClientBeforeCopyCommit -BinariesTouched $binariesTouched -BackupComplete $backupComplete `
                -BackupDirectory $backupDir -AgentDirectory $agentInstallDir -LockDirectory $lockInstallDir `
                -IntroducedFiles $introducedFiles.ToArray() -StartupChanged $startupChanged -WasRunning $wasRunning `
                -RestoreAfterFiles {
                    if ($installAclsChanged) {
                        Set-Acl -LiteralPath $agentInstallDir -AclObject $previousAgentAcl
                        Set-Acl -LiteralPath $lockInstallDir -AclObject $previousLockAcl
                    }
                } `
                -RestoreStartup {
                    $recoveryStartType = if ($wasRunning -and $previousStartType -eq 'Disabled') { 'Manual' } else { $previousStartType }
                    Set-Service -Name $serviceName -StartupType $recoveryStartType
                    if ($previousDelayedStart) {
                        & sc.exe config $serviceName start= delayed-auto | Out-Null
                        if ($LASTEXITCODE -ne 0) { throw 'Could not restore delayed automatic service startup.' }
                    }
                } `
                -RestartService {
                    Start-Service -Name $serviceName
                    (Get-Service -Name $serviceName).WaitForStatus('Running', [TimeSpan]::FromSeconds(15))
                    if ($previousStartType -eq 'Disabled') { Set-Service -Name $serviceName -StartupType Disabled }
                }
        } -RestoreFirewall {
            if ($firewallCreatedName) {
                $rule = Get-NetFirewallRule -Name $firewallCreatedName -ErrorAction SilentlyContinue
                if ($rule) { $rule | Remove-NetFirewallRule | Out-Null }
            }
        }
        Write-Warning 'Recovery restored the prior deployment where possible. Verify Lock Screen and recovery before continuing.'
    }
    catch {
        Write-Error "Automatic recovery did not complete: $($_.Exception.Message). Keep the PC supervised and use authorized recovery. Original error: $($installationError.Exception.Message)" -ErrorAction Continue
    }
    Complete-ClientInstallLog -TranscriptPath $transcriptPath -DataDirectory $dataDir
    throw $installationError
}
