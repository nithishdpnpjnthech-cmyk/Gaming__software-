<#
.SYNOPSIS
    Configures Windows Defender Firewall for the Gaming Cafe Management System (GCMS) Server.

.DESCRIPTION
    Creates a least-privilege, inbound firewall rule for the GCMS backend server.
    - Restricts traffic to TCP on the configured port (default: 5022).
    - Restricts network profiles to Domain and Private only (Public is strictly blocked).
    - Optionally restricts remote addresses to the local subnet or custom CIDR.
    - Binds the firewall rule directly to the backend executable path (GamingCafe.Server.exe / GamingCafe.Api.exe).
    - Idempotent: safely cleans up prior matching rules before creating the new rule.
    - Gaming Client PCs require ZERO inbound firewall rules (they connect outbound only).

.PARAMETER Port
    The inbound TCP port the GCMS Server listens on. Defaults to 5022.

.PARAMETER ServerBinaryPath
    Optional path to the GCMS Server executable. If omitted, the script searches
    for GamingCafe.Server.exe or GamingCafe.Api.exe in the script directory and standard release paths.

.PARAMETER RemoteAddress
    Specifies which remote IP addresses can connect. Defaults to 'LocalSubnet'.
    Can be set to 'Any', 'LocalSubnet', or a specific CIDR (e.g. '192.168.1.0/24').

.PARAMETER RuleName
    Optional custom display name for the firewall rule.

.EXAMPLE
    .\Configure-Firewall.ps1 -Port 5022 -RemoteAddress "LocalSubnet"

.EXAMPLE
    .\Configure-Firewall.ps1 -Port 5022 -ServerBinaryPath "C:\GCMS\Server\GamingCafe.Server.exe" -RemoteAddress "192.168.1.0/24"
#>
[CmdletBinding(SupportsShouldProcess = $true)]
param(
    [ValidateRange(1, 65535)]
    [int]$Port = 5022,

    [string]$ServerBinaryPath,

    [string]$RemoteAddress = "LocalSubnet",

    [string]$RuleName
)

Set-StrictMode -Version Latest
$ErrorActionPreference = "Stop"

Write-Host "============================================================" -ForegroundColor Cyan
Write-Host " GCMS Production Firewall Hardening Script" -ForegroundColor Cyan
Write-Host " Component: Backend Server Inbound Policy" -ForegroundColor Cyan
Write-Host "============================================================" -ForegroundColor Cyan

# 1. Administrator Privilege Check
$currentUser = [Security.Principal.WindowsIdentity]::GetCurrent()
$principal = [Security.Principal.WindowsPrincipal]$currentUser
$isAdmin = $principal.IsInRole([Security.Principal.WindowsBuiltInRole]::Administrator)

if (-not $isAdmin) {
    Write-Error "Administrator privileges required. Please execute this script in an elevated PowerShell session (Run as Administrator)."
    exit 1
}

# 2. Rule Name Configuration
if ([string]::IsNullOrWhiteSpace($RuleName)) {
    $RuleName = "Gaming Cafe LAN Server (Port $Port)"
}

# 3. Detect / Validate Server Executable
$resolvedBinary = $null

if (-not [string]::IsNullOrWhiteSpace($ServerBinaryPath)) {
    if (Test-Path -Path $ServerBinaryPath -PathType Leaf) {
        $resolvedBinary = (Resolve-Path $ServerBinaryPath).Path
        Write-Host "[INFO] Using specified server binary: $resolvedBinary" -ForegroundColor Gray
    } else {
        Write-Warning "Specified server binary not found at '$ServerBinaryPath'."
    }
} else {
    # Auto-detection list in priority order
    $candidatePaths = @(
        (Join-Path $PSScriptRoot "GamingCafe.Server.exe"),
        (Join-Path $PSScriptRoot "GamingCafe.Api.exe"),
        (Join-Path $PSScriptRoot "..\..\Release\Server\GamingCafe.Server.exe"),
        (Join-Path $PSScriptRoot "..\..\Release\Server\GamingCafe.Api.exe"),
        (Join-Path $PSScriptRoot "..\..\backend\GamingCafeApi\bin\Release\net10.0\GamingCafe.Api.exe"),
        (Join-Path $PSScriptRoot "..\..\backend\GamingCafeApi\bin\Debug\net10.0\GamingCafe.Api.exe")
    )

    foreach ($cand in $candidatePaths) {
        if (Test-Path -Path $cand -PathType Leaf) {
            $resolvedBinary = (Resolve-Path $cand).Path
            Write-Host "[INFO] Auto-detected server binary: $resolvedBinary" -ForegroundColor Gray
            break
        }
    }
}

