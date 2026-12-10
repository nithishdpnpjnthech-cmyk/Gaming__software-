<#
.SYNOPSIS
    Summarises .trx test results and states skipped tests explicitly.
.DESCRIPTION
    Reads every .trx file under -Path, prints passed / failed / SKIPPED counts per file and the name of every
    skipped or failing test, and appends a markdown table to $env:GITHUB_STEP_SUMMARY when it is set.
    A skipped test is never counted as a pass. Exits 1 when any test failed (unless -AllowFailures) or when
    no results were found, so a run that executed nothing cannot look green.
#>
[CmdletBinding()]
param(
    [Parameter(Mandatory = $true)][string]$Path,
    [string]$Title = 'Test results',
    [switch]$AllowFailures
)

Set-StrictMode -Version Latest
$ErrorActionPreference = 'Stop'

$files = @(Get-ChildItem -LiteralPath $Path -Filter *.trx -Recurse -ErrorAction SilentlyContinue)
if ($files.Count -eq 0) { Write-Host "::error::No .trx files found under '$Path'."; exit 1 }

$md = New-Object System.Collections.Generic.List[string]
$md.Add("### $Title")
$md.Add('')
$md.Add('| Result file | Passed | Failed | SKIPPED | Total |')
$md.Add('|---|---:|---:|---:|---:|')
$failedTotal = 0; $skippedTotal = 0; $passedTotal = 0
$skippedNames = New-Object System.Collections.Generic.List[string]
$failedNames = New-Object System.Collections.Generic.List[string]

foreach ($file in $files) {
    [xml]$trx = Get-Content -LiteralPath $file.FullName -Raw
    $ns = New-Object System.Xml.XmlNamespaceManager($trx.NameTable)
    $ns.AddNamespace('t', 'http://microsoft.com/schemas/VisualStudio/TeamTest/2010')
    $results = @($trx.SelectNodes('//t:UnitTestResult', $ns))
    $passed = @($results | Where-Object { $_.outcome -eq 'Passed' }).Count
    $failed = @($results | Where-Object { $_.outcome -eq 'Failed' })
    $skipped = @($results | Where-Object { $_.outcome -in @('NotExecuted', 'Skipped', 'Inconclusive') })
    foreach ($r in $failed) { $failedNames.Add("$($file.BaseName): $($r.testName)") }
    foreach ($r in $skipped) { $skippedNames.Add("$($file.BaseName): $($r.testName)") }
    $passedTotal += $passed; $failedTotal += $failed.Count; $skippedTotal += $skipped.Count
    $line = "$($file.Name): passed $passed, failed $($failed.Count), SKIPPED $($skipped.Count), total $($results.Count)"
    Write-Host $line
    $md.Add("| $($file.Name) | $passed | $($failed.Count) | $($skipped.Count) | $($results.Count) |")
}

Write-Host "TOTAL: passed $passedTotal, failed $failedTotal, SKIPPED $skippedTotal"
if ($failedNames.Count) { Write-Host 'FAILED tests:'; $failedNames | ForEach-Object { Write-Host "  $_" } }
if ($skippedNames.Count) { Write-Host 'SKIPPED tests (not run, not counted as passed):'; $skippedNames | ForEach-Object { Write-Host "  $_" } }

$md.Add('')
$md.Add("**Total: $passedTotal passed, $failedTotal failed, $skippedTotal SKIPPED**")
if ($failedNames.Count) { $md.Add(''); $md.Add('<details open><summary>Failed tests</summary>'); $md.Add(''); $failedNames | ForEach-Object { $md.Add("- $_") }; $md.Add(''); $md.Add('</details>') }
if ($skippedNames.Count) { $md.Add(''); $md.Add("<details><summary>SKIPPED tests ($($skippedNames.Count)) - not run</summary>"); $md.Add(''); $skippedNames | ForEach-Object { $md.Add("- $_") }; $md.Add(''); $md.Add('</details>') }
if ($env:GITHUB_STEP_SUMMARY) { Add-Content -LiteralPath $env:GITHUB_STEP_SUMMARY -Value ($md -join [Environment]::NewLine) -Encoding utf8 }

if ($failedTotal -gt 0 -and -not $AllowFailures) { exit 1 }
exit 0
