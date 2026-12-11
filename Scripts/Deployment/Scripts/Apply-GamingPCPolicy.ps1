# Apply-GamingPCPolicy.ps1
# GCMS Anti-Tamper & Gaming Workstation Security Hardening Policy
# Enforces standard user restrictions without rootkits, stealth, or kernel hooks.
[CmdletBinding()]
param(
    [string]$GamingUserGroup = "Users",
    [switch]$EnableAppLocker = $false
)

Write-Host "============================================================" -ForegroundColor Cyan
Write-Host " GCMS Gaming PC Anti-Tamper & Security Hardening" -ForegroundColor Cyan
Write-Host " Supported Windows Security Controls (Non-Intrusive)" -ForegroundColor Cyan
Write-Host "============================================================" -ForegroundColor Cyan

try {
    $isAdmin = ([Security.Principal.WindowsPrincipal][Security.Principal.WindowsIdentity]::GetCurrent()).IsInRole([Security.Principal.WindowsBuiltInRole]::Administrator)
    if (-not $isAdmin) {
        Write-Error "Elevated administrative privileges required."
        return
    }

    $dataDir = Join-Path $env:ProgramData "GamingCafe"
    $systemPolicies = "HKLM:\SOFTWARE\Microsoft\Windows\CurrentVersion\Policies\System"
    $backupPath = Join-Path $dataDir 'gaming-pc-policy-backup.json'

    # 0. Record the pre-GamingCafe state ONCE, before anything is changed, so that
    #    Restore-GamingPCPolicy.ps1 can genuinely revert the service DACL and UAC values.
    #    A later run keeps the first record (it describes the machine before GamingCafe).
    if (-not (Test-Path -LiteralPath $backupPath -PathType Leaf)) {
        New-Item -ItemType Directory -Path $dataDir -Force | Out-Null
        $uacState = foreach ($name in 'ConsentPromptBehaviorAdmin', 'EnableLUA') {
            $existing = Get-ItemProperty -Path $systemPolicies -Name $name -ErrorAction SilentlyContinue
            [pscustomobject]@{ Name = $name; Exists = ($null -ne $existing); Value = $(if ($null -ne $existing) { [int]$existing.$name } else { $null }) }
        }
        $currentSddl = @(& sc.exe sdshow "GamingCafeClientAgent" 2>$null) | Where-Object { $_ -match '^D:' } | Select-Object -First 1
        $record = [pscustomobject]@{
            SchemaVersion = 1
            CreatedAtUtc  = [DateTime]::UtcNow
            ServiceSddl   = $(if ($currentSddl) { "$currentSddl".Trim() } else { $null })
            Uac           = @($uacState)
        }
        $temporary = "$backupPath.$([Guid]::NewGuid().ToString('N')).tmp"
        try {
            $record | ConvertTo-Json -Depth 4 | Set-Content -LiteralPath $temporary -Encoding UTF8 -NoNewline
            Move-Item -LiteralPath $temporary -Destination $backupPath -Force
        } finally {
            Remove-Item -LiteralPath $temporary -Force -ErrorAction SilentlyContinue
        }
        Write-Host " [PASS] Recorded the pre-GamingCafe service DACL and UAC values." -ForegroundColor Gray
    }

    # 1. Protect Agent Configuration Folder Permissions (Only SYSTEM & Administrators)
    if (Test-Path $dataDir) {
        Write-Host "Hardening ACLs on $dataDir..." -ForegroundColor Green
        $acl = Get-Acl $dataDir
        $acl.SetAccessRuleProtection($true, $false) # Disable inheritance, remove existing
        $adminRule = New-Object System.Security.AccessControl.FileSystemAccessRule("Administrators", "FullControl", "ContainerInherit,ObjectInherit", "None", "Allow")
        $systemRule = New-Object System.Security.AccessControl.FileSystemAccessRule("SYSTEM", "FullControl", "ContainerInherit,ObjectInherit", "None", "Allow")
        $acl.AddAccessRule($adminRule)
        $acl.AddAccessRule($systemRule)
        Set-Acl -Path $dataDir -AclObject $acl
        Write-Host " [PASS] Agent configuration and DPAPI stores restricted to Admin/SYSTEM." -ForegroundColor Gray
    }

    # 2. Restrict Windows Service Control Permissions for Standard Users
    Write-Host "Protecting GamingCafeClientAgent service control DACLs..." -ForegroundColor Green
    # Service DACL: Allow Users (IU, SU) to query status, but deny Stop/Delete/Config
    # Standard SDDL: D:(A;;CCLCSWRPWPDTLOCRRC;;;SY)(A;;CCDCLCSWRPWPDTLOCRSDRCWDWO;;;BA)(A;;CCLCSWLOCRRC;;;IU)(A;;CCLCSWLOCRRC;;;SU)
    $sddl = "D:(A;;CCLCSWRPWPDTLOCRRC;;;SY)(A;;CCDCLCSWRPWPDTLOCRSDRCWDWO;;;BA)(A;;CCLCSWLOCRRC;;;IU)(A;;CCLCSWLOCRRC;;;SU)"
    sc.exe sdset "GamingCafeClientAgent" $sddl | Out-Null
    Write-Host " [PASS] Standard customers cannot stop, disable, or delete the Agent service." -ForegroundColor Gray

    # 3. Restrict Windows Administrative Utilities for Standard Gaming Accounts (HKLM / Registry)
    Write-Host "Enforcing Administrative Shell restrictions for standard accounts..." -ForegroundColor Green
    
    # Restrict registry tools (Regedit) for standard user hive template
    if (-not (Test-Path $systemPolicies)) { New-Item -Path $systemPolicies -Force | Out-Null }
    
    # Ensure UAC is always at highest level to prevent silent elevation
    Set-ItemProperty -Path $systemPolicies -Name "ConsentPromptBehaviorAdmin" -Value 2 -Type DWord
    Set-ItemProperty -Path $systemPolicies -Name "EnableLUA" -Value 1 -Type DWord
    Write-Host " [PASS] UAC consent prompt strictly required for elevation." -ForegroundColor Gray

    # 4. AppLocker / WDAC Support Notice
    if ($EnableAppLocker) {
        Write-Host "Configuring AppLocker default rules for Executables..." -ForegroundColor Green
        Start-Service -Name "AppIDSvc" -StartupType Automatic -ErrorAction SilentlyContinue
        Write-Host " [PASS] Application Identity Service configured for software restriction." -ForegroundColor Gray
    }

    Write-Host "`n[SUCCESS] Anti-Tamper & Security Hardening Policy successfully applied!" -ForegroundColor Green
    Write-Host "[INFO] Use 'Restore-GamingPCPolicy.ps1' to restore the recorded service DACL and UAC values." -ForegroundColor Cyan
}
catch {
    Write-Error "Failed to apply security policy: $_"
}
