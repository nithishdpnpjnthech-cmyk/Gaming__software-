$ErrorActionPreference = 'Stop'
Set-StrictMode -Version Latest

# Load only the verification functions, never execute the elevated installer.
$installer = Join-Path $PSScriptRoot '..\..\Scripts\Deployment\Scripts\Install-ClientSuite.ps1'
$tokens = $null
$errors = $null
$ast = [System.Management.Automation.Language.Parser]::ParseFile((Resolve-Path -LiteralPath $installer), [ref]$tokens, [ref]$errors)
if ($errors.Count -ne 0) { throw ($errors -join '; ') }
foreach ($name in @('ConvertFrom-ClientProtectionReport', 'Test-ClientFailureActions', 'Get-ClientInstallVerification')) {
    $function = $ast.Find({ param($node) $node -is [System.Management.Automation.Language.FunctionDefinitionAst] -and $node.Name -eq $name }, $true)
    if ($null -eq $function) { throw "Installer function '$name' was not found." }
    . ([scriptblock]::Create($function.Extent.Text))
}

$script:checks = 0
function Assert-That([bool]$Condition, [string]$Message) {
    $script:checks++
    if (-not $Condition) { throw "FAILED: $Message" }
}

# ---------------------------------------------------------------- the Agent's protection report
$healthy = '{"schema":1,"enforced":true,"healthy":true,"reason":"Healthy","credentialReadable":true,"recoveryVerified":true}'
$stagedOff = '{"schema":1,"enforced":false,"healthy":false,"reason":"NeverEnabled","credentialReadable":false,"recoveryVerified":false}'
$recovery = '{"schema":1,"enforced":true,"healthy":false,"reason":"CredentialUnavailable","credentialReadable":false,"recoveryVerified":true}'

$report = ConvertFrom-ClientProtectionReport -Output $healthy
Assert-That ($null -ne $report -and $report.Healthy -and $report.Enforced -and $report.Reason -eq 'Healthy' -and $report.CredentialReadable -and $report.RecoveryVerified) 'a healthy report is read as healthy'
$report = ConvertFrom-ClientProtectionReport -Output $stagedOff
Assert-That ($null -ne $report -and -not $report.Enforced -and -not $report.Healthy -and $report.Reason -eq 'NeverEnabled') 'a staged-off report is read as not enforced'
$report = ConvertFrom-ClientProtectionReport -Output $recovery
Assert-That ($null -ne $report -and $report.Enforced -and -not $report.Healthy -and $report.Reason -eq 'CredentialUnavailable') 'an enforced but unhealthy report keeps both facts'
$report = ConvertFrom-ClientProtectionReport -Output ("log line before`r`n" + $healthy + "`r`n`r`n")
Assert-That ($null -ne $report -and $report.Healthy) 'the report is the last non-empty line, whatever is printed before it'

