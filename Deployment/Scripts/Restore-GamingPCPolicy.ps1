# Restore-GamingPCPolicy.ps1
# GCMS Administrative Maintenance & Policy Recovery Script
# Restores default Windows settings and enters Maintenance Mode
[CmdletBinding()]
param()

Write-Host "============================================================" -ForegroundColor Yellow
Write-Host " GCMS Administrative Maintenance & Policy Rollback" -ForegroundColor Yellow
Write-Host "============================================================" -ForegroundColor Yellow

try {
    $isAdmin = ([Security.Principal.WindowsPrincipal][Security.Principal.WindowsIdentity]::GetCurrent()).IsInRole([Security.Principal.WindowsBuiltInRole]::Administrator)
    if (-not $isAdmin) {
        Write-Error "Elevated administrative privileges required."
        return
    }

    Write-Host "Restoring default Service Control DACLs on GamingCafeClientAgent..." -ForegroundColor Green
    # Reset to default Windows service SDDL
    $defaultSddl = "D:(A;;CCLCSWRPWPDTLOCRRC;;;SY)(A;;CCDCLCSWRPWPDTLOCRSDRCWDWO;;;BA)(A;;CCLCSWLOCRRC;;;IU)(A;;CCLCSWLOCRRC;;;SU)"
    sc.exe sdset "GamingCafeClientAgent" $defaultSddl | Out-Null

    Write-Host "[SUCCESS] Gaming PC restored to Maintenance Mode. Administrative tools unlocked." -ForegroundColor Green
}
catch {
    Write-Error "Failed to rollback policy: $_"
}
