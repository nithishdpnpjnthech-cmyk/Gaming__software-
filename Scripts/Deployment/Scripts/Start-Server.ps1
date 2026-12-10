# Start-Server.ps1 - Starts GamingCafe-RC1 Server
[CmdletBinding()]
param(
    [switch]$Foreground,
    [string]$ServiceName = "GamingCafeServer"
)

$ErrorActionPreference = "Stop"
$serverDir = Split-Path -Parent $PSScriptRoot
$serverExe = Join-Path $serverDir "GamingCafe.Api.exe"
$configPath = Join-Path $serverDir "appsettings.json"

if (-not (Test-Path $serverExe)) {
    Write-Error "Server binary not found: $serverExe"
    exit 1
}
if (-not (Test-Path $configPath)) {
    Write-Error "Configuration missing: $configPath. Run Scripts\Install-Server.ps1 first."
    exit 1
}

$rawCfg = Get-Content $configPath -Raw
if ($rawCfg -match "\{\{.*\}\}" -or $rawCfg -match "ReplaceInProduction") {
    Write-Error "appsettings.json still contains template placeholders. Re-run Install-Server.ps1 -ForceOverwriteConfig."
    exit 1
}

$service = Get-Service -Name $ServiceName -ErrorAction SilentlyContinue
if ($service -and -not $Foreground) {
    if ($service.Status -ne 'Running') {
        Start-Service -Name $ServiceName
        $service.WaitForStatus([System.ServiceProcess.ServiceControllerStatus]::Running, [TimeSpan]::FromSeconds(30))
    }
    Write-Host "[OK] Windows service '$ServiceName' is running." -ForegroundColor Green
    exit 0
}

$existing = Get-Process -Name "GamingCafe.Api" -ErrorAction SilentlyContinue
if ($existing) {
    Write-Host "GamingCafe.Api is already running (PID: $($existing.Id))." -ForegroundColor Yellow
    exit 0
}

if ($Foreground) {
    Push-Location $serverDir
    try { & $serverExe; $code = $LASTEXITCODE } finally { Pop-Location }
    exit $code
} else {
    $proc = Start-Process -FilePath $serverExe -WorkingDirectory $serverDir -WindowStyle Hidden -PassThru
    if ($proc.WaitForExit(2000)) {
        Write-Error "The backend exited during startup. Run Start-Server.ps1 -Foreground to read the failure."
        exit 1
    }
    Write-Host "[OK] GamingCafe.Api started (PID: $($proc.Id))." -ForegroundColor Green
    Write-Host "Check /api/health over HTTPS using the DNS name on the configured server certificate."
}
