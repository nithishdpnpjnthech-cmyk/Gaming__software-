# Functional test for Apply-LockScreenHardening.ps1 (AF01: policy must be gated on verified recovery and reversible).
#
# The real script runs in a child powershell.exe against an isolated HKCU key, a temporary state directory and a fake
# Agent executable, so no machine policy is read or changed and no elevation is needed.
$ErrorActionPreference = 'Stop'
Set-StrictMode -Version Latest

$script = (Resolve-Path (Join-Path $PSScriptRoot '..\Deployment\Scripts\Apply-LockScreenHardening.ps1')).Path
$work = Join-Path ([IO.Path]::GetTempPath()) ("gcms-hardening-" + [Guid]::NewGuid().ToString('N'))
$rootKey = "HKCU:\Software\GamingCafe-Tests\$([Guid]::NewGuid().ToString('N'))"
$policyRoot = "$rootKey\Policies"
$stateDir = Join-Path $work 'state'
$argsFile = Join-Path $work 'agent-args.txt'
New-Item -ItemType Directory -Path $stateDir -Force | Out-Null

$managed = @(
    @{ Key = 'System';   Name = 'DisableTaskMgr' },
    @{ Key = 'System';   Name = 'DisableLockWorkstation' },
    @{ Key = 'System';   Name = 'DisableChangePassword' },
    @{ Key = 'System';   Name = 'HideFastUserSwitching' },
    @{ Key = 'Explorer'; Name = 'NoLogoff' }
)

