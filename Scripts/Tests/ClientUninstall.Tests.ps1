# Static checks for Uninstall-ClientSuite.ps1 (it needs elevation and a service, so it is read as text, never run).
Set-StrictMode -Version Latest
$ErrorActionPreference = 'Stop'
$path = (Resolve-Path (Join-Path $PSScriptRoot '..\Deployment\Scripts\Uninstall-ClientSuite.ps1')).Path
$text = [IO.File]::ReadAllText($path)
$checks = 0
function Assert-True([bool]$Condition, [string]$Message) { $script:checks++; if (-not $Condition) { throw "FAILED: $Message" } }

$tokens = $null; $errors = $null
[void][System.Management.Automation.Language.Parser]::ParseFile($path, [ref]$tokens, [ref]$errors)
Assert-True ($errors.Count -eq 0) 'the script parses'

# Data is preserved unless explicitly removed, with confirmation.
Assert-True ($text -match 'SupportsShouldProcess = \$true, ConfirmImpact = ''High''') 'removing data asks for confirmation'
Assert-True ($text -match 'if \(\$RemoveData -and \(Test-Path -LiteralPath \$dataDir\)\)') 'device data is only removed with -RemoveData'
Assert-True ($text -notmatch 'Remove-Item -Path \$dataDir') 'the whole GamingCafe data folder (shared with server data) is never deleted'
foreach ($kept in 'Certs', 'Backups', 'MigrationCredentials', 'DeploymentLogs') {
    Assert-True ($text -notmatch "'$kept'") "server data '$kept' is not in the removal list"
}
Assert-True ($text.Contains("Remove-ItemProperty -LiteralPath `$ledgerKey -Name 'KioskProtectionEnabled'")) 'removing the data also clears the protection ledger, so a reinstall cannot enforce an unlockable Lock Screen'

# A paid session is not cut off.
$guard = $text.IndexOf('--check-session-guard')
Assert-True ($guard -gt 0 -and $guard -lt $text.IndexOf('Stop-Service -Name $serviceName')) 'the session guard runs before the service is stopped'
Assert-True ($text -match '\$sessionGuard -ne 0 -and -not \$AllowSessionInterruption\)\s*\{\s*throw') 'an active or unknown session blocks the uninstall unless explicitly authorized'

"PASS: $checks uninstall checks"