$rejected = [ordered]@{
    'empty output'                          = ''
    'only whitespace'                       = "  `r`n "
    'not json'                              = 'Protection is fine'
    'a json array'                          = '[1,2]'
    'a json string'                         = '"healthy"'
    'schema 2'                              = '{"schema":2,"enforced":true,"healthy":true,"reason":"Healthy","credentialReadable":true,"recoveryVerified":true}'
    'schema true'                           = '{"schema":true,"enforced":true,"healthy":true,"reason":"Healthy","credentialReadable":true,"recoveryVerified":true}'
    'schema missing'                        = '{"enforced":true,"healthy":true,"reason":"Healthy","credentialReadable":true,"recoveryVerified":true}'
    'healthy as a string'                   = '{"schema":1,"enforced":true,"healthy":"true","reason":"Healthy","credentialReadable":true,"recoveryVerified":true}'
    'healthy as a number'                   = '{"schema":1,"enforced":true,"healthy":1,"reason":"Healthy","credentialReadable":true,"recoveryVerified":true}'
    'enforced missing'                      = '{"schema":1,"healthy":true,"reason":"Healthy","credentialReadable":true,"recoveryVerified":true}'
    'credentialReadable missing'            = '{"schema":1,"enforced":true,"healthy":true,"reason":"Healthy","recoveryVerified":true}'
    'recoveryVerified null'                 = '{"schema":1,"enforced":true,"healthy":true,"reason":"Healthy","credentialReadable":true,"recoveryVerified":null}'
    'healthy but not enforced'              = '{"schema":1,"enforced":false,"healthy":true,"reason":"Healthy","credentialReadable":true,"recoveryVerified":true}'
    'reason with a space'                   = '{"schema":1,"enforced":true,"healthy":true,"reason":"All good","credentialReadable":true,"recoveryVerified":true}'
    'reason with a trailing newline'        = '{"schema":1,"enforced":true,"healthy":true,"reason":"Healthy\n","credentialReadable":true,"recoveryVerified":true}'
    'reason too long'                       = ('{"schema":1,"enforced":true,"healthy":true,"reason":"' + ('a' * 41) + '","credentialReadable":true,"recoveryVerified":true}')
    'reason is a number'                    = '{"schema":1,"enforced":true,"healthy":true,"reason":7,"credentialReadable":true,"recoveryVerified":true}'
    'reason with markup'                    = '{"schema":1,"enforced":true,"healthy":true,"reason":"<b>Healthy</b>","credentialReadable":true,"recoveryVerified":true}'
}
foreach ($case in $rejected.GetEnumerator()) {
    Assert-That ($null -eq (ConvertFrom-ClientProtectionReport -Output $case.Value)) "a report with $($case.Key) is not trusted"
}
Assert-That ($null -eq (ConvertFrom-ClientProtectionReport -Output $null)) 'no output is not trusted'

# ---------------------------------------------------------------- crash recovery policy (registry layout)
function New-FailureActions {
    param([uint32]$Reset, [uint32[]]$Types, [uint32[]]$Delays)
    $stream = New-Object System.IO.MemoryStream
    $writer = New-Object System.IO.BinaryWriter($stream)
    $writer.Write([uint32]$Reset); $writer.Write([uint32]0); $writer.Write([uint32]0)
    $writer.Write([uint32]$Types.Count); $writer.Write([uint32]20)
    for ($i = 0; $i -lt $Types.Count; $i++) { $writer.Write([uint32]$Types[$i]); $writer.Write([uint32]$Delays[$i]) }
    $writer.Flush()
    , $stream.ToArray()
}
$restart = [uint32]1
Assert-That (Test-ClientFailureActions -FailureActions (New-FailureActions -Reset 86400 -Types @($restart, $restart, $restart) -Delays @(5000, 10000, 30000))) 'the installer policy (restart after 5, 10 and 30 s, reset after a day) is recognised'
Assert-That (Test-ClientFailureActions -FailureActions (New-FailureActions -Reset 86400 -Types @($restart, $restart, $restart, 0) -Delays @(5000, 10000, 30000, 0))) 'extra trailing actions do not hide the policy'

# A real service of this Windows installation (Spooler: restart after 5 s, restart after 5 s, then nothing) is the layout
# reference: the reader must see its 3 actions at offset 20, and it is not this installer's policy.
$spooler = [byte[]](0x10,0x0e,0,0, 0,0,0,0, 0,0,0,0, 3,0,0,0, 0x14,0,0,0, 1,0,0,0, 0x88,0x13,0,0, 1,0,0,0, 0x88,0x13,0,0, 0,0,0,0, 0,0,0,0)
Assert-That ([BitConverter]::ToUInt32($spooler, 12) -eq 3 -and [BitConverter]::ToUInt32($spooler, 16) -eq 20 -and [BitConverter]::ToUInt32($spooler, 24) -eq 5000) 'the documented layout matches a real service registry value'
Assert-That (-not (Test-ClientFailureActions -FailureActions $spooler)) 'a different recovery policy is not accepted'

