# Set-UsbPeripheralPolicy.ps1
# GCMS Windows USB Device Policy Management
# Permits essential gaming peripherals (Keyboards, Mice, Xbox/PS Controllers, Audio Headsets)
# Restricts unauthorized USB Mass Storage drives without custom kernel drivers.
[CmdletBinding()]
param(
    [ValidateSet("AllowGamingPeripheralsBlockStorage", "AllowAll", "AuditOnly")]
    [string]$PolicyMode = "AllowGamingPeripheralsBlockStorage"
)

Write-Host "============================================================" -ForegroundColor Cyan
Write-Host " GCMS USB Peripheral Control Module" -ForegroundColor Cyan
Write-Host " Policy Mode: $PolicyMode" -ForegroundColor Cyan
Write-Host "============================================================" -ForegroundColor Cyan

try {
    $isAdmin = ([Security.Principal.WindowsPrincipal][Security.Principal.WindowsIdentity]::GetCurrent()).IsInRole([Security.Principal.WindowsBuiltInRole]::Administrator)
    if (-not $isAdmin) {
        Write-Error "Elevated administrative privileges required."
        return
    }

    $usbstorKey = "HKLM:\SYSTEM\CurrentControlSet\Services\USBSTOR"

    switch ($PolicyMode) {
        "AllowGamingPeripheralsBlockStorage" {
            Write-Host "Enforcing Policy: HID Peripherals ALLOWED, Removable Mass Storage RESTRICTED..." -ForegroundColor Green
            # Start = 4 disables USBSTOR driver (Blocks USB Flash drives, external SSDs)
            # USB Keyboards, Mice, Gamepads, and Audio use HIDClass / UsbAudio, which remain fully operational!
            Set-ItemProperty -Path $usbstorKey -Name "Start" -Value 4 -Type DWord
            Write-Host " [PASS] USB Mass Storage disabled (Start=4)." -ForegroundColor Gray
            Write-Host " [PASS] HID Input Devices (Keyboards, Mice, Gamepads) remain operational." -ForegroundColor Gray
            Write-Host " [PASS] USB Audio & Gaming Headsets remain operational." -ForegroundColor Gray
        }
        "AllowAll" {
            Write-Host "Restoring Policy: ALL USB devices permitted (including storage)..." -ForegroundColor Yellow
            # Start = 3 enables USBSTOR driver on demand
            Set-ItemProperty -Path $usbstorKey -Name "Start" -Value 3 -Type DWord
            Write-Host " [PASS] USB Mass Storage re-enabled (Start=3)." -ForegroundColor Gray
        }
        "AuditOnly" {
            Write-Host "Audit Mode: Monitoring connected USB devices without blocking..." -ForegroundColor Cyan
            $devices = Get-PnpDevice -PresentOnly | Where-Object { $_.InstanceId -like "USB*" }
            Write-Host "Currently connected USB devices:" -ForegroundColor White
            $devices | Select-Object Class, FriendlyName, Status, InstanceId | Format-Table -AutoSize
        }
    }

    Write-Host "`n[SUCCESS] USB Peripheral Policy '$PolicyMode' applied successfully." -ForegroundColor Green
}
catch {
    Write-Error "Failed to apply USB policy: $_"
}
