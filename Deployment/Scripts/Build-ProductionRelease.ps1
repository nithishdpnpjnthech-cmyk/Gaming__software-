<#
.SYNOPSIS
    Builds a new, self-contained Windows x64 release. Existing release directories are never reused.
#>
[CmdletBinding()]
param([string]$OutputDirectory)

Set-StrictMode -Version Latest
$ErrorActionPreference = "Stop"

$repoRoot = Split-Path -Parent (Split-Path -Parent $PSScriptRoot)
$releaseRoot = if ($OutputDirectory) {
    [IO.Path]::GetFullPath($OutputDirectory)
} else {
    Join-Path $repoRoot ("Release\GamingCafe-Production-" + (Get-Date -Format 'yyyyMMdd-HHmmss'))
}
if (Test-Path $releaseRoot) { throw "Output directory already exists: $releaseRoot. Choose a new directory to preserve existing releases." }
$serverOut = Join-Path $releaseRoot "Server"
$clientOut = Join-Path $releaseRoot "Client"
$dotnet = "dotnet"

$sdkInfo = & $dotnet --list-sdks 2>$null
if ($LASTEXITCODE -ne 0 -or -not ($sdkInfo | Where-Object { $_ -match '^10\.' })) {
    throw "A .NET 10 SDK is required to publish this net10.0 solution. Install the SDK on the controlled build host and run this script again."
}

# 1. Build React Admin Dashboard
Push-Location (Join-Path $repoRoot "frontend\GamingCafeAdmin")
npm run build
if ($LASTEXITCODE -ne 0) { Pop-Location; throw "Frontend build failed." }
Pop-Location

# 2. Publish Server (win-x64 self-contained) + copy frontend dist to wwwroot
New-Item -ItemType Directory -Path $serverOut -Force | Out-Null
& $dotnet publish (Join-Path $repoRoot "backend\GamingCafeApi\GamingCafe.Api.csproj") -c Release -r win-x64 --self-contained true -p:DebugType=None -p:DebugSymbols=false -m:1 -o $serverOut
if ($LASTEXITCODE -ne 0) { throw "Server publish failed." }

$wwwroot = Join-Path $serverOut "wwwroot"
New-Item -ItemType Directory -Path $wwwroot -Force | Out-Null
Copy-Item (Join-Path $repoRoot "frontend\GamingCafeAdmin\dist\*") $wwwroot -Recurse -Force
Copy-Item (Join-Path $repoRoot "Database") (Join-Path $serverOut "Database") -Recurse -Force
# The development seed contains a known default administrator password.
$developmentSeed = Join-Path $serverOut "Database\Seeds\02_seeds.sql"
if (Test-Path -LiteralPath $developmentSeed) { Remove-Item -LiteralPath $developmentSeed }
# The legacy draft 03 conflicts with the current 04 business schema.
$legacySchema = Join-Path $serverOut "Database\Scripts\03_session_schema.sql"
if (Test-Path -LiteralPath $legacySchema) { Remove-Item -LiteralPath $legacySchema }
$developmentSettings = Join-Path $serverOut "appsettings.Development.json"
if (Test-Path -LiteralPath $developmentSettings) { Remove-Item -LiteralPath $developmentSettings }
New-Item -ItemType Directory -Path (Join-Path $serverOut "Scripts") -Force | Out-Null
foreach ($script in @("Install-Server.ps1", "Start-Server.ps1", "Stop-Server.ps1", "Configure-LanTls.ps1", "Test-LanCertificate.ps1", "Backup-Database.ps1", "Restore-Database.ps1", "DatabaseTargetGuard.ps1")) {
    Copy-Item (Join-Path $repoRoot "Deployment\Scripts\$script") (Join-Path $serverOut "Scripts")
}
Copy-Item (Join-Path $repoRoot "Deployment\Firewall") (Join-Path $serverOut "Firewall") -Recurse -Force
Copy-Item (Join-Path $repoRoot "Deployment\Templates") (Join-Path $serverOut "Templates") -Recurse -Force
New-Item -ItemType Directory -Path (Join-Path $serverOut "Configuration"), (Join-Path $serverOut "Logs") -Force | Out-Null
Copy-Item (Join-Path $repoRoot "Deployment\Templates\appsettings.template.json") (Join-Path $serverOut "Configuration\appsettings.template.json") -Force

