# Windows edition detection and the dedicated-client guard for kiosk policy. Static/functional, read-only: nothing is applied.
Set-StrictMode -Version Latest
$ErrorActionPreference = 'Stop'
$scripts = Join-Path $PSScriptRoot '..\Deployment\Scripts'
$checks = 0
function Assert-True([bool]$Condition, [string]$Message) { $script:checks++; if (-not $Condition) { throw "FAILED: $Message" } }

foreach ($name in 'Apply-LockScreenHardening.ps1', 'Apply-GamingPCPolicy.ps1') {
    $path = (Resolve-Path (Join-Path $scripts $name)).Path
    $tokens = $null; $errors = $null
    $ast = [System.Management.Automation.Language.Parser]::ParseFile($path, [ref]$tokens, [ref]$errors)
    Assert-True ($errors.Count -eq 0) "$name parses"
    $function = $ast.Find({ param($n) $n -is [System.Management.Automation.Language.FunctionDefinitionAst] -and $n.Name -eq 'Get-GcmsWindowsKioskCapability' }, $true)
    Assert-True ($null -ne $function) "$name detects the Windows edition"
    . ([scriptblock]::Create($function.Extent.Text))

    $homeEdition = Get-GcmsWindowsKioskCapability -EditionId 'CoreSingleLanguage'
    Assert-True ($homeEdition.IsHome -and $homeEdition.RegistryPolicies -and -not $homeEdition.AssignedAccess -and -not $homeEdition.AppLocker -and -not $homeEdition.ShellLauncher -and -not $homeEdition.KeyboardFilter) "$name : Home offers registry policies only"
    $pro = Get-GcmsWindowsKioskCapability -EditionId 'Professional'
    Assert-True ($pro.AssignedAccess -and -not $pro.AppLocker -and -not $pro.ShellLauncher) "$name : Pro offers Assigned Access, AppLocker enforcement is not assumed"
    foreach ($edition in 'Enterprise', 'Education', 'IoTEnterprise') {
        $e = Get-GcmsWindowsKioskCapability -EditionId $edition
        Assert-True ($e.AssignedAccess -and $e.AppLocker -and $e.ShellLauncher -and $e.KeyboardFilter) "$name : $edition offers every supported lockdown technology"
    }
    Assert-True ((Get-GcmsWindowsKioskCapability -EditionId $null).EditionId -eq 'Unknown') "$name : a missing edition is reported as unknown"

    $text = [IO.File]::ReadAllText($path)
    Assert-True ($text.Contains('[switch]$AllowOnServerHost') -and $text.Contains('(Test-GcmsServerHost)')) "$name refuses to run on the GCMS server unless explicitly overridden"
}

$policy = [IO.File]::ReadAllText((Resolve-Path (Join-Path $scripts 'Apply-GamingPCPolicy.ps1')).Path)
Assert-True ($policy -notmatch '(?m)^(?!\s*#)[^\r\n]*Start-Service[^\r\n]*-StartupType') 'AppLocker preparation uses a valid service command'
Assert-True ($policy -match '\$EnableAppLocker -and -not \$capability\.AppLocker\)\s*\{\s*throw') 'AppLocker is refused on editions that do not enforce it'
$guard = $policy.IndexOf('(Test-GcmsServerHost)')
Assert-True ($guard -gt 0 -and $guard -lt $policy.IndexOf('gaming-pc-policy-backup.json') -and $guard -lt $policy.IndexOf('Set-ItemProperty')) 'the host and edition checks run before anything is recorded or changed'

"PASS: $checks kiosk capability checks"
