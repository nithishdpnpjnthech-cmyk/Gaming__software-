# Restore-GamingPCPolicy.ps1
# GCMS Administrative Maintenance & Policy Recovery Script
# Reverts what Apply-GamingPCPolicy.ps1 changed (service control DACL and the two UAC values) using the
# pre-GamingCafe state it recorded. It does NOT touch the LockScreen policies (Task Manager, Win+L, user
# switching); those are reverted with: Apply-LockScreenHardening.ps1 -Revert  (or -Revert -ForceRemove).
[CmdletBinding()]
param()

Set-StrictMode -Version Latest
$ErrorActionPreference = 'Stop'

Write-Host "============================================================" -ForegroundColor Yellow
Write-Host " GCMS Administrative Maintenance & Policy Rollback" -ForegroundColor Yellow
Write-Host "============================================================" -ForegroundColor Yellow

try {
    $isAdmin = ([Security.Principal.WindowsPrincipal][Security.Principal.WindowsIdentity]::GetCurrent()).IsInRole([Security.Principal.WindowsBuiltInRole]::Administrator)
    if (-not $isAdmin) {
        Write-Error "Elevated administrative privileges required."
        return
    }

    $systemPolicies = "HKLM:\SOFTWARE\Microsoft\Windows\CurrentVersion\Policies\System"
    $backupPath = Join-Path (Join-Path $env:ProgramData "GamingCafe") 'gaming-pc-policy-backup.json'
    $backup = $null
    if (Test-Path -LiteralPath $backupPath -PathType Leaf) {
        try {
            $backup = Get-Content -LiteralPath $backupPath -Raw | ConvertFrom-Json -ErrorAction Stop
            if ($backup.SchemaVersion -ne 1) { throw 'unsupported schema' }
        } catch {
            Write-Warning "The recorded pre-GamingCafe policy state cannot be used ($($_.Exception.Message)); UAC values will be left unchanged."
            $backup = $null
        }
    } else {
        Write-Warning "No recorded pre-GamingCafe policy state exists; UAC values will be left unchanged."
    }

    Write-Host "Restoring the service control DACL on GamingCafeClientAgent..." -ForegroundColor Green
    # Fall back to the default Windows service SDDL only when no earlier state was recorded.
    $defaultSddl = "D:(A;;CCLCSWRPWPDTLOCRRC;;;SY)(A;;CCDCLCSWRPWPDTLOCRSDRCWDWO;;;BA)(A;;CCLCSWLOCRRC;;;IU)(A;;CCLCSWLOCRRC;;;SU)"
    $sddl = if ($null -ne $backup -and $backup.ServiceSddl) { [string]$backup.ServiceSddl } else { $defaultSddl }
    sc.exe sdset "GamingCafeClientAgent" $sddl | Out-Null
    if ($LASTEXITCODE -ne 0) { throw "sc.exe sdset failed with exit code $LASTEXITCODE; the service DACL was not restored." }

    $uacRestored = $false
    if ($null -ne $backup -and $null -ne $backup.Uac) {
        foreach ($entry in $backup.Uac) {
            if ($entry.Name -notin @('ConsentPromptBehaviorAdmin', 'EnableLUA')) { throw 'The recorded policy state contains an unexpected registry value.' }
            if ([bool]$entry.Exists) {
                Set-ItemProperty -Path $systemPolicies -Name $entry.Name -Value ([int]$entry.Value) -Type DWord
            } else {
                Remove-ItemProperty -Path $systemPolicies -Name $entry.Name -ErrorAction SilentlyContinue
            }
        }
        $uacRestored = $true
        Remove-Item -LiteralPath $backupPath -Force
    }

    if ($uacRestored) {
        Write-Host "[SUCCESS] Service control DACL and UAC values restored to their recorded pre-GamingCafe state." -ForegroundColor Green
    } else {
        Write-Host "[PARTIAL] Service control DACL restored; UAC values were left unchanged (no usable record)." -ForegroundColor Yellow
    }
    Write-Host "[INFO] LockScreen Windows policies are separate: run Apply-LockScreenHardening.ps1 -Revert." -ForegroundColor Cyan
}
catch {
    Write-Error "Failed to rollback policy: $_"
    exit 1
}