# Explicit operator-run schema migration bundle. The application never applies migrations at startup.
# EF tooling needs a syntactically valid provider connection but this build operation does not
# connect to it. Do not let a production password leak into a build environment.
$priorMigrationConnection = $env:GAMINGCAFE_MIGRATIONS_CONNECTION
if ([string]::IsNullOrWhiteSpace($priorMigrationConnection)) {
    $env:GAMINGCAFE_MIGRATIONS_CONNECTION = "Host=build-metadata.invalid;Database=gamingcafe_schema;Username=build"
}
try {
    & $dotnet ef migrations bundle --project (Join-Path $repoRoot "backend\GamingCafeApi\GamingCafe.Api.csproj") --configuration Release --self-contained -r win-x64 --output (Join-Path $serverOut "GamingCafe.Migrations.exe") --force
    if ($LASTEXITCODE -ne 0) { throw "EF Core migration bundle failed." }
}
finally {
    if ($null -eq $priorMigrationConnection) { Remove-Item Env:GAMINGCAFE_MIGRATIONS_CONNECTION -ErrorAction SilentlyContinue }
    else { $env:GAMINGCAFE_MIGRATIONS_CONNECTION = $priorMigrationConnection }
}
Copy-Item (Join-Path $repoRoot "Deployment\Scripts\Apply-Migrations.ps1") (Join-Path $serverOut "Scripts") -Force

$documentationOut = Join-Path $releaseRoot "Documentation"
New-Item -ItemType Directory -Path $documentationOut -Force | Out-Null
foreach ($document in @(
    "PROJECT_PRODUCTION_AUDIT.md",
    "PRODUCTION_BUG_FIX_REPORT.md",
    "TWO_PC_INSTALLATION_GUIDE.md",
    "DEVICE_REGISTRATION_AND_HANDSHAKE_REPORT.md",
    "HEARTBEAT_AND_CONNECTION_TEST_REPORT.md",
    "DATABASE_MIGRATION_VERIFICATION.md",
    "SECURITY_AUDIT_REPORT.md",
    "LAN_IP_AND_TLS_CONFIGURATION_GUIDE.md",
    "RELEASE_BUILD_REPORT.md",
    "TWO_PC_ACCEPTANCE_CHECKLIST.md",
    "FINAL_TWO_PC_VERIFICATION_REPORT.md",
    "Gaming_Cafe_System_Installation_and_Execution_Guide.docx")) {
    $source = Join-Path $repoRoot "Documentation\Project\$document"
    if (-not (Test-Path -LiteralPath $source)) { throw "Required release documentation is missing: $source" }
    Copy-Item -LiteralPath $source -Destination $documentationOut -Force
}

# 3. Publish Client Suite (Agent, LockScreen, AgentSetup)
New-Item -ItemType Directory -Path (Join-Path $clientOut "Agent"), (Join-Path $clientOut "LockScreen"), (Join-Path $clientOut "Setup"), (Join-Path $clientOut "Scripts"), (Join-Path $clientOut "Configuration") -Force | Out-Null
$agentPublishDir = Join-Path $clientOut "Agent"
& $dotnet publish (Join-Path $repoRoot "client\GamingCafeClientAgent\GamingCafe.ClientAgent.csproj") -c Release -r win-x64 --self-contained true -p:PublishSingleFile=true -p:DebugType=None -p:DebugSymbols=false -m:1 -o $agentPublishDir
if ($LASTEXITCODE -ne 0) { throw "ClientAgent publish failed." }

& $dotnet publish (Join-Path $repoRoot "client\GamingCafeLockScreen\GamingCafe.LockScreen.csproj") -c Release -r win-x64 --self-contained true -p:PublishSingleFile=false -p:DebugType=None -p:DebugSymbols=false -m:1 -o (Join-Path $clientOut "LockScreen")
if ($LASTEXITCODE -ne 0) { throw "LockScreen publish failed." }

