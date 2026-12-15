<#
.SYNOPSIS
    Builds the single-file self-contained GamingCafe.ClientSetup.exe installer with embedded Agent, LockScreen, Scripts, and Configuration payload.
#>
[CmdletBinding()]
param(
    [string]$OutputDirectory,
    [string]$ServerPublicCertificatePath,
    [switch]$NoRestore,
    # Fourth Client version part (Client\Directory.Build.props GcmsBuildRevision); use the release candidate's number.
    [ValidateRange(0, 65534)][int]$BuildRevision = 0
)

Set-StrictMode -Version Latest
$ErrorActionPreference = 'Stop'

$repoRoot = Split-Path -Parent (Split-Path -Parent (Split-Path -Parent $PSScriptRoot))
$outDir = if ($OutputDirectory) { [IO.Path]::GetFullPath($OutputDirectory) } else { Join-Path $repoRoot 'Release\ClientSetup' }
New-Item -ItemType Directory -Path $outDir -Force | Out-Null

$scratch = Join-Path ([IO.Path]::GetTempPath()) ("gcms-clientsetup-" + [Guid]::NewGuid().ToString('N'))
$payloadRoot = Join-Path $scratch 'Payload'
$agentOut = Join-Path $payloadRoot 'Agent'
$lockOut = Join-Path $payloadRoot 'LockScreen'
$scriptsOut = Join-Path $payloadRoot 'Scripts'
$configOut = Join-Path $payloadRoot 'Configuration'
New-Item -ItemType Directory -Path $agentOut, $lockOut, $scriptsOut, $configOut -Force | Out-Null

function Invoke-DotnetPublish {
    param([string[]]$Arguments)
    & dotnet @Arguments
    if ($LASTEXITCODE -ne 0) { throw "dotnet publish failed for: $($Arguments -join ' ')" }
}

$extraFlags = @("-p:GcmsBuildRevision=$BuildRevision") + $(if ($NoRestore) { @('--no-restore') } else { @() })
if ($ServerPublicCertificatePath) {
    $ServerPublicCertificatePath = [IO.Path]::GetFullPath($ServerPublicCertificatePath)
    if (-not (Test-Path -LiteralPath $ServerPublicCertificatePath -PathType Leaf) -or
        [IO.Path]::GetExtension($ServerPublicCertificatePath) -ine '.cer') {
        throw 'ServerPublicCertificatePath must reference an existing public .cer file.'
    }
}

try {
    Write-Host 'Publishing GamingCafe.ClientAgent (win-x64 self-contained single-file)...' -ForegroundColor Cyan
    $agentArgs = @('publish', (Join-Path $repoRoot 'Client\Agent\GamingCafe.ClientAgent.csproj'),
        '-c', 'Release', '-r', 'win-x64', '--self-contained', 'true') + $extraFlags + @(
        '-p:PublishSingleFile=true', '-p:DebugType=None', '-p:DebugSymbols=false', '-m:1', '-p:NuGetAudit=false', '-o', $agentOut)
    Invoke-DotnetPublish -Arguments $agentArgs

    Write-Host 'Publishing GamingCafe.LockScreen (win-x64 self-contained)...' -ForegroundColor Cyan
    $lockArgs = @('publish', (Join-Path $repoRoot 'Client\LockScreen\GamingCafe.LockScreen.csproj'),
        '-c', 'Release', '-r', 'win-x64', '--self-contained', 'true') + $extraFlags + @(
        '-p:PublishSingleFile=false', '-p:DebugType=None', '-p:DebugSymbols=false', '-m:1', '-p:NuGetAudit=false', '-o', $lockOut)
    Invoke-DotnetPublish -Arguments $lockArgs

    foreach ($script in @(
        'Install-ClientSuite.ps1',
        'Uninstall-ClientSuite.ps1',
        'Apply-LockScreenHardening.ps1',
        'Apply-GamingPCPolicy.ps1',
        'Restore-GamingPCPolicy.ps1',
        'Set-AgentEndpoint.ps1',
        'Repair-AgentEnrollment.ps1',
        'Set-GcmsCustomerShellRestrictions.ps1')) {
        Copy-Item -LiteralPath (Join-Path $repoRoot "Scripts\Deployment\Scripts\$script") -Destination (Join-Path $scriptsOut $script) -Force
    }
    Copy-Item -LiteralPath (Join-Path $repoRoot 'Scripts\Deployment\Templates\agent_config.template.json') -Destination (Join-Path $configOut 'agent_config.template.json') -Force

    $payloadZip = Join-Path $scratch 'ClientPayload.zip'
    Add-Type -AssemblyName System.IO.Compression.FileSystem
    if (Test-Path -LiteralPath $payloadZip) { Remove-Item -LiteralPath $payloadZip -Force }
    [System.IO.Compression.ZipFile]::CreateFromDirectory($payloadRoot, $payloadZip, [System.IO.Compression.CompressionLevel]::Optimal, $false)

    Write-Host 'Publishing single-file GamingCafe.ClientSetup.exe with embedded payload...' -ForegroundColor Cyan
    $setupArgs = @('publish', (Join-Path $repoRoot 'Client\Setup\GamingCafe.AgentSetup.csproj'),
        '-c', 'Release', '-r', 'win-x64', '--self-contained', 'true') + $extraFlags + @(
        '-p:PublishSingleFile=true', '-p:DebugType=None', '-p:DebugSymbols=false',
        "-p:ClientPayloadZip=$payloadZip", "-p:ServerPublicCertificatePath=$ServerPublicCertificatePath", '-m:1', '-p:NuGetAudit=false', '-o', $outDir)
    Invoke-DotnetPublish -Arguments $setupArgs

    $setupDefault = Join-Path $outDir 'GamingCafeAgentSetup-x64.exe'
    $unifiedExe = Join-Path $outDir 'GamingCafe.ClientSetup.exe'
    if (-not (Test-Path -LiteralPath $setupDefault)) { throw "Missing setup executable: $setupDefault" }
    Copy-Item -LiteralPath $setupDefault -Destination $unifiedExe -Force

    $hash = (Get-FileHash -LiteralPath $unifiedExe -Algorithm SHA256).Hash
    Set-Content -LiteralPath (Join-Path $outDir 'GamingCafe.ClientSetup.exe.sha256') -Value "$hash  GamingCafe.ClientSetup.exe" -Encoding ASCII
    Write-Host "[OK] Built single-file installer: $unifiedExe (SHA-256: $hash)" -ForegroundColor Green
}
finally {
    if (Test-Path -LiteralPath $scratch) {
        Remove-Item -LiteralPath $scratch -Recurse -Force -ErrorAction SilentlyContinue
    }
}
