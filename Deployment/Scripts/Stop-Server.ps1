# Stop-Server.ps1 - Stops GamingCafe-RC1 Server
[CmdletBinding()]
param([string]$ServiceName = "GamingCafeServer")

$service = Get-Service -Name $ServiceName -ErrorAction SilentlyContinue
if ($service) {
    if ($service.Status -ne 'Stopped') {
        Stop-Service -Name $ServiceName -ErrorAction Stop
        $service.WaitForStatus([System.ServiceProcess.ServiceControllerStatus]::Stopped, [TimeSpan]::FromSeconds(30))
        Write-Host "[OK] Stopped Windows service '$ServiceName'." -ForegroundColor Green
    } else {
        Write-Host "Windows service '$ServiceName' is already stopped." -ForegroundColor Yellow
    }
    exit 0
}

$procs = Get-Process -Name "GamingCafe.Api" -ErrorAction SilentlyContinue
if (-not $procs) {
    Write-Host "GamingCafe.Api is not currently running." -ForegroundColor Yellow
    exit 0
}

foreach ($p in $procs) {
    Stop-Process -Id $p.Id -Force
    Write-Host "[OK] Stopped GamingCafe.Api (PID: $($p.Id))." -ForegroundColor Green
}
