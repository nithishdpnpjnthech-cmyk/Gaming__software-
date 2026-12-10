<#
.SYNOPSIS
    Idempotent Rollback of GCMS Windows Firewall Rules.

.DESCRIPTION
    Safely removes Windows Defender Firewall rules created for the Gaming Cafe Management System (GCMS).
    - Idempotent: Does not throw an error if the rule does not exist.
    - Specific: Removes ONLY GCMS-related firewall rules.
    - Safe: NEVER disables the Windows Defender Firewall globally.
    - Supports parameter overrides for port and rule name.

.PARAMETER Port
    The TCP port of the rule to remove. Defaults to 5022.

.PARAMETER RuleName
    Optional specific rule name to remove. If omitted, targets "Gaming Cafe LAN Server (Port $Port)".

.PARAMETER RemoveAllGcmsRules
    If specified, removes all rules matching "Gaming Cafe*" or "*GCMS*".

.EXAMPLE
    .\Remove-Firewall.ps1 -Port 5022

.EXAMPLE
    .\Remove-Firewall.ps1 -RemoveAllGcmsRules
#>
[CmdletBinding(SupportsShouldProcess = $true)]
param(
    [ValidateRange(1, 65535)]
    [int]$Port = 5022,

    [string]$RuleName,

    [switch]$RemoveAllGcmsRules
)

Set-StrictMode -Version Latest
$ErrorActionPreference = "Stop"

Write-Host "============================================================" -ForegroundColor Yellow
Write-Host " GCMS Firewall Rule Rollback Script" -ForegroundColor Yellow
Write-Host " Component: Safe Rule Removal & Rollback" -ForegroundColor Yellow
Write-Host "============================================================" -ForegroundColor Yellow

# 1. Administrator Privilege Check
$currentUser = [Security.Principal.WindowsIdentity]::GetCurrent()
$principal = [Security.Principal.WindowsPrincipal]$currentUser
$isAdmin = $principal.IsInRole([Security.Principal.WindowsBuiltInRole]::Administrator)

if (-not $isAdmin) {
    Write-Error "Administrator privileges required. Please execute this script in an elevated PowerShell session (Run as Administrator)."
    exit 1
}

# 2. Determine Target Rules
$rulesToRemove = @()

if ($RemoveAllGcmsRules) {
    Write-Host "[INFO] Scanning for all GCMS-related firewall rules..." -ForegroundColor Yellow
    $found1 = Get-NetFirewallRule -DisplayName "*Gaming Cafe*" -ErrorAction SilentlyContinue
    $found2 = Get-NetFirewallRule -DisplayName "*GCMS*" -ErrorAction SilentlyContinue
    $rulesToRemove = @($found1; $found2) | Select-Object -Unique -Property Name, DisplayName
} else {
    if ([string]::IsNullOrWhiteSpace($RuleName)) {
        $RuleName = "Gaming Cafe LAN Server (Port $Port)"
    }
    Write-Host "[INFO] Searching for firewall rule: '$RuleName'..." -ForegroundColor Gray
    $found = Get-NetFirewallRule -DisplayName $RuleName -ErrorAction SilentlyContinue
    if ($found) {
        $rulesToRemove = @($found)
    }
}

# 3. Perform Safe Removal
if ($rulesToRemove -and $rulesToRemove.Count -gt 0) {
    foreach ($rule in $rulesToRemove) {
        Write-Host "  Removing rule: '$($rule.DisplayName)' (Name: $($rule.Name))..." -ForegroundColor Yellow
        try {
            Remove-NetFirewallRule -Name $rule.Name -ErrorAction Stop
            Write-Host "  [OK] Rule '$($rule.DisplayName)' successfully removed." -ForegroundColor Green
        } catch {
            Write-Warning "Failed to remove rule '$($rule.DisplayName)': $_"
        }
    }
    Write-Host "`n[SUCCESS] GCMS firewall rule rollback complete." -ForegroundColor Green
} else {
    Write-Host "`n[INFO] No matching GCMS firewall rules were found. System is already clean." -ForegroundColor Gray
    Write-Host "[SUCCESS] Rollback complete (no changes required)." -ForegroundColor Green
}

Write-Host "------------------------------------------------------------" -ForegroundColor Gray
Write-Host "Note: Windows Defender Firewall service status remains unchanged." -ForegroundColor Gray
Write-Host "------------------------------------------------------------`n" -ForegroundColor Gray