function New-FakeAgent([int]$ExitCode) {
    $path = Join-Path $work "agent-exit$ExitCode.cmd"
    Set-Content -LiteralPath $path -Encoding ASCII -Value "@echo %* > `"$argsFile`"`r`n@exit /b $ExitCode"
    return $path
}

function Invoke-Hardening([string[]]$Arguments) {
    # Windows PowerShell 5.1 turns child stderr into a terminating error under 'Stop'; the child's own exit code is what is asserted.
    $previous = $ErrorActionPreference
    $ErrorActionPreference = 'Continue'
    try { $output = & powershell.exe -NoProfile -ExecutionPolicy Bypass -File $script @Arguments -PolicyRoot $policyRoot -StateDirectory $stateDir 2>&1 | Out-String }
    finally { $ErrorActionPreference = $previous }
    $exit = $LASTEXITCODE
    # Console wrapping can split words, so assertions match on the whitespace-free text.
    return [pscustomobject]@{ Exit = $exit; Output = ($output -replace '\s+', '') }
}

function Get-Managed([string]$Key, [string]$Name) {
    $path = "$policyRoot\$Key"
    if (-not (Test-Path -LiteralPath $path)) { return $null }
    $p = Get-ItemProperty -LiteralPath $path -Name $Name -ErrorAction SilentlyContinue
    if ($null -eq $p) { return $null }
    return $p.$Name
}

function Reset-State {
    Remove-Item -LiteralPath $rootKey -Recurse -Force -ErrorAction SilentlyContinue
    Remove-Item -LiteralPath $stateDir -Recurse -Force -ErrorAction SilentlyContinue
    New-Item -ItemType Directory -Path $stateDir -Force | Out-Null
    Remove-Item -LiteralPath $argsFile -Force -ErrorAction SilentlyContinue
}

function Assert-True($Condition, [string]$Name) {
    if (-not $Condition) { throw "FAIL $Name" }
    Write-Host "PASS $Name"
}

function Assert-NoManagedValues([string]$Name) {
    foreach ($m in $managed) {
        if ($null -ne (Get-Managed $m.Key $m.Name)) { throw "FAIL $Name ($($m.Name) was written)" }
    }
}

$verified = New-FakeAgent 0
$unverified = New-FakeAgent 1
$backup = Join-Path $stateDir 'lockscreen-policy-backup.json'

try {
    # 1. gate: Agent not installed -> refuse, change nothing
    Reset-State
    $r = Invoke-Hardening @('-AgentExecutable', (Join-Path $work 'missing.exe'))
    Assert-True ($r.Exit -ne 0 -and $r.Output -match 'Refusingtoapply') 'apply refused when the Agent is not installed'
    Assert-NoManagedValues 'apply refused when the Agent is not installed'
    Assert-True (-not (Test-Path -LiteralPath $backup)) 'a refused apply writes no backup record'

    # 2. gate: recovery not verified -> refuse, change nothing
    Reset-State
    $r = Invoke-Hardening @('-AgentExecutable', $unverified)
    Assert-True ($r.Exit -ne 0 -and $r.Output -match 'recoveryhasnotbeenverified') 'apply refused when recovery is not verified'
    Assert-NoManagedValues 'apply refused when recovery is not verified'
    Assert-True (-not (Test-Path -LiteralPath $backup)) 'a refused apply (unverified) writes no backup record'
    Assert-True (-not (Test-Path -LiteralPath $policyRoot)) 'a refused apply creates no policy keys'

    # 3. the gate asks the Agent exactly the recovery question
    Reset-State
    $r = Invoke-Hardening @('-AgentExecutable', $verified)
    Assert-True ($r.Exit -eq 0) 'apply succeeds once recovery is verified'
    Assert-True ((Get-Content -LiteralPath $argsFile -Raw).Trim() -eq '--check-recovery-verified') 'the Agent is asked --check-recovery-verified'
    foreach ($m in $managed) { Assert-True ((Get-Managed $m.Key $m.Name) -eq 1) "applied $($m.Name)=1" }
    Assert-True (Test-Path -LiteralPath $backup) 'apply records the prior policy state'

    # 4. reversible: prior values come back exactly, unrelated values are untouched
    Reset-State
    New-Item -Path "$policyRoot\System" -Force | Out-Null
    Set-ItemProperty -Path "$policyRoot\System" -Name DisableTaskMgr -Value 0 -Type DWord
    Set-ItemProperty -Path "$policyRoot\System" -Name UnrelatedPolicy -Value 7 -Type DWord
    $r = Invoke-Hardening @('-AgentExecutable', $verified)
    Assert-True ($r.Exit -eq 0 -and (Get-Managed 'System' 'DisableTaskMgr') -eq 1) 'apply over an existing policy value'
    $r = Invoke-Hardening @('-Revert')
    Assert-True ($r.Exit -eq 0) 'revert succeeds'
    Assert-True ((Get-Managed 'System' 'DisableTaskMgr') -eq 0) 'revert restores the pre-existing DisableTaskMgr=0'
    Assert-True ($null -eq (Get-Managed 'System' 'DisableLockWorkstation')) 'revert removes a value that did not exist before'
    Assert-True ($null -eq (Get-Managed 'Explorer' 'NoLogoff')) 'revert removes NoLogoff that did not exist before'
    Assert-True ((Get-Managed 'System' 'UnrelatedPolicy') -eq 7) 'revert leaves unrelated policy values alone'
    Assert-True (-not (Test-Path -LiteralPath $backup)) 'revert consumes the backup record'

    # 5. second apply keeps the FIRST (pre-GamingCafe) state
    Reset-State
    New-Item -Path "$policyRoot\System" -Force | Out-Null
    Set-ItemProperty -Path "$policyRoot\System" -Name DisableTaskMgr -Value 0 -Type DWord
    Invoke-Hardening @('-AgentExecutable', $verified) | Out-Null
    Invoke-Hardening @('-AgentExecutable', $verified) | Out-Null
    Invoke-Hardening @('-Revert') | Out-Null
    Assert-True ((Get-Managed 'System' 'DisableTaskMgr') -eq 0) 'applying twice still reverts to the original pre-GamingCafe value'

    # 6. no backup -> normal revert refuses and points at -ForceRemove; nothing changes
    Reset-State
    New-Item -Path "$policyRoot\System" -Force | Out-Null
    Set-ItemProperty -Path "$policyRoot\System" -Name DisableTaskMgr -Value 1 -Type DWord
    $r = Invoke-Hardening @('-Revert')
    Assert-True ($r.Exit -ne 0 -and $r.Output -match '-ForceRemove') 'revert without a backup refuses and names -ForceRemove'
    Assert-True ((Get-Managed 'System' 'DisableTaskMgr') -eq 1) 'a refused revert changes nothing'

    # 7. corrupt backup -> normal revert refuses and points at -ForceRemove
    Set-Content -LiteralPath $backup -Value '{ this is not json' -Encoding UTF8
    $r = Invoke-Hardening @('-Revert')
    Assert-True ($r.Exit -ne 0 -and $r.Output -match '-ForceRemove') 'revert with a corrupt backup refuses and names -ForceRemove'
    Assert-True ((Get-Managed 'System' 'DisableTaskMgr') -eq 1) 'a refused revert (corrupt) changes nothing'

    # 8. the last-resort path removes exactly the five managed values
    Set-ItemProperty -Path "$policyRoot\System" -Name UnrelatedPolicy -Value 7 -Type DWord
    New-Item -Path "$policyRoot\Explorer" -Force | Out-Null
    Set-ItemProperty -Path "$policyRoot\Explorer" -Name NoLogoff -Value 1 -Type DWord
    Set-ItemProperty -Path "$policyRoot\Explorer" -Name NoRun -Value 1 -Type DWord
    $r = Invoke-Hardening @('-Revert', '-ForceRemove')
    Assert-True ($r.Exit -eq 0) '-Revert -ForceRemove succeeds with a corrupt backup'
    Assert-NoManagedValues '-Revert -ForceRemove removes every managed value'
    Assert-True ((Get-Managed 'System' 'UnrelatedPolicy') -eq 7 -and (Get-Managed 'Explorer' 'NoRun') -eq 1) '-ForceRemove leaves unrelated values alone'
    Assert-True (-not (Test-Path -LiteralPath $backup)) '-ForceRemove clears the unusable backup'

    # 9. -ForceRemove is not a free-standing switch
    $r = Invoke-Hardening @('-ForceRemove')
    Assert-True ($r.Exit -ne 0 -and $r.Output -match 'onlyvalidtogetherwith-Revert') '-ForceRemove without -Revert is rejected'

    # 10. no override exists for the recovery gate
    $source = Get-Content -LiteralPath $script -Raw
    Assert-True ($source -notmatch '(?i)\[switch\]\$(Force|SkipRecovery|SkipCheck|NoVerify|Bypass)\b') 'the script offers no switch to bypass the recovery gate'

    # 11. status needs neither elevation nor the Agent
    $r = Invoke-Hardening @('-Status')
    Assert-True ($r.Exit -eq 0 -and $r.Output -match 'DisableTaskMgr') '-Status reports without elevation'
}
finally {
    Remove-Item -LiteralPath $rootKey -Recurse -Force -ErrorAction SilentlyContinue
    Remove-Item -LiteralPath $work -Recurse -Force -ErrorAction SilentlyContinue
}
Write-Host 'LockScreenHardening tests passed.'
