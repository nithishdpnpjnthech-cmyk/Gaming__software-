# Static check: no script reads a variable that it never assigns, declares as a parameter or binds in a loop.
#
# Every deployment script runs under Set-StrictMode -Version Latest, where reading an unset variable is a runtime error, but only
# on the code path that reaches it. Backup-Database.ps1 shipped with `$safeDb` (a leftover name) in its very first database check,
# so it failed on every run and no backup could be taken; no test noticed because nothing executed that path without a server.
# This lint needs no server. It is deliberately simple (a name is "assigned" if it is assigned, bound or declared anywhere in the
# file), so it cannot prove scripts correct, but it catches the typo class that cost a backup script.
$ErrorActionPreference = 'Stop'
Set-StrictMode -Version Latest

$repoRoot = (Resolve-Path (Join-Path $PSScriptRoot '..\..')).Path

$automaticVariables = @(
    '_', 'args', 'input', 'this', 'true', 'false', 'null', 'PSScriptRoot', 'PSCommandPath', 'LASTEXITCODE', 'MyInvocation', 'PSCmdlet',
    'PSBoundParameters', 'Error', 'ErrorActionPreference', 'WarningPreference', 'VerbosePreference', 'ProgressPreference',
    'InformationPreference', 'ConfirmPreference', 'DebugPreference', 'WhatIfPreference', 'PSVersionTable', 'Host', 'HOME', 'PWD', 'PID',
    'ExecutionContext', 'Matches', 'IsWindows', 'IsLinux', 'IsMacOS', 'OutputEncoding', 'PSItem', 'StackTrace', 'ShellId', 'Profile',
    'PSCulture', 'PSUICulture', 'NestedPromptLevel', 'foreach', 'switch', 'PSDefaultParameterValues', 'PSHOME', 'PSEdition', 'OFS',
    'Event', 'EventArgs', 'EventSubscriber', 'Sender', 'SourceEventArgs', 'SourceArgs', '?', '^', '$')
$scopePrefix = '^(script|global|local|private|using|variable):'

function Get-UnassignedVariableRead([string]$Path) {
    $tokens = $null; $errors = $null
    $ast = [System.Management.Automation.Language.Parser]::ParseFile($Path, [ref]$tokens, [ref]$errors)
    if ($errors.Count -gt 0) { throw "Parse error in ${Path}: $($errors[0].Message)" }

    $assigned = New-Object 'System.Collections.Generic.HashSet[string]' ([StringComparer]::OrdinalIgnoreCase)
    $addName = { param([string]$name) [void]$assigned.Add(($name -replace $scopePrefix, '')) }
    $addTarget = $null
    $addTarget = {
        param($node)
        if ($node -is [System.Management.Automation.Language.VariableExpressionAst]) { & $addName $node.VariablePath.UserPath }
        elseif ($node -is [System.Management.Automation.Language.ConvertExpressionAst]) { & $addTarget $node.Child }
        elseif ($node -is [System.Management.Automation.Language.ArrayLiteralAst]) { foreach ($element in $node.Elements) { & $addTarget $element } }
        elseif ($node -is [System.Management.Automation.Language.ParenExpressionAst]) { & $addTarget $node.Pipeline }
    }

    foreach ($parameter in $ast.FindAll({ param($n) $n -is [System.Management.Automation.Language.ParameterAst] }, $true)) { & $addName $parameter.Name.VariablePath.UserPath }
    foreach ($loop in $ast.FindAll({ param($n) $n -is [System.Management.Automation.Language.ForEachStatementAst] }, $true)) { & $addName $loop.Variable.VariablePath.UserPath }
    foreach ($assignment in $ast.FindAll({ param($n) $n -is [System.Management.Automation.Language.AssignmentStatementAst] }, $true)) { & $addTarget $assignment.Left }
    # [ref]$x passes the variable out (for example Parser.ParseFile(..., [ref]$tokens, [ref]$errors))
    foreach ($reference in $ast.FindAll({ param($n) $n -is [System.Management.Automation.Language.ConvertExpressionAst] -and $n.Type.TypeName.Name -eq 'ref' }, $true)) { & $addTarget $reference.Child }
    # -OutVariable name and friends, written either as -OutVariable:name or -OutVariable name
    foreach ($command in $ast.FindAll({ param($n) $n -is [System.Management.Automation.Language.CommandAst] }, $true)) {
        $elements = @($command.CommandElements)
        for ($i = 0; $i -lt $elements.Count; $i++) {
            $element = $elements[$i]
            if ($element -isnot [System.Management.Automation.Language.CommandParameterAst]) { continue }
            if ($element.ParameterName -notmatch '^(OutVariable|ErrorVariable|WarningVariable|InformationVariable|PipelineVariable|OV|EV|WV|IV|PV)$') { continue }
            if ($element.Argument) { & $addName $element.Argument.Extent.Text }
            elseif ($i + 1 -lt $elements.Count) { & $addName $elements[$i + 1].Extent.Text.TrimStart('+') }
        }
    }

    $reported = @{}
    foreach ($read in $ast.FindAll({ param($n) $n -is [System.Management.Automation.Language.VariableExpressionAst] }, $true)) {
        if ($read.VariablePath.IsDriveQualified) { continue }   # $env:NAME, $function:name, ...
        $name = $read.VariablePath.UserPath -replace $scopePrefix, ''
        if ($automaticVariables -contains $name -or $assigned.Contains($name) -or $reported.ContainsKey($name)) { continue }
        $reported[$name] = $true
        [pscustomobject]@{ Name = $name; Line = $read.Extent.StartLineNumber }
    }
}