if (-not $resolvedBinary) {
    Write-Warning "Could not find GamingCafe.Server.exe or GamingCafe.Api.exe. The firewall rule will be port-based without binary binding."
}

# 4. Idempotent Removal of Existing Matching Rules
Write-Host "[STEP 1/3] Checking for existing firewall rules..." -ForegroundColor Yellow
$existingRules = Get-NetFirewallRule -DisplayName $RuleName -ErrorAction SilentlyContinue
if ($existingRules) {
    $count = ($existingRules | Measure-Object).Count
    Write-Host "[INFO] Found $count existing rule(s) named '$RuleName'. Removing to ensure clean configuration..." -ForegroundColor Yellow
    Remove-NetFirewallRule -DisplayName $RuleName -ErrorAction SilentlyContinue | Out-Null
    Write-Host "[INFO] Existing rule(s) successfully purged." -ForegroundColor Gray
} else {
    Write-Host "[INFO] No prior rule named '$RuleName' found." -ForegroundColor Gray
}

# 5. Build Firewall Rule Parameters
Write-Host "[STEP 2/3] Constructing least-privilege firewall rule..." -ForegroundColor Yellow

$ruleParams = @{
    DisplayName   = $RuleName
    Description   = "Permits inbound secure HTTPS and WSS traffic from approved Client Agents to GCMS Backend. Configured by GCMS Phase 20.1."
    Direction     = 'Inbound'
    Action        = 'Allow'
    Protocol      = 'TCP'
    LocalPort     = [string]$Port
    Profile       = @('Domain', 'Private')
    RemoteAddress = $RemoteAddress
    Enabled       = 'True'
}

if ($resolvedBinary) {
    $ruleParams.Program = $resolvedBinary
}

Write-Host " Rule Configuration Details:" -ForegroundColor Cyan
Write-Host "   DisplayName   : $($ruleParams.DisplayName)" -ForegroundColor White
Write-Host "   Direction     : $($ruleParams.Direction)" -ForegroundColor White
Write-Host "   Action        : $($ruleParams.Action)" -ForegroundColor White
Write-Host "   Protocol      : $($ruleParams.Protocol)" -ForegroundColor White
Write-Host "   LocalPort     : $($ruleParams.LocalPort)" -ForegroundColor White
Write-Host "   Profiles      : $(($ruleParams.Profile) -join ', ') (Public strictly EXCLUDED)" -ForegroundColor White
Write-Host "   RemoteAddress : $($ruleParams.RemoteAddress)" -ForegroundColor White
if ($resolvedBinary) {
    Write-Host "   Bound Program : $($ruleParams.Program)" -ForegroundColor White
} else {
    Write-Host "   Bound Program : [None - Port-level only]" -ForegroundColor DarkYellow
}

# 6. Apply Rule
Write-Host "[STEP 3/3] Applying firewall rule to Windows Defender Firewall..." -ForegroundColor Yellow
try {
    New-NetFirewallRule @ruleParams | Out-Null
    
    # Verify rule was created
    $createdRule = Get-NetFirewallRule -DisplayName $RuleName -ErrorAction Stop
    if ($createdRule) {
        Write-Host "`n[SUCCESS] Windows Firewall successfully configured for GCMS Server!" -ForegroundColor Green
        Write-Host "  Rule Name : $($createdRule.DisplayName)" -ForegroundColor Green
        Write-Host "  Enabled   : $($createdRule.Enabled)" -ForegroundColor Green
        Write-Host "  Profile   : $(($createdRule.Profile) -join ', ')" -ForegroundColor Green
    }
} catch {
    Write-Error "Failed to create Windows Firewall rule: $_"
    exit 1
}

Write-Host "`n------------------------------------------------------------" -ForegroundColor Cyan
Write-Host "[SECURITY AUDIT NOTE]" -ForegroundColor Cyan
Write-Host " - Server Rule: Bound strictly to TCP port $Port on Domain/Private profiles." -ForegroundColor Gray
Write-Host " - Public Network: INBOUND ACCESS DENIED (Prevents exposure on untrusted networks)." -ForegroundColor Gray
Write-Host " - Gaming Client PCs: ZERO INBOUND PORTS REQUIRED." -ForegroundColor Gray
Write-Host "   All Client Agents initiate strictly OUTBOUND TLS/WSS connections to the Server." -ForegroundColor Gray
Write-Host "------------------------------------------------------------`n" -ForegroundColor Cyan
