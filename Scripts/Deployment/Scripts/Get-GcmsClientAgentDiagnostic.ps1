[CmdletBinding()]
param(
    [string]$ExpectedRelease = 'GamingCafe-Production-20261209-111621'
)

Set-StrictMode -Version Latest
$ErrorActionPreference = 'Stop'

function Get-SafeFileInfo {
    param([Parameter(Mandatory = $true)][string]$Path)

    if (-not (Test-Path -LiteralPath $Path -PathType Leaf)) {
        return [pscustomobject]@{ Path = $Path; Present = $false; Version = $null; LastWriteUtc = $null; Sha256 = $null }
    }

    $item = Get-Item -LiteralPath $Path -Force
    $version = $null
    try { $version = [System.Diagnostics.FileVersionInfo]::GetVersionInfo($Path).ProductVersion } catch { }
    $hash = $null
    try { $hash = (Get-FileHash -Algorithm SHA256 -LiteralPath $Path).Hash } catch { }
    return [pscustomobject]@{
        Path = $item.FullName
        Present = $true
        Version = $version
        LastWriteUtc = $item.LastWriteTimeUtc.ToString('o')
        Sha256 = $hash
    }
}

function Get-MarkerState {
    param([Parameter(Mandatory = $true)][string]$Path)

    if (-not (Test-Path -LiteralPath $Path -PathType Leaf)) {
        return [pscustomobject]@{ Path = $Path; Present = $false; LastWriteUtc = $null }
    }
    $item = Get-Item -LiteralPath $Path -Force
    return [pscustomobject]@{ Path = $item.FullName; Present = $true; LastWriteUtc = $item.LastWriteTimeUtc.ToString('o') }
}

function Get-RedactedLogLine {
    param([string]$Line)

    if ($null -eq $Line) { return $null }
    $Line = $Line -replace '(?i)(bearer\s+)[^\s,;]+', '$1[REDACTED]'
    $Line = $Line -replace '(?i)(password|token|secret)\s*[=:]\s*[^\s,;]+', '$1=[REDACTED]'
    return $Line
}

$programDataRoot = Join-Path $env:ProgramData 'GamingCafe'
$programFilesRoot = Join-Path $env:ProgramFiles 'GamingCafe'
$agentPath = Join-Path $programFilesRoot 'Agent\GamingCafe.ClientAgent.exe'
$lockScreenPath = Join-Path $programFilesRoot 'LockScreen\GamingCafe.LockScreen.exe'
$configurationPath = Join-Path $programDataRoot 'agent_config.json'
$maintenanceRoot = Join-Path $programDataRoot 'maintenance'
$identityPath = Join-Path $programDataRoot 'identity.bin'

$configuration = $null
$configurationError = $null
if (Test-Path -LiteralPath $configurationPath -PathType Leaf) {
    try {
        $rawConfig = Get-Content -LiteralPath $configurationPath -Raw | ConvertFrom-Json
        $configuration = [pscustomobject]@{
            ServerHost = $rawConfig.ServerHost
            ServerPort = $rawConfig.ServerPort
            UseHttps = $rawConfig.UseHttps
            BackendDeviceId = $rawConfig.BackendDeviceId
            HeartbeatIntervalSeconds = $rawConfig.HeartbeatIntervalSeconds
        }
    } catch {
        $configurationError = $_.Exception.Message
    }
}

$service = Get-CimInstance -ClassName Win32_Service -Filter "Name='GamingCafeClientAgent'" -ErrorAction SilentlyContinue
$serviceStatus = Get-Service -Name 'GamingCafeClientAgent' -ErrorAction SilentlyContinue
$lockScreenProcesses = @()
try {
    $lockScreenProcesses = @(Get-Process -Name 'GamingCafe.LockScreen' -ErrorAction SilentlyContinue | ForEach-Object {
        $processPath = $null
        try { $processPath = $_.MainModule.FileName } catch { }
        [pscustomobject]@{
            Id = $_.Id
            SessionId = $_.SessionId
            StartedUtc = $_.StartTime.ToUniversalTime().ToString('o')
            Path = $processPath
        }
    })
} catch { }

$interactiveSessions = @()
try { $interactiveSessions = @(query user 2>$null) } catch { }

$logMatches = @()
$logDirectory = Join-Path $programDataRoot 'logs'
try {
    $latestLog = Get-ChildItem -LiteralPath $logDirectory -Filter 'agent-*.log' -File -ErrorAction Stop |
        Sort-Object LastWriteTimeUtc -Descending | Select-Object -First 1
    if ($null -ne $latestLog) {
        $logMatches = @(Get-Content -LiteralPath $latestLog.FullName -Tail 250 |
            Where-Object { $_ -match 'LockScreen|Companion|IPC|COMMAND|RE_ENROLLMENT|maintenance|CreateProcessAsUser|WTSQueryUserToken' } |
            Select-Object -Last 80 | ForEach-Object { Get-RedactedLogLine $_ })
    }
} catch {
    $logMatches = @("Agent log unavailable: $($_.Exception.Message)")
}

$report = [pscustomobject]@{
    CollectedAtUtc = [DateTime]::UtcNow.ToString('o')
    ExpectedRelease = $ExpectedRelease
    ComputerName = $env:COMPUTERNAME
    NetworkIPv4 = @(
        Get-NetIPAddress -AddressFamily IPv4 -ErrorAction SilentlyContinue |
            Where-Object { $_.IPAddress -notlike '127.*' -and $_.PrefixOrigin -ne 'WellKnown' } |
            Select-Object -ExpandProperty IPAddress
    )
    InteractiveSessions = $interactiveSessions
    AgentService = [pscustomobject]@{
        Present = $null -ne $service
        State = if ($null -ne $serviceStatus) { $serviceStatus.Status.ToString() } else { $null }
        StartMode = if ($null -ne $service) { $service.StartMode } else { $null }
        ProcessId = if ($null -ne $service) { $service.ProcessId } else { $null }
        PathName = if ($null -ne $service) { $service.PathName } else { $null }
    }
    InstalledFiles = [pscustomobject]@{
        Agent = Get-SafeFileInfo -Path $agentPath
        LockScreen = Get-SafeFileInfo -Path $lockScreenPath
        Identity = Get-SafeFileInfo -Path $identityPath
    }
    Configuration = $configuration
    ConfigurationReadError = $configurationError
    ProtectionMarkers = [pscustomobject]@{
        Credential = Get-MarkerState -Path (Join-Path $maintenanceRoot 'credential.bin')
        RecoveryVerified = Get-MarkerState -Path (Join-Path $maintenanceRoot 'recovery-test.json')
        Enforcement = Get-MarkerState -Path (Join-Path $maintenanceRoot 'enforcement.json')
        SetupCompanion = Get-MarkerState -Path (Join-Path $maintenanceRoot 'setup-companion.json')
        StagedLaunch = Get-MarkerState -Path (Join-Path $maintenanceRoot 'staged-launch.json')
        Lease = Get-MarkerState -Path (Join-Path $maintenanceRoot 'lease.json')
    }
    LockScreenProcesses = $lockScreenProcesses
    RelevantAgentLogLines = $logMatches
}

# Read-only diagnostic output. It intentionally never prints identity.bin,
# certificate private material, passwords, JWTs, or maintenance credentials.
$report | ConvertTo-Json -Depth 7