function Assert-True([bool]$Condition, [string]$Name) {
    if (-not $Condition) { throw "FAILED: $Name" }
    Write-Host "PASS $Name"
}

# --- 1. The lint itself: it must flag a typo'd name and stay quiet on every construct the real scripts use -----------------
$probeDir = Join-Path ([IO.Path]::GetTempPath()) ("gcms_lint_" + [guid]::NewGuid().ToString('N'))
New-Item -ItemType Directory -Path $probeDir | Out-Null
try {
    $typo = Join-Path $probeDir 'typo.ps1'
    Set-Content -LiteralPath $typo -Encoding ASCII -Value @'
param([string]$DatabaseName)
Set-StrictMode -Version Latest
$actual = & psql -d $safeDb -c "select 1"
if ($actual -cne $safeDb) { throw "wrong database $DatabaseName" }
'@
    $hits = @(Get-UnassignedVariableRead $typo)
    Assert-True ($hits.Count -eq 1 -and $hits[0].Name -eq 'safeDb' -and $hits[0].Line -eq 3) 'lint flags a variable that is read but never assigned (the Backup-Database.ps1 bug), once, at its first read'

    $clean = Join-Path $probeDir 'clean.ps1'
    Set-Content -LiteralPath $clean -Encoding ASCII -Value @'
[CmdletBinding()]
param([Parameter(Mandatory = $true)][string]$Name, [switch]$Force, [string]$Mode = "a")
Set-StrictMode -Version Latest
function Get-Thing([string]$Item, [int]$Count = 1) { return "$Item$Count" }
$script:counter = 0
$a, $b = 1, 2
[string]$typed = "x"
foreach ($file in @('1', '2')) { $script:counter += [int]$file; Write-Host "$file $using:Name" }
$tokens = $null; $errors = $null
[void][System.Management.Automation.Language.Parser]::ParseFile($PSCommandPath, [ref]$tokens, [ref]$errors)
Get-ChildItem . | ForEach-Object { $_.Name } | Where-Object { $_ -ne $Name }
Get-Process -OutVariable procs | Out-Null
@($procs).Count + $a + $b + $script:counter
$env:SOMETHING = "$typed $PSScriptRoot $Mode $Force $LASTEXITCODE $($MyInvocation.MyCommand.Name) $PSHOME $($args.Count)"
$splat = @{ Path = '.' }; Get-Item @splat
try { throw 'x' } catch { Write-Host $_.Exception.Message }
'@
    $hits = @(Get-UnassignedVariableRead $clean)
    Assert-True ($hits.Count -eq 0) ("lint stays quiet on parameters, foreach, multiple assignment, typed assignment, [ref], -OutVariable, splatting, scope prefixes and automatic variables" + $(if ($hits.Count) { " (flagged: $($hits.Name -join ', '))" } else { '' }))
}
finally { Remove-Item -LiteralPath $probeDir -Recurse -Force -ErrorAction SilentlyContinue }

# --- 2. Every tracked script ---------------------------------------------------------------------------------------------
$scriptFiles = @(Get-ChildItem -LiteralPath (Join-Path $repoRoot 'Scripts') -Recurse -Filter *.ps1 -File) +
               @(Get-ChildItem -LiteralPath (Join-Path $repoRoot 'Client\Tests') -Recurse -Filter *.ps1 -File)
Assert-True ($scriptFiles.Count -ge 40) "found the scripts to check ($($scriptFiles.Count) files)"
$problems = @()
foreach ($file in $scriptFiles) {
    foreach ($hit in @(Get-UnassignedVariableRead $file.FullName)) {
        $problems += "{0}:{1}  `${2}" -f $file.FullName.Substring($repoRoot.Length + 1), $hit.Line, $hit.Name
    }
}
if ($problems.Count -gt 0) { $problems | ForEach-Object { Write-Host "UNASSIGNED $_" }; throw "FAILED: $($problems.Count) script(s) read a variable that is never assigned (under StrictMode this throws when the line runs)." }
Write-Host "PASS no script reads a variable that it never assigns ($($scriptFiles.Count) files checked)"