Assert-That (-not (Test-ClientFailureActions -FailureActions $null)) 'a missing value is not accepted'
Assert-That (-not (Test-ClientFailureActions -FailureActions ([byte[]]@()))) 'an empty value is not accepted'
Assert-That (-not (Test-ClientFailureActions -FailureActions (New-FailureActions -Reset 3600 -Types @($restart, $restart, $restart) -Delays @(5000, 10000, 30000)))) 'a different reset period is not accepted'
Assert-That (-not (Test-ClientFailureActions -FailureActions (New-FailureActions -Reset 86400 -Types @($restart, $restart) -Delays @(5000, 10000)))) 'fewer than three actions are not accepted'
Assert-That (-not (Test-ClientFailureActions -FailureActions (New-FailureActions -Reset 86400 -Types @($restart, 0, $restart) -Delays @(5000, 10000, 30000)))) 'a "do nothing" action in the middle is not accepted'
Assert-That (-not (Test-ClientFailureActions -FailureActions (New-FailureActions -Reset 86400 -Types @($restart, $restart, 2) -Delays @(5000, 10000, 30000)))) 'a reboot instead of a restart is not accepted'
Assert-That (-not (Test-ClientFailureActions -FailureActions (New-FailureActions -Reset 86400 -Types @($restart, $restart, $restart) -Delays @(5000, 10000, 60000)))) 'a different delay is not accepted'
$truncated = New-FailureActions -Reset 86400 -Types @($restart, $restart, $restart) -Delays @(5000, 10000, 30000)
Assert-That (-not (Test-ClientFailureActions -FailureActions ([byte[]]($truncated[0..($truncated.Length - 5)])))) 'a truncated value is not accepted'

# ---------------------------------------------------------------- the install verdict
function New-Verdict {
    param([hashtable]$Override = @{}, $Protection = $null)
    $arguments = @{
        ServiceRunning = $true; ServiceStartType = 'Automatic'; DelayedAutoStart = $false
        FailureActionsConfigured = $true; NonCrashFailureRecovery = $true
        AgentBinaryPresent = $true; LockScreenBinaryPresent = $true
        IdentityExpected = $true; IdentityPresent = $true
    }
    foreach ($key in $Override.Keys) { $arguments[$key] = $Override[$key] }
    Get-ClientInstallVerification @arguments -Protection $Protection
}
$healthyState = [pscustomobject]@{ Enforced = $true; Healthy = $true; Reason = 'Healthy'; CredentialReadable = $true; RecoveryVerified = $true }
$recoveryState = [pscustomobject]@{ Enforced = $true; Healthy = $false; Reason = 'CredentialUnavailable'; CredentialReadable = $false; RecoveryVerified = $true }
$stagedState = [pscustomobject]@{ Enforced = $false; Healthy = $false; Reason = 'NeverEnabled'; CredentialReadable = $false; RecoveryVerified = $false }

$verdict = New-Verdict -Protection $healthyState
Assert-That ($verdict.Deployed -and $verdict.Complete -and $verdict.ProtectionState -eq 'Active' -and $verdict.Problems.Count -eq 0) 'a verified deployment with healthy protection is complete'
Assert-That ($verdict.ProtectionText -match '^ACTIVE') 'healthy protection is worded as active'

$verdict = New-Verdict -Protection $stagedState
Assert-That ($verdict.Deployed -and -not $verdict.Complete -and $verdict.ProtectionState -eq 'StagedOff') 'a verified deployment with enforcement staged off is deployed but not complete'
Assert-That ($verdict.ProtectionText -match 'NOT ACTIVE' -and $verdict.ProtectionText -notmatch '(?<!NOT )ACTIVE\b.*protected') 'staged-off protection is never worded as active'

$verdict = New-Verdict -Protection $recoveryState
Assert-That ($verdict.Deployed -and -not $verdict.Complete -and $verdict.ProtectionState -eq 'RecoveryRequired' -and $verdict.ProtectionText -match 'CredentialUnavailable') 'enforced but unhealthy protection asks for recovery and names the reason'

$verdict = New-Verdict -Protection $null
Assert-That ($verdict.Deployed -and -not $verdict.Complete -and $verdict.ProtectionState -eq 'Unverified' -and $verdict.ProtectionText -match 'UNVERIFIED') 'a missing report is unverified, never active'

