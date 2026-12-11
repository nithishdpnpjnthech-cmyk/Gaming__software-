# Static check (AF01): Apply-GamingPCPolicy.ps1 must record the pre-GamingCafe state before changing anything, and
# Restore-GamingPCPolicy.ps1 must really revert it and say only what is true.
#
# Both scripts change machine-wide settings (service DACL, UAC) and need elevation, so they are checked by parsing, not by
# running. The previous Restore script re-applied the same service SDDL as Apply, never reverted UAC, ignored sc.exe failures
# and printed "Administrative tools unlocked" although it unlocked nothing.
$ErrorActionPreference = 'Stop'
Set-StrictMode -Version Latest

$scripts = Join-Path $PSScriptRoot '..\Deployment\Scripts'
$applyPath = (Resolve-Path (Join-Path $scripts 'Apply-GamingPCPolicy.ps1')).Path
$restorePath = (Resolve-Path (Join-Path $scripts 'Restore-GamingPCPolicy.ps1')).Path

function Assert-True($Condition, [string]$Name) {
    if (-not $Condition) { throw "FAIL $Name" }
    Write-Host "PASS $Name"
}

function Read-Script([string]$Path) {
    $tokens = $null; $errors = $null
    $ast = [System.Management.Automation.Language.Parser]::ParseFile($Path, [ref]$tokens, [ref]$errors)
    if ($errors.Count -gt 0) { throw "Parse error in ${Path}: $($errors[0].Message)" }
    return [pscustomobject]@{ Ast = $ast; Text = Get-Content -LiteralPath $Path -Raw }
}

function Get-Commands($Script, [string]$Name) {
    $Script.Ast.FindAll({ param($n) $n -is [System.Management.Automation.Language.CommandAst] -and $n.GetCommandName() -eq $Name }, $true)
}

function Get-FirstOffset($Commands, [scriptblock]$Where = { $true }) {
    $hits = @($Commands | Where-Object $Where | ForEach-Object { $_.Extent.StartOffset })
    if ($hits.Count -eq 0) { return $null }
    return ($hits | Measure-Object -Minimum).Minimum
}

$apply = Read-Script $applyPath
$restore = Read-Script $restorePath
Assert-True ($true) 'both policy scripts parse'

# --- Apply: record first -------------------------------------------------------------------------------------------------
$recordWrite = Get-FirstOffset (Get-Commands $apply 'Move-Item')
$firstUacWrite = Get-FirstOffset (Get-Commands $apply 'Set-ItemProperty')
$sdset = Get-FirstOffset (Get-Commands $apply 'sc.exe') { $_.Extent.Text -match 'sdset' }
$aclWrite = Get-FirstOffset (Get-Commands $apply 'Set-Acl')
Assert-True ($null -ne $recordWrite) 'Apply persists a record of the prior state'
Assert-True ($recordWrite -lt $firstUacWrite) 'Apply records the prior state before the first UAC change'
Assert-True ($recordWrite -lt $sdset) 'Apply records the prior state before changing the service DACL'
Assert-True ($recordWrite -lt $aclWrite) 'Apply records the prior state before hardening the data directory'
Assert-True ($apply.Text -match 'sdshow') 'Apply captures the current service SDDL'
Assert-True ($apply.Text -match "ConsentPromptBehaviorAdmin" -and $apply.Text -match "'EnableLUA'") 'Apply captures both UAC values'
Assert-True ($apply.Text -match 'Test-Path -LiteralPath \$backupPath') 'Apply keeps the FIRST record (the pre-GamingCafe state)'

# --- Restore: really reverts, says only what is true ---------------------------------------------------------------------
Assert-True ($restore.Text -match 'gaming-pc-policy-backup\.json') 'Restore reads the record Apply writes'
Assert-True ($restore.Text -match 'backup\.ServiceSddl') 'Restore re-applies the recorded service SDDL'
Assert-True ($restore.Text -match '\$LASTEXITCODE') 'Restore checks that sc.exe sdset succeeded'
Assert-True (@(Get-Commands $restore 'Set-ItemProperty').Count -ge 1 -and @(Get-Commands $restore 'Remove-ItemProperty').Count -ge 1) 'Restore can both set and remove UAC values'
Assert-True ($restore.Text -match "ConsentPromptBehaviorAdmin" -and $restore.Text -match "EnableLUA") 'Restore handles both UAC values'
Assert-True ($restore.Text -notmatch '(?i)administrative tools unlocked') 'Restore no longer claims administrative tools were unlocked'
Assert-True ($restore.Text -notmatch 'DisableTaskMgr|DisableLockWorkstation|NoLogoff') 'Restore does not silently own the LockScreen policy values'
Assert-True ($restore.Text -match 'Apply-LockScreenHardening\.ps1 -Revert') 'Restore points at the LockScreen policy revert'
Assert-True ($restore.Text -match 'exit 1') 'Restore fails with a non-zero exit code when it cannot revert'
Assert-True ($restore.Text -match '(?i)left unchanged') 'Restore reports when no record exists instead of pretending to revert UAC'

Write-Host 'GamingPcPolicyReversibility tests passed.'
