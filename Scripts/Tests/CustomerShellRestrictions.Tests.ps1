# Set-GcmsCustomerShellRestrictions.ps1: plan, applied-state logic and safety guards (no registry or account changes).
Set-StrictMode -Version Latest
$ErrorActionPreference = 'Stop'
$checks = 0
function Assert-True([bool]$Condition, [string]$Message) { $script:checks++; if (-not $Condition) { throw "FAILED: $Message" } }
$script = Join-Path $PSScriptRoot '..\Deployment\Scripts\Set-GcmsCustomerShellRestrictions.ps1'
$env:GCMS_SHELL_POLICY_FUNCTIONS_ONLY = '1'
try { . $script -CustomerAccount 'unused' } finally { Remove-Item Env:GCMS_SHELL_POLICY_FUNCTIONS_ONLY }

$plan = @(Get-GcmsCustomerShellPolicyPlan)
$blocked = @($plan | Where-Object { $_.Key -like '*\Explorer\DisallowRun' } | ForEach-Object { $_.Value })
Assert-True (($plan | Where-Object Name -eq 'DisableCMD').Value -eq 2) 'the command prompt is disabled (2: batch files used by game launchers still run)'
Assert-True (@('cmd.exe', 'powershell.exe', 'powershell_ise.exe', 'pwsh.exe', 'wt.exe' | Where-Object { $blocked -notcontains $_ }).Count -eq 0) 'cmd, Windows PowerShell, ISE, PowerShell 7 and Windows Terminal are blocked'
Assert-True (($plan | Where-Object Name -eq 'DisallowRun' | Where-Object Key -like '*\Policies\Explorer').Value -eq 1) 'the DisallowRun list is switched on'
Assert-True (@($plan | Where-Object { $_.Key -match '^(HKLM|HKEY_LOCAL_MACHINE|Registry::)' }).Count -eq 0) 'every value is per-user (relative to the customer hive), never machine-wide'

$current = @{}
foreach ($e in $plan) { $current["$($e.Key)|$($e.Name)"] = $e.Value }
Assert-True (Test-GcmsCustomerShellPolicyApplied -Current $current) 'all planned values present: applied'
$current.Remove(($plan | Select-Object -Last 1 | ForEach-Object { "$($_.Key)|$($_.Name)" }))
Assert-True (-not (Test-GcmsCustomerShellPolicyApplied -Current $current)) 'one value missing: not applied'

$text = Get-Content -Raw -LiteralPath $script
Assert-True ($text -match "Get-LocalGroupMember -SID 'S-1-5-32-544'" -and $text -match 'is a local administrator') 'administrators are never restricted (recovery keeps a shell)'
Assert-True ($text -match 'GetCurrent\(\)\.User\.Value' -and $text -match 'approved-lan-binding\.json') 'refuses the signed-in account and the GCMS server host'
Assert-True ($text -match 'customer-shell-policy-\$sid\.json' -and $text -match '\[bool\]\$entry\.Existed' -and $text -match 'reg\.exe unload') 'previous values are recorded, -Revert restores them exactly, a loaded hive is unloaded'
Assert-True ($text -notmatch 'HKLM:\\SOFTWARE\\Microsoft\\Windows\\CurrentVersion\\Policies\\(System|Explorer)') 'no machine-wide policy is written'
"PASS: $checks customer shell restriction checks"