$single = [ordered]@{
    'service not running'                  = @{ ServiceRunning = $false }
    'start type Manual'                    = @{ ServiceStartType = 'Manual' }
    'start type Disabled'                  = @{ ServiceStartType = 'Disabled' }
    'delayed automatic start'              = @{ DelayedAutoStart = $true }
    'no crash recovery'                    = @{ FailureActionsConfigured = $false }
    'no recovery on error exit codes'      = @{ NonCrashFailureRecovery = $false }
    'Agent executable missing'             = @{ AgentBinaryPresent = $false }
    'Lock Screen executable missing'       = @{ LockScreenBinaryPresent = $false }
    'device identity lost'                 = @{ IdentityPresent = $false }
}
foreach ($case in $single.GetEnumerator()) {
    $verdict = New-Verdict -Override $case.Value -Protection $healthyState
    Assert-That (-not $verdict.Deployed -and -not $verdict.Complete -and $verdict.Problems.Count -eq 1) "'$($case.Key)' is reported as exactly one problem and the deployment is not accepted"
}
$verdict = New-Verdict -Override @{ IdentityExpected = $false; IdentityPresent = $false } -Protection $stagedState
Assert-That ($verdict.Deployed) 'a first installation has no identity yet, which is not a problem'
$verdict = New-Verdict -Override @{ ServiceRunning = $false; ServiceStartType = 'Disabled'; FailureActionsConfigured = $false } -Protection $healthyState
Assert-That (-not $verdict.Deployed -and $verdict.Problems.Count -eq 3) 'every problem is listed, not only the first'
Assert-That (-not $verdict.Complete) 'healthy protection cannot complete a deployment that failed verification'
$verdict = New-Verdict -Override @{ AgentBinaryPresent = $false; LockScreenBinaryPresent = $false; ServiceRunning = $false; IdentityPresent = $false } -Protection $healthyState
Assert-That (-not $verdict.Deployed -and $verdict.Problems.Count -eq 4) 'missing binaries, a stopped service and a lost identity are all listed together'

# ---------------------------------------------------------------- a paid session is not cut off by an upgrade (R03.06)
# The script itself needs elevation and a service, so these read it as text and check the shape that matters: the guard exists,
# it runs before anything is changed or stopped, and each exit code from the Agent has the intended consequence.
$installerText = [IO.File]::ReadAllText((Resolve-Path -LiteralPath $installer))
$guard = $installerText.IndexOf('--check-session-guard')
Assert-That ($guard -gt 0) 'the installer asks the Agent whether a session is in progress'
Assert-That ($installerText -match '\[switch\]\$AllowSessionInterruption') 'cutting a session off needs an explicit switch'
foreach ($change in @('New-Item -ItemType Directory -Path $agentInstallDir', 'Set-Acl -LiteralPath $dataDir', 'Stop-Service -Name $serviceName', 'Stop-Process -InputObject', 'Copy-Item -LiteralPath $agentInstallDir', 'sc.exe create')) {
    $first = $installerText.IndexOf($change)
    Assert-That ($first -lt 0 -or $guard -lt $first) "the session guard runs before '$change'"
}
$block = $installerText.Substring($guard, [Math]::Min(2600, $installerText.Length - $guard))
Assert-That ($block -match '\$sessionGuard -eq 3\)\s*\{\s*if \(-not \$AllowSessionInterruption\)\s*\{\s*throw') 'an active or paused session stops the install unless the switch was passed'
Assert-That ($block -match '\$sessionGuard -eq 4\)\s*\{\s*if \(-not \$AllowSessionInterruption\)\s*\{\s*throw') 'an unknown session blocks unless the administrator explicitly authorizes interruption'
Assert-That ($block -match '\$sessionGuard -ne 0\)\s*\{\s*throw') 'any other exit code from the guard stops the install with the old version left in place'
Assert-That ($installerText -match 'if \(\$preserveEnforcement\)\s*\{\s*\$sessionGuard') 'existing installations are checked even when the service is stopped or missing'
Assert-That ($installerText.Contains('The installer did not stop the service or the Lock Screen and changed nothing')) 'the refusal says that nothing was changed'

"PASS: $script:checks checks"
