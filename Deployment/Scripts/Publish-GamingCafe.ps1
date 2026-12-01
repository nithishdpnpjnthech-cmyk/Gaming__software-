[CmdletBinding()]
param(
    [string]$OutputDirectory,
    [string]$DotNet = 'dotnet',
    [switch]$Offline
)

$ErrorActionPreference = 'Stop'
$root = (Resolve-Path (Join-Path $PSScriptRoot '../..')).Path
if (!$OutputDirectory) {
    $OutputDirectory = Join-Path $root ('.local/release-' + [Guid]::NewGuid().ToString('N'))
}
$output = (New-Item -ItemType Directory -Path $OutputDirectory -Force).FullName
$publishOptions = @('-c', 'Release', '-r', 'win-x64', '--self-contained', 'true')
if ($Offline) {
    $publishOptions += '-p:NuGetAudit=false'
}

function Publish-Project([string]$Project, [string]$Destination, [string[]]$AdditionalOptions = @()) {
    & $DotNet publish (Join-Path $root $Project) @publishOptions @AdditionalOptions -o (Join-Path $output $Destination)
    if ($LASTEXITCODE -ne 0) {
        throw "Publishing $Project failed with exit code $LASTEXITCODE."
    }
}

Publish-Project 'backend/GamingCafeApi' 'Server'
Publish-Project 'client/GamingCafeClientAgent' 'Agent' @(
    '-p:PublishSingleFile=true', '-p:IncludeNativeLibrariesForSelfExtract=true'
)
Publish-Project 'client/GamingCafeLockScreen' 'LockScreen'
$agentPayload = Join-Path $output 'Agent/GamingCafe.ClientAgent.exe'
Publish-Project 'client/GamingCafeAgentSetup' 'Setup' @("-p:AgentPayloadPath=$agentPayload")

Push-Location (Join-Path $root 'frontend/GamingCafeAdmin')
try {
    & npm.cmd run build
    if ($LASTEXITCODE -ne 0) {
        throw "Building the React dashboard failed with exit code $LASTEXITCODE."
    }
    Copy-Item -LiteralPath 'dist' -Destination (Join-Path $output 'Admin') -Recurse -Force
    Copy-Item -LiteralPath 'dist' -Destination (Join-Path $output 'Server/wwwroot') -Recurse -Force
} finally {
    Pop-Location
}

foreach ($folder in @('Scripts', 'Templates', 'Firewall')) {
    Copy-Item -LiteralPath (Join-Path $root "Deployment/$folder") -Destination $output -Recurse -Force
}
Copy-Item -LiteralPath (Join-Path $root 'Deployment/Templates/appsettings.template.json') -Destination (Join-Path $output 'Server')
$databaseOutput = New-Item -ItemType Directory -Path (Join-Path $output 'Database') -Force
foreach ($folder in @('Scripts', 'Seeds')) {
    Copy-Item -LiteralPath (Join-Path $root "Database/$folder") -Destination $databaseOutput.FullName -Recurse -Force
}

Write-Host "Release files published to $output"