& $dotnet publish (Join-Path $repoRoot "client\GamingCafeAgentSetup\GamingCafe.AgentSetup.csproj") -c Release -r win-x64 --self-contained true -p:PublishSingleFile=true -p:DebugType=None -p:DebugSymbols=false -p:AgentPayloadPath="$agentPublishDir\GamingCafe.ClientAgent.exe" -m:1 -o (Join-Path $clientOut "Setup")
if ($LASTEXITCODE -ne 0) { throw "AgentSetup publish failed." }
Copy-Item (Join-Path $repoRoot "Deployment\Scripts\Install-ClientSuite.ps1") (Join-Path $clientOut "Scripts\") -Force
Copy-Item (Join-Path $repoRoot "Deployment\Scripts\Uninstall-ClientSuite.ps1") (Join-Path $clientOut "Scripts\") -Force
Copy-Item (Join-Path $repoRoot "Deployment\Scripts\Apply-LockScreenHardening.ps1") (Join-Path $clientOut "Scripts\") -Force
Copy-Item (Join-Path $repoRoot "Deployment\Templates\agent_config.template.json") (Join-Path $clientOut "Configuration\agent_config.template.json") -Force

# The Agent must receive only its production configuration. Do not distribute a
# development environment file even when it contains no credentials.
Get-ChildItem -LiteralPath $clientOut -Recurse -File -Filter "appsettings.Development.json" |
    ForEach-Object { Remove-Item -LiteralPath $_.FullName -Force }

$requiredArtifacts = @(
    (Join-Path $serverOut "GamingCafe.Api.exe"),
    (Join-Path $serverOut "GamingCafe.Migrations.exe"),
    (Join-Path $clientOut "Agent\GamingCafe.ClientAgent.exe"),
    (Join-Path $clientOut "LockScreen\GamingCafe.LockScreen.exe"),
    (Join-Path $clientOut "Setup\GamingCafeAgentSetup-x64.exe")
)
$missingArtifacts = $requiredArtifacts | Where-Object { -not (Test-Path -LiteralPath $_) }
if ($missingArtifacts) { throw "Release is incomplete. Missing: $($missingArtifacts -join ', ')" }

$requiredFiles = @('Server\Scripts\DatabaseTargetGuard.ps1', 'Server\Scripts\Apply-Migrations.ps1',
    'Server\Scripts\Backup-Database.ps1', 'Server\Scripts\Restore-Database.ps1',
    'Server\Scripts\Test-LanCertificate.ps1', 'Server\Firewall\Configure-Firewall.ps1',
    'Server\Database\Scripts\11_command_lifecycle.sql', 'Server\Database\Scripts\12_command_observation.sql',
    'Client\LockScreen\GamingCafe.LockScreen.dll', 'Client\LockScreen\GamingCafe.LockScreen.runtimeconfig.json',
    'Client\LockScreen\GamingCafe.LockScreen.deps.json', 'Client\LockScreen\hostfxr.dll',
    'Client\Scripts\Install-ClientSuite.ps1', 'Client\Scripts\Apply-LockScreenHardening.ps1')
foreach ($path in $requiredFiles) {
    if (-not (Test-Path -LiteralPath (Join-Path $releaseRoot $path) -PathType Leaf)) { throw "Release is incomplete: $path" }
}
foreach ($script in Get-ChildItem -LiteralPath $releaseRoot -Recurse -File -Filter '*.ps1') {
    $tokens = $null; $parseErrors = $null
    [void][Management.Automation.Language.Parser]::ParseFile($script.FullName, [ref]$tokens, [ref]$parseErrors)
    if ($parseErrors.Count -gt 0) { throw "PowerShell syntax errors in $($script.FullName): $($parseErrors -join '; ')" }
    if (Select-String -LiteralPath $script.FullName -Pattern '^(<<<<<<< |=======\s*$|>>>>>>> )') { throw "Merge conflict marker in $($script.FullName)" }
}

foreach ($artifact in $requiredArtifacts) {
    $bytes = [System.IO.File]::ReadAllBytes($artifact)
    if ($bytes.Length -lt 64 -or $bytes[0] -ne 0x4D -or $bytes[1] -ne 0x5A) { throw "Not a PE executable: $artifact" }
    $peOffset = [BitConverter]::ToInt32($bytes, 0x3C)
    if ($peOffset -lt 0 -or $peOffset + 6 -ge $bytes.Length -or [BitConverter]::ToUInt16($bytes, $peOffset + 4) -ne 0x8664) {
        throw "Expected x64 executable architecture: $artifact"
    }
}

$forbiddenFiles = Get-ChildItem -LiteralPath $releaseRoot -Recurse -File |
    Where-Object { $_.Name -in @("02_seeds.sql", "appsettings.Development.json") }
if ($forbiddenFiles) { throw "Release contains forbidden development files: $($forbiddenFiles.FullName -join ', ')" }

$productionConfigFiles = @(
    Get-ChildItem -LiteralPath $serverOut -File -Filter 'appsettings*.json'
    Get-ChildItem -LiteralPath (Join-Path $clientOut 'Configuration') -File -Filter '*.json'
)
$forbiddenConfigContent = $productionConfigFiles | Select-String -Pattern 'localhost|Password=design|Password=postgres|BEGIN (RSA |EC )?PRIVATE KEY' -SimpleMatch -ErrorAction SilentlyContinue
if ($forbiddenConfigContent) { throw "Release configuration contains a development endpoint, credential, or private key: $($forbiddenConfigContent.Path -join ', ')" }

@"
# Gaming Cafe Server

Run `Scripts\\Install-Server.ps1` from an elevated PowerShell session, then apply migrations explicitly with `Scripts\\Apply-Migrations.ps1`. Read `..\\Documentation\\TWO_PC_INSTALLATION_GUIDE.md` before starting the server.
"@ | Set-Content -LiteralPath (Join-Path $serverOut "README.md") -Encoding utf8

@"
# Gaming Cafe Client

Copy this directory to the gaming PC. Trust the public server certificate first, then use `Scripts\\Install-ClientSuite.ps1 -ServerHost <server DNS name or LAN IP>`. The configuration template is in `Configuration\\agent_config.template.json`.
"@ | Set-Content -LiteralPath (Join-Path $clientOut "README.md") -Encoding utf8

@"
# Release notes

This package is generated only after self-contained server, Agent, Lock Screen, Setup Wizard and migration bundle publishing succeeds. Consult the verification report for release-gate evidence; do not treat a package as production accepted until the physical two-PC acceptance checklist is complete.
"@ | Set-Content -LiteralPath (Join-Path $releaseRoot "RELEASE_NOTES.md") -Encoding utf8
Copy-Item -LiteralPath (Join-Path $documentationOut "TWO_PC_INSTALLATION_GUIDE.md") -Destination (Join-Path $releaseRoot "INSTALLATION_GUIDE.md") -Force

# Checksums are generated only after every release artifact has been written.
Get-ChildItem -LiteralPath $releaseRoot -Recurse -File |
    Where-Object { $_.Name -ne "SHA256SUMS.txt" } |
    Sort-Object FullName |
    ForEach-Object {
        $hash = Get-FileHash -LiteralPath $_.FullName -Algorithm SHA256
        "$($hash.Hash) *$($_.FullName.Substring($releaseRoot.Length + 1))"
    } | Set-Content -LiteralPath (Join-Path $releaseRoot "SHA256SUMS.txt") -Encoding ascii

Get-Content -LiteralPath (Join-Path $releaseRoot "SHA256SUMS.txt") | ForEach-Object {
    if ($_ -notmatch '^([0-9A-F]{64}) \*(.+)$') { throw "Invalid checksum entry: $_" }
    $actual = (Get-FileHash -LiteralPath (Join-Path $releaseRoot $matches[2]) -Algorithm SHA256).Hash
    if ($actual -ne $matches[1]) { throw "Checksum verification failed: $($matches[2])" }
}

Write-Host "[OK] Release packages built under $releaseRoot" -ForegroundColor Green
