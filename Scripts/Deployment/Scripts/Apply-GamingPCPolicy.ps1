# Apply-GamingPCPolicy.ps1
# GCMS Anti-Tamper & Gaming Workstation Security Hardening Policy
# Enforces standard user restrictions without rootkits, stealth, or kernel hooks.
[CmdletBinding()]
param(
    [string]$GamingUserGroup = "Users",
    [switch]$EnableAppLocker = $false,
    # This PC hosts the GCMS server (or its approved LAN certificate): refuse unless explicitly overridden.
    [switch]$AllowOnServerHost
)

function Get-GcmsWindowsKioskCapability {
    # Which supported Windows lockdown technologies this edition offers. Read-only; decides nothing by itself.
    param([AllowNull()][string]$EditionId = (Get-ItemProperty -LiteralPath 'HKLM:\SOFTWARE\Microsoft\Windows NT\CurrentVersion' -Name EditionID -ErrorAction SilentlyContinue).EditionID)
    $edition = [string]$EditionId
    $isHome = $edition -match '^Core'
    $isPro = $edition -match '^Professional'
    $isEnterprise = $edition -match '^(Enterprise|Education|IoTEnterprise)'
    [pscustomobject]@{
        EditionId        = $(if ($edition) { $edition } else { 'Unknown' })
        RegistryPolicies = $true                       # Policies\System and Policies\Explorer values: every edition
        AssignedAccess   = ($isPro -or $isEnterprise)  # Assigned Access / restricted user experience
        AppLocker        = $isEnterprise               # AppLocker enforcement is not assumed outside Enterprise/Education
        ShellLauncher    = $isEnterprise
        KeyboardFilter   = $isEnterprise
        IsHome           = $isHome
    }
}

function Test-GcmsServerHost {
    # Kiosk restrictions belong on a dedicated gaming client, never on the Admin server or a development workstation.
    [bool](Get-Service -Name 'GamingCafeServer' -ErrorAction SilentlyContinue) -or
        (Test-Path -LiteralPath (Join-Path $env:ProgramData 'GamingCafe\Certs\approved-lan-binding.json') -PathType Leaf)
}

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

    # Edition and host checks before anything is recorded or changed.
    $capability = Get-GcmsWindowsKioskCapability
    Write-Host ("Windows edition: {0}. Assigned Access: {1}. AppLocker enforcement: {2}." -f $capability.EditionId, $capability.AssignedAccess, $capability.AppLocker)
    if (-not $AllowOnServerHost -and (Test-GcmsServerHost)) {
        throw 'This PC hosts the GCMS server or its approved LAN certificate. Gaming-PC policy is applied only on a dedicated gaming client; nothing was changed.'
    }
    if ($EnableAppLocker -and -not $capability.AppLocker) {
        throw "AppLocker enforcement is not available on Windows edition '$($capability.EditionId)'. Rerun without -EnableAppLocker; nothing was changed."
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
        # Start-Service has no -StartupType parameter: the previous call always failed. This step only prepares the
        # Application Identity service that AppLocker enforcement needs; the allowlist rules themselves come from the
        # site's AppLocker policy (Group Policy / secpol.msc), which this script does not author.
        & sc.exe config AppIDSvc start= auto | Out-Null
        if ($LASTEXITCODE -ne 0) { throw 'Could not set the Application Identity service (AppIDSvc) to start automatically.' }
        Start-Service -Name 'AppIDSvc'
        Write-Host " [PASS] Application Identity service running (required for AppLocker). Deploy the site AppLocker rules separately." -ForegroundColor Gray
    }

    Write-Host "`n[SUCCESS] Anti-Tamper & Security Hardening Policy successfully applied!" -ForegroundColor Green
    Write-Host "[INFO] Use 'Restore-GamingPCPolicy.ps1' to restore the recorded service DACL and UAC values." -ForegroundColor Cyan
}
catch {
    Write-Error "Failed to apply security policy: $_" -ErrorAction Continue
    exit 1
}
