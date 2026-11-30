# Stop-Server.ps1 - Stops GamingCafe-RC1 Server
[CmdletBinding()]
param()

$procs = Get-Process -Name "GamingCafe.Api" -ErrorAction SilentlyContinue
if (-not $procs) {
    Write-Host "GamingCafe.Api is not currently running." -ForegroundColor Yellow
    exit 0
}

foreach ($p in $procs) {
    Stop-Process -Id $p.Id -Force
    Write-Host "[OK] Stopped GamingCafe.Api (PID: $($p.Id))." -ForegroundColor Green
}
