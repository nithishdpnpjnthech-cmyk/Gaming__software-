<#
.SYNOPSIS
    Builds a new, self-contained Windows x64 release. Existing release directories are never reused.
#>
[CmdletBinding()]
param(
    [string]$OutputDirectory,
    # A human-readable version for this candidate (for example 1.0.1-rc1). It names the default output directory and is
    # recorded in RELEASE-MANIFEST.json and RELEASE_STATUS.md. It is a package label, not an assembly version stamp.
    [string]$ReleaseLabel,
    # Fourth Client version part (1.0.2.<BuildRevision>), so that candidates of the same release upgrade each other and an
    # older candidate is refused. Default: N from a label ending in -rcN; 1000 for a final label without a pre-release part.
    [ValidateRange(-1, 65534)][int]$BuildRevision = -1,
    [string]$ServerPublicCertificatePath,
    [string]$SiteServerHost,
    [ValidateRange(1, 65535)][int]$SiteServerPort = 5022,
    [string]$ExpectedServerCertificateSha256,
    # Use the certificate this server's Certificate Manager approved (ProgramData\GamingCafe\Certs): its host, port and
    # recorded SHA-256 become the site settings. SiteServerHost may still be given to name the server by hostname.
    [switch]$UseApprovedServerBinding,
    [string]$SigningCertificateThumbprint,
    [ValidateSet('None', 'Internal', 'Commercial')][string]$SigningMode = 'None',
    [ValidateSet('CurrentUser', 'LocalMachine')][string]$SigningStoreLocation = 'CurrentUser',
    [switch]$AuthorizeInternalSigningCertificateGeneration,
    [string]$TimestampUrl,
    # Enforces a signed release only after organizational signing has been configured.
    # Without it, the package is explicitly classified as an unsigned release candidate.
    [switch]$RequireAuthenticode
)

Set-StrictMode -Version Latest
$ErrorActionPreference = "Stop"
. (Join-Path $PSScriptRoot "ReleasePreflight.ps1")
. (Join-Path $PSScriptRoot 'Test-SitePublicCertificate.ps1')

if ($RequireAuthenticode -and $SigningMode -eq 'None') { throw 'Required signing needs Internal or Commercial signing mode.' }
if ($SigningMode -eq 'None' -and $SigningCertificateThumbprint) { throw 'Select a signing mode when specifying a certificate.' }
if ($SigningMode -eq 'Commercial' -and -not $SigningCertificateThumbprint) { throw 'Commercial signing needs an explicit approved certificate thumbprint.' }
if ($SigningMode -eq 'Internal' -and $SigningStoreLocation -ne 'CurrentUser') { throw 'Internal automatic certificate selection uses CurrentUser\My only.' }
if ($AuthorizeInternalSigningCertificateGeneration -and $SigningMode -ne 'Internal') { throw 'Internal key generation authorization applies only to Internal signing mode.' }
if ($TimestampUrl -and $SigningMode -eq 'None') { throw 'Timestamping requires a signing certificate.' }
function Sign-GcmsPhase {
    param([string[]]$Paths)
    if (-not $SigningCertificateThumbprint) { return }
    if ($Paths.Count -eq 0) { throw 'A required GCMS signing phase has no artifacts.' }
    $arguments = @{ LiteralPath = $Paths; CertificateThumbprint = $SigningCertificateThumbprint; StoreLocation = $SigningStoreLocation }
    if ($TimestampUrl) { $arguments.TimestampUrl = $TimestampUrl }
    & (Join-Path $PSScriptRoot 'Sign-GcmsReleaseArtifacts.ps1') @arguments
}

$repoRoot = Split-Path -Parent (Split-Path -Parent (Split-Path -Parent $PSScriptRoot))
if ($ReleaseLabel -and $ReleaseLabel -cnotmatch '^[0-9A-Za-z][0-9A-Za-z._-]{0,40}\z') {
    throw 'ReleaseLabel may contain only letters, digits, dot, underscore and hyphen (for example 1.0.1-rc1).'
}
if ($BuildRevision -lt 0) {
    $BuildRevision = if ($ReleaseLabel -match '-rc(\d{1,4})$') { [int]$Matches[1] }
        elseif ($ReleaseLabel -and $ReleaseLabel -match '^\d+\.\d+\.\d+$') { 1000 }
        else { 0 }
}
$clientRevisionFlag = "-p:GcmsBuildRevision=$BuildRevision"
$releaseRoot = if ($OutputDirectory) {
    [IO.Path]::GetFullPath($OutputDirectory)
} elseif ($ReleaseLabel) {
    Join-Path $repoRoot ("Release\GCMS-$ReleaseLabel-" + (Get-Date -Format 'yyyyMMdd-HHmmss'))
} else {
    Join-Path $repoRoot ("Release\GamingCafe-Production-" + (Get-Date -Format 'yyyyMMdd-HHmmss'))
}
if (Test-Path $releaseRoot) { throw "Output directory already exists: $releaseRoot. Choose a new directory to preserve existing releases." }
$releaseRoot = $releaseRoot.TrimEnd('\', '/')
$serverOut = Join-Path $releaseRoot "Server"
$clientOut = Join-Path $releaseRoot "Client"
$dotnet = "dotnet"
$apiProject = Join-Path $repoRoot "Backend\GamingCafe.Api.csproj"
$siteCertificateBytes = $null
$siteCertificatePin = $null
if ($UseApprovedServerBinding) {
    if ($ExpectedServerCertificateSha256 -or $ServerPublicCertificatePath) { throw 'UseApprovedServerBinding already selects the approved certificate and fingerprint; do not also pass them.' }
    $certDirectory = Join-Path $env:ProgramData 'GamingCafe\Certs'
    $bindingFile = Join-Path $certDirectory 'approved-lan-binding.json'
    if (-not (Test-Path -LiteralPath $bindingFile -PathType Leaf)) { throw 'No approved server certificate binding exists on this computer. Run Generate and Configure in the GCMS Server Certificate Manager first.' }
    $approvedBinding = Get-Content -LiteralPath $bindingFile -Raw | ConvertFrom-Json
    if ([string]$approvedBinding.Sha256 -cnotmatch '^[0-9A-F]{64}$') { throw 'The approved binding does not record a valid SHA-256 fingerprint.' }
    $storeCertificate = Get-Item -LiteralPath ('Cert:\LocalMachine\My\' + [string]$approvedBinding.Thumbprint) -ErrorAction SilentlyContinue
    if ($storeCertificate) {
        # On the server itself, the machine store is the independent source of truth for the pin.
        $storeSha = [Security.Cryptography.SHA256]::Create()
        try { $storeFingerprint = [BitConverter]::ToString($storeSha.ComputeHash($storeCertificate.RawData)).Replace('-','') } finally { $storeSha.Dispose() }
        if ($storeFingerprint -cne [string]$approvedBinding.Sha256) { throw 'The certificate in the machine store differs from the approved binding. Inspect it in the GCMS Server Certificate Manager.' }
    }
    if (-not $SiteServerHost) { $SiteServerHost = [string]$approvedBinding.IpAddress }
    elseif ($SiteServerHost -ine [string]$approvedBinding.IpAddress -and ([string]$approvedBinding.Host).Split('.')[0] -ine $SiteServerHost.Split('.')[0]) {
        throw 'SiteServerHost must be the approved server hostname or LAN IP address.'
    }
    $SiteServerPort = [int]$approvedBinding.Port
    $ExpectedServerCertificateSha256 = [string]$approvedBinding.Sha256
    $ServerPublicCertificatePath = Join-Path $certDirectory 'gcms-lan-server.cer'
}
if ($SiteServerHost -or $ServerPublicCertificatePath -or $ExpectedServerCertificateSha256) {
    if (-not $SiteServerHost -or -not $ExpectedServerCertificateSha256) {
        throw 'A site-specific installer requires SiteServerHost and an independently verified ExpectedServerCertificateSha256.'
    }
    if (-not $ServerPublicCertificatePath) { $ServerPublicCertificatePath = Join-Path $env:ProgramData 'GamingCafe\Certs\gcms-lan-server.cer' }
    $ServerPublicCertificatePath = [IO.Path]::GetFullPath($ServerPublicCertificatePath)
    if (-not (Test-Path -LiteralPath $ServerPublicCertificatePath -PathType Leaf) -or
        [IO.Path]::GetExtension($ServerPublicCertificatePath) -ine '.cer') {
        throw 'ServerPublicCertificatePath must reference an existing public .cer file.'
    }
    $siteCertificateBytes = [IO.File]::ReadAllBytes($ServerPublicCertificatePath)
    if ([Security.Cryptography.X509Certificates.X509Certificate2]::GetCertContentType($siteCertificateBytes) -ne [Security.Cryptography.X509Certificates.X509ContentType]::Cert) {
        throw 'Only a single public X.509 certificate may be embedded.'
    }
    $siteCertificate = New-Object Security.Cryptography.X509Certificates.X509Certificate2 -ArgumentList @(,$siteCertificateBytes)
    try {
        $siteCertificatePin = Assert-SitePublicCertificate -Certificate $siteCertificate -ServerHost $SiteServerHost -ExpectedSha256 $ExpectedServerCertificateSha256
        Assert-SiteCertificateChain -Certificate $siteCertificate
    }
    finally { $siteCertificate.Dispose() }
}

$sdkInfo = & { $ErrorActionPreference = "Continue"; & $dotnet --list-sdks 2>$null }
if ($LASTEXITCODE -ne 0 -or -not ($sdkInfo | Where-Object { $_ -match '^10\.' })) {
    throw "A .NET 10 SDK is required to publish this net10.0 solution. Install the SDK on the controlled build host and run this script again."
}
Push-Location $repoRoot
try {
    $efVersion = & { $ErrorActionPreference = "Continue"; & $dotnet ef --version 2>$null }
    if ($LASTEXITCODE -ne 0 -or -not ($efVersion -match '^10\.')) {
        throw "The .NET 10 EF CLI is required. Make dotnet-ef 10.x available on the controlled release build host."
    }
    $sdkVersion = & $dotnet --version
    if ($LASTEXITCODE -ne 0 -or $sdkVersion -notmatch '^10\.') {
        throw "The SDK selected for the repository must be .NET 10. Check global.json and the build host SDKs."
    }
    $source = Get-ReleaseSource -Repository $repoRoot -OutputDirectory $releaseRoot
}
finally { Pop-Location }

# Reserve a new directory without -Force so simultaneous release builds cannot
# write into the same output even if both passed the initial existence check.
try { New-Item -ItemType Directory -Path $releaseRoot | Out-Null }
catch { throw "Could not reserve '$releaseRoot'. Choose a new writable output directory. $($_.Exception.Message)" }

if ($SigningMode -eq 'Internal') {
    $publisherDirectory = Join-Path $releaseRoot 'Publisher'
    New-Item -ItemType Directory -Path $publisherDirectory | Out-Null
    $signingArguments = @{
        PublicCertificatePath = (Join-Path $publisherDirectory 'gcms-internal-signing.cer')
        ReuseOnly = (-not $AuthorizeInternalSigningCertificateGeneration)
        PassThru = $true
        Confirm = $false
    }
    if ($SigningCertificateThumbprint) { $signingArguments.ReuseThumbprint = $SigningCertificateThumbprint }
    $signingCertificate = & (Join-Path $PSScriptRoot 'New-GcmsCodeSigningCertificate.ps1') @signingArguments
    if (-not $signingCertificate -or -not $signingCertificate.Thumbprint) { throw 'Internal signing certificate selection failed.' }
    $SigningCertificateThumbprint = $signingCertificate.Thumbprint
    Write-Host 'Publisher trust must be established independently; this build does not import trust.'
}

$siteStaging = $null
$siteConnectionConfigPath = ''
if ($siteCertificateBytes) {
    $siteStaging = Join-Path $releaseRoot '.site-build'
    New-Item -ItemType Directory -Path $siteStaging | Out-Null
    # Freeze the bytes we verified so a later change to the input file cannot alter the installer.
    $ServerPublicCertificatePath = Join-Path $siteStaging 'server.cer'
    [IO.File]::WriteAllBytes($ServerPublicCertificatePath, $siteCertificateBytes)
    $siteConnectionConfigPath = Join-Path $siteStaging 'site.json'
    # The pin lets a validly signed installer provision this certificate without typing; an unsigned one still asks.
    $siteJson = [ordered]@{ serverHost = $SiteServerHost; serverPort = $SiteServerPort; serverCertificateSha256 = $siteCertificatePin } | ConvertTo-Json -Compress
    [IO.File]::WriteAllText($siteConnectionConfigPath, $siteJson, [Text.UTF8Encoding]::new($false))
}

# 1. Build React Admin Dashboard in this release's private staging directory. npm ci removes
# node_modules, so running it in the working tree can break a running development server.
$frontendStage = Join-Path $releaseRoot '.frontend-build'
& robocopy (Join-Path $repoRoot 'Frontend') $frontendStage /E /XD node_modules dist /R:1 /W:1 /NFL /NDL /NJH /NJS /NP
if ($LASTEXITCODE -ge 8) { throw "Could not stage frontend source (robocopy exit code $LASTEXITCODE)." }
Push-Location $frontendStage
try {
    npm.cmd ci
    if ($LASTEXITCODE -ne 0) { throw "Frontend dependency install (npm ci) failed." }
    npm.cmd run build
    if ($LASTEXITCODE -ne 0) { throw "Frontend build failed." }
} finally { Pop-Location }

# 2. Publish Server (win-x64 self-contained) + copy frontend dist to wwwroot
New-Item -ItemType Directory -Path $serverOut -Force | Out-Null
& $dotnet publish $apiProject -c Release -r win-x64 --self-contained true -p:DebugType=None -p:DebugSymbols=false -m:1 -o $serverOut
if ($LASTEXITCODE -ne 0) { throw "Server publish failed." }
& $dotnet publish (Join-Path $repoRoot 'Server\CertificateManager\GamingCafe.ServerCertificateManager.csproj') -c Release -r win-x64 --self-contained true -p:PublishSingleFile=true -p:IncludeNativeLibrariesForSelfExtract=true -p:DebugType=None -p:DebugSymbols=false -m:1 -o (Join-Path $serverOut 'CertificateManager')
if ($LASTEXITCODE -ne 0) { throw 'Server Certificate Manager publish failed.' }

$wwwroot = Join-Path $serverOut "wwwroot"
# Ship only what this build produced: drop whatever the publish step copied from Backend\wwwroot first.
if (Test-Path -LiteralPath $wwwroot) { Remove-Item -LiteralPath $wwwroot -Recurse -Force }
New-Item -ItemType Directory -Path $wwwroot -Force | Out-Null
Copy-Item (Join-Path $frontendStage "dist\*") $wwwroot -Recurse -Force
# The stage belongs to the newly created release directory. Check the resolved target before
# removing the temporary dependency tree so it cannot delete another directory.
$resolvedFrontendStage = (Resolve-Path -LiteralPath $frontendStage).Path
if ($resolvedFrontendStage -ne [IO.Path]::GetFullPath((Join-Path $releaseRoot '.frontend-build'))) {
    throw 'Unexpected frontend staging path; refusing to remove it.'
}
Remove-Item -LiteralPath $resolvedFrontendStage -Recurse -Force
$dbOut = Join-Path $serverOut "Database"
New-Item -ItemType Directory -Path (Join-Path $dbOut "Scripts"), (Join-Path $dbOut "Seeds") -Force | Out-Null
Copy-Item (Join-Path $repoRoot "Scripts\Database\Scripts\*") (Join-Path $dbOut "Scripts") -Recurse -Force
Copy-Item (Join-Path $repoRoot "Scripts\Database\Seeds\*") (Join-Path $dbOut "Seeds") -Recurse -Force
$dbReadme = Join-Path $repoRoot "Scripts\Database\README.md"
if (Test-Path -LiteralPath $dbReadme) { Copy-Item -LiteralPath $dbReadme -Destination $dbOut -Force }
# The development seed contains a known default administrator password.
$developmentSeed = Join-Path $serverOut "Database\Seeds\02_seeds.sql"
if (Test-Path -LiteralPath $developmentSeed) { Remove-Item -LiteralPath $developmentSeed }
# The legacy draft 03 conflicts with the current 04 business schema.
$legacySchema = Join-Path $serverOut "Database\Scripts\03_session_schema.sql"
if (Test-Path -LiteralPath $legacySchema) { Remove-Item -LiteralPath $legacySchema }
$developmentSettings = Join-Path $serverOut "appsettings.Development.json"
if (Test-Path -LiteralPath $developmentSettings) { Remove-Item -LiteralPath $developmentSettings }
New-Item -ItemType Directory -Path (Join-Path $serverOut "Scripts") -Force | Out-Null
foreach ($script in @("Install-Server.ps1", "Start-Server.ps1", "Stop-Server.ps1", "Configure-LanTls.ps1", "Test-LanCertificate.ps1", "Backup-Database.ps1", "Restore-Database.ps1", "Grant-ApplicationRole.ps1", "DatabaseTargetGuard.ps1")) {
    Copy-Item (Join-Path $repoRoot "Scripts\Deployment\Scripts\$script") (Join-Path $serverOut "Scripts")
}
Copy-Item (Join-Path $repoRoot "Scripts\Deployment\Firewall") (Join-Path $serverOut "Firewall") -Recurse -Force
Copy-Item (Join-Path $repoRoot "Scripts\Deployment\Templates") (Join-Path $serverOut "Templates") -Recurse -Force
New-Item -ItemType Directory -Path (Join-Path $serverOut "Configuration"), (Join-Path $serverOut "Logs") -Force | Out-Null
Copy-Item (Join-Path $repoRoot "Scripts\Deployment\Templates\appsettings.template.json") (Join-Path $serverOut "Configuration\appsettings.template.json") -Force
# Documented .env template for the installed Backend (copied as .env beside GamingCafe.Api.exe by the operator; never shipped as .env).
Copy-Item (Join-Path $repoRoot "Scripts\Deployment\Templates\gcms.server.env.example") (Join-Path $serverOut "Configuration\gcms.env.example") -Force
# Certificate lifecycle acceptance for a DISPOSABLE test machine (refuses to run where an approval already exists).
New-Item -ItemType Directory -Path (Join-Path $serverOut "AcceptanceTests") -Force | Out-Null
Copy-Item (Join-Path $repoRoot "Scripts\Tests\Manual\Invoke-CertificateLifecycleAcceptance.ps1") (Join-Path $serverOut "AcceptanceTests") -Force

# Explicit operator-run schema migration bundle. The application never applies migrations at startup.
# EF tooling needs a syntactically valid provider connection but this build operation does not
# connect to it. Do not let a production password leak into a build environment.
$priorMigrationConnection = $env:GAMINGCAFE_MIGRATIONS_CONNECTION
$scratch = Join-Path ([IO.Path]::GetTempPath()) ("gcms-release-" + [Guid]::NewGuid().ToString("N"))
New-Item -ItemType Directory -Path $scratch | Out-Null
Push-Location $repoRoot
try {
    $env:GAMINGCAFE_MIGRATIONS_CONNECTION = "Host=build-metadata.invalid;Database=gamingcafe_schema;Username=build"
    Assert-ReleaseMigrationResources -Dotnet $dotnet -ServerDirectory $serverOut -ScratchDirectory $scratch
    $offlineSql = Join-Path $scratch "migrations.sql"
    & $dotnet ef migrations script --project $apiProject --configuration Release --output $offlineSql
    if ($LASTEXITCODE -ne 0 -or !(Test-Path -LiteralPath $offlineSql -PathType Leaf)) {
        throw "EF could not generate offline migration SQL. Check the migration classes and embedded resources."
    }
    $migrationOrder = @(Test-ReleaseMigrationSql -SqlPath $offlineSql)
    & $dotnet ef migrations bundle --project $apiProject --configuration Release --self-contained -r win-x64 --output (Join-Path $serverOut "GamingCafe.Migrations.exe")
    if ($LASTEXITCODE -ne 0) { throw "EF Core migration bundle failed. Check the build output and win-x64 runtime dependencies." }
}
finally {
    Pop-Location
    if ($null -eq $priorMigrationConnection) { Remove-Item Env:GAMINGCAFE_MIGRATIONS_CONNECTION -ErrorAction SilentlyContinue }
    else { $env:GAMINGCAFE_MIGRATIONS_CONNECTION = $priorMigrationConnection }
    $resolvedScratch = (Resolve-Path -LiteralPath $scratch).Path
    if ($resolvedScratch -eq [IO.Path]::GetFullPath($scratch)) {
        Remove-Item -LiteralPath $resolvedScratch -Recurse -Force
    }
}
Copy-Item (Join-Path $repoRoot "Scripts\Deployment\Scripts\Apply-Migrations.ps1") (Join-Path $serverOut "Scripts") -Force

# Sign the server after publishing and migration bundling; no final checksum is produced yet.
$serverSigningTargets = @((Join-Path $serverOut 'GamingCafe.Api.exe'), (Join-Path $serverOut 'GamingCafe.Migrations.exe'), (Join-Path $serverOut 'CertificateManager\GCMS-Server-Certificate-Manager.exe'))
$serverSigningTargets += @(Get-ChildItem -LiteralPath $serverOut -File -Filter 'GamingCafe*.dll' | ForEach-Object { $_.FullName })
$serverSigningTargets += @(Get-ChildItem -LiteralPath (Join-Path $serverOut 'Scripts'), (Join-Path $serverOut 'Firewall'), (Join-Path $serverOut 'CertificateManager\Scripts') -Recurse -File -Filter '*.ps1' | ForEach-Object { $_.FullName })
Sign-GcmsPhase -Paths $serverSigningTargets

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
    "Gaming_Cafe_System_Installation_and_Execution_Guide.docx",
    "GCMS_Core_Stabilization_Report.docx",
    "GCMS_RC2_Release_Report.docx",
    "GCMS_RC4_TWO_PC_ACCEPTANCE.md",
    "GCMS_MASTER_IMPLEMENTATION_TRACKER.md")) {
    $documentSource = Join-Path $repoRoot "Documentation\Project\$document"
    if (-not (Test-Path -LiteralPath $documentSource)) { throw "Required release documentation is missing: $documentSource" }
    Copy-Item -LiteralPath $documentSource -Destination $documentationOut -Force
}

Copy-Item -LiteralPath (Join-Path $repoRoot "Documentation\Production\EnvironmentConfiguration.md") -Destination (Join-Path $documentationOut "ENVIRONMENT_CONFIGURATION.md") -Force
# Operator guides kept directly under Documentation.
foreach ($guide in @("GCMS_REMOTE_COMMAND_USER_GUIDE.md", "GCMS_TWO_PC_PHYSICAL_TEST_CHECKLIST.md", "GCMS_CERTIFICATES_AND_ENROLLMENT.md")) {
    Copy-Item -LiteralPath (Join-Path $repoRoot "Documentation\$guide") -Destination $documentationOut -Force
}

# 3. Publish Client Suite (Agent, LockScreen, AgentSetup)
New-Item -ItemType Directory -Path (Join-Path $clientOut "Agent"), (Join-Path $clientOut "LockScreen"), (Join-Path $clientOut "Scripts"), (Join-Path $clientOut "Configuration") -Force | Out-Null
$agentPublishDir = Join-Path $clientOut "Agent"
& $dotnet publish (Join-Path $repoRoot "Client\Agent\GamingCafe.ClientAgent.csproj") -c Release -r win-x64 --self-contained true $clientRevisionFlag -p:PublishSingleFile=true -p:DebugType=None -p:DebugSymbols=false -m:1 -o $agentPublishDir
if ($LASTEXITCODE -ne 0) { throw "ClientAgent publish failed." }

& $dotnet publish (Join-Path $repoRoot "Client\LockScreen\GamingCafe.LockScreen.csproj") -c Release -r win-x64 --self-contained true $clientRevisionFlag -p:PublishSingleFile=false -p:DebugType=None -p:DebugSymbols=false -m:1 -o (Join-Path $clientOut "LockScreen")
if ($LASTEXITCODE -ne 0) { throw "LockScreen publish failed." }

foreach ($script in @("Install-ClientSuite.ps1", "Uninstall-ClientSuite.ps1", "Apply-LockScreenHardening.ps1", "Apply-GamingPCPolicy.ps1", "Restore-GamingPCPolicy.ps1", "Set-AgentEndpoint.ps1", "Repair-AgentEnrollment.ps1", "Set-GcmsCustomerShellRestrictions.ps1")) {
    Copy-Item (Join-Path $repoRoot "Scripts\Deployment\Scripts\$script") (Join-Path $clientOut "Scripts\") -Force
}
Copy-Item (Join-Path $repoRoot "Scripts\Deployment\Templates\agent_config.template.json") (Join-Path $clientOut "Configuration\agent_config.template.json") -Force

# The same content restrictions must apply before the files are embedded, not only
# after the standalone release folders have been cleaned up.
Get-ChildItem -LiteralPath $clientOut -Recurse -File -Filter 'appsettings.Development.json' |
    ForEach-Object { Remove-Item -LiteralPath $_.FullName -Force }
Assert-ReleaseContent -Root $clientOut
# A stale local publish folder globbed into a project once shipped Agent\publish\appsettings.json; packages are flat.
$nestedPublish = @(Get-ChildItem -LiteralPath $clientOut -Recurse -Directory -Filter 'publish')
if ($nestedPublish.Count -gt 0) { throw "Stale nested publish folder in the Client package: $($nestedPublish[0].FullName)" }

# The payload must contain the signed components and scripts, so sign before creating the ZIP.
$clientSigningTargets = @((Join-Path $clientOut 'Agent\GamingCafe.ClientAgent.exe'), (Join-Path $clientOut 'LockScreen\GamingCafe.LockScreen.exe'))
$clientSigningTargets += @(Get-ChildItem -LiteralPath (Join-Path $clientOut 'LockScreen') -File -Filter 'GamingCafe*.dll' | ForEach-Object { $_.FullName })
$clientSigningTargets += @(Get-ChildItem -LiteralPath (Join-Path $clientOut 'Scripts') -File -Filter '*.ps1' | ForEach-Object { $_.FullName })
Sign-GcmsPhase -Paths $clientSigningTargets

$clientPayloadZip = Join-Path ([IO.Path]::GetTempPath()) ("gcms-client-payload-" + [Guid]::NewGuid().ToString("N") + ".zip")
try {
    $payloadStaging = Join-Path ([IO.Path]::GetTempPath()) ("gcms-client-stage-" + [Guid]::NewGuid().ToString("N"))
    New-Item -ItemType Directory -Path $payloadStaging -Force | Out-Null
    try {
        Copy-Item -LiteralPath (Join-Path $clientOut "Agent") -Destination (Join-Path $payloadStaging "Agent") -Recurse -Force
        Copy-Item -LiteralPath (Join-Path $clientOut "LockScreen") -Destination (Join-Path $payloadStaging "LockScreen") -Recurse -Force
        Copy-Item -LiteralPath (Join-Path $clientOut "Scripts") -Destination (Join-Path $payloadStaging "Scripts") -Recurse -Force
        Copy-Item -LiteralPath (Join-Path $clientOut "Configuration") -Destination (Join-Path $payloadStaging "Configuration") -Recurse -Force
        Add-Type -AssemblyName System.IO.Compression.FileSystem
        if (Test-Path -LiteralPath $clientPayloadZip) { Remove-Item -LiteralPath $clientPayloadZip -Force }
        [System.IO.Compression.ZipFile]::CreateFromDirectory($payloadStaging, $clientPayloadZip, [System.IO.Compression.CompressionLevel]::Optimal, $false)
        Assert-ClientPayloadMatchesPublishedFiles -ZipPath $clientPayloadZip -ClientRoot $clientOut
    } finally {
        if (Test-Path -LiteralPath $payloadStaging) { Remove-Item -LiteralPath $payloadStaging -Recurse -Force -ErrorAction SilentlyContinue }
    }

    # The setup is published outside the Client folder; only the single entry point is copied in.
    $setupBuild = Join-Path $releaseRoot '.setup-build'
    & $dotnet publish (Join-Path $repoRoot "Client\Setup\GamingCafe.AgentSetup.csproj") -c Release -r win-x64 --self-contained true $clientRevisionFlag -p:PublishSingleFile=true -p:DebugType=None -p:DebugSymbols=false -p:AgentPayloadPath="$agentPublishDir\GamingCafe.ClientAgent.exe" -p:ClientPayloadZip="$clientPayloadZip" -p:ServerPublicCertificatePath="$ServerPublicCertificatePath" -p:SiteConnectionConfigPath="$siteConnectionConfigPath" -m:1 -o $setupBuild
    if ($LASTEXITCODE -ne 0) { throw "AgentSetup publish failed." }
    Copy-Item -LiteralPath (Join-Path $setupBuild "GamingCafeAgentSetup-x64.exe") -Destination (Join-Path $clientOut "GamingCafe.ClientSetup.exe") -Force
    $resolvedSetupBuild = (Resolve-Path -LiteralPath $setupBuild).Path
    if ($resolvedSetupBuild -ne [IO.Path]::GetFullPath($setupBuild)) { throw 'Unexpected setup build path; refusing to remove it.' }
    Remove-Item -LiteralPath $resolvedSetupBuild -Recurse -Force
} finally {
    if (Test-Path -LiteralPath $clientPayloadZip) { Remove-Item -LiteralPath $clientPayloadZip -Force -ErrorAction SilentlyContinue }
    if ($siteStaging -and (Test-Path -LiteralPath $siteStaging)) { Remove-Item -LiteralPath $siteStaging -Recurse -Force }
}
Sign-GcmsPhase -Paths @((Join-Path $clientOut 'GamingCafe.ClientSetup.exe'))

# The Agent must receive only its production configuration. Do not distribute a
# development environment file even when it contains no credentials.
Get-ChildItem -LiteralPath $clientOut -Recurse -File -Filter "appsettings.Development.json" |
    ForEach-Object { Remove-Item -LiteralPath $_.FullName -Force }

$requiredArtifacts = @(
    (Join-Path $serverOut "GamingCafe.Api.exe"),
    (Join-Path $serverOut "GamingCafe.Migrations.exe"),
    (Join-Path $serverOut "CertificateManager\GCMS-Server-Certificate-Manager.exe"),
    (Join-Path $clientOut "Agent\GamingCafe.ClientAgent.exe"),
    (Join-Path $clientOut "LockScreen\GamingCafe.LockScreen.exe"),
    (Join-Path $clientOut "GamingCafe.ClientSetup.exe")
)
$missingArtifacts = $requiredArtifacts | Where-Object { -not (Test-Path -LiteralPath $_) }
if ($missingArtifacts) { throw "Release is incomplete. Missing: $($missingArtifacts -join ', ')" }
foreach ($entry in @("index.html", "operations.html")) {
    if (!(Test-Path -LiteralPath (Join-Path $wwwroot $entry) -PathType Leaf)) { throw "Packaged dashboard is missing '$entry'. Check the Vite build and copy output." }
    # Every bundle the page references must be in the package (the assets folder is generated, not tracked).
    $html = Get-Content -LiteralPath (Join-Path $wwwroot $entry) -Raw
    foreach ($m in [regex]::Matches($html, '(?:src|href)="/(assets/[^"?#]+)"')) {
        if (!(Test-Path -LiteralPath (Join-Path $wwwroot $m.Groups[1].Value) -PathType Leaf)) { throw "Packaged '$entry' references missing bundle '$($m.Groups[1].Value)'." }
    }
}

$requiredFiles = @('Server\Scripts\DatabaseTargetGuard.ps1', 'Server\Scripts\Apply-Migrations.ps1',
    'Server\CertificateManager\Scripts\Invoke-GcmsServerCertificateManager.ps1', 'Server\CertificateManager\Scripts\GcmsServerCertificateHelpers.ps1',
    'Server\Scripts\Backup-Database.ps1', 'Server\Scripts\Restore-Database.ps1',
    'Server\Scripts\Test-LanCertificate.ps1', 'Server\Firewall\Configure-Firewall.ps1',
    'Server\Database\Scripts\11_command_lifecycle.sql', 'Server\Database\Scripts\12_command_observation.sql',
    'Server\Database\Scripts\13_session_revision.sql', 'Server\Database\Scripts\14_device_session_revision.sql', 'Server\Database\Scripts\15_session_transfer_event.sql',
    'Server\Database\Scripts\maintenance\grant_session_ordering.sql',
    'Server\Scripts\Grant-ApplicationRole.ps1', 'Server\Database\Scripts\maintenance\grant_application_role.sql',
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

@"
# Gaming Cafe Server

Run `Scripts\\Install-Server.ps1` from an elevated PowerShell session, then apply migrations explicitly with `Scripts\\Apply-Migrations.ps1`. Read `..\\Documentation\\TWO_PC_INSTALLATION_GUIDE.md` before starting the server.

Server certificate: run `CertificateManager\\GCMS-Server-Certificate-Manager.exe` as an administrator (generate, import, renew, change endpoint, export the public certificate for gaming PCs, roll back). Never copy the server private key to a gaming PC.

Settings: `Configuration\\gcms.env.example` documents every GCMS_ setting; copy it as `.env` beside `GamingCafe.Api.exe` only for values you need. Database passwords and JWT keys never go in `.env` in Production. See `..\\Documentation\\ENVIRONMENT_CONFIGURATION.md`.
"@ | Set-Content -LiteralPath (Join-Path $serverOut "README.md") -Encoding utf8

@"
# Gaming Cafe Client

Run `GamingCafe.ClientSetup.exe` as an administrator on the gaming PC. It is the only file an operator needs: it contains the Agent service, the Lock Screen with the session timer, and the installation scripts, and it detects a fresh PC, an older Agent (upgraded in place), the same version (repair) and a newer version (refused). Independently verify the server certificate SHA-256 fingerprint before authorizing trust in the wizard.

The Agent, LockScreen, Scripts and Configuration folders are the same payload for diagnostics and for the equivalent PowerShell installation (`Scripts\\Install-ClientSuite.ps1 -ServerHost <server> -ServerPort 5022 -ProvisionMaintenanceCredential`). Physical acceptance remains pending.
"@ | Set-Content -LiteralPath (Join-Path $clientOut "README.md") -Encoding utf8

@"
# Release notes

This package is generated only after self-contained server, Agent, Lock Screen, Setup Wizard and migration bundle publishing succeeds. Consult the verification report for release-gate evidence; do not treat a package as production accepted until the physical two-PC acceptance checklist is complete.
"@ | Set-Content -LiteralPath (Join-Path $releaseRoot "RELEASE_NOTES.md") -Encoding utf8
Copy-Item -LiteralPath (Join-Path $documentationOut "TWO_PC_INSTALLATION_GUIDE.md") -Destination (Join-Path $releaseRoot "INSTALLATION_GUIDE.md") -Force
# ReleaseNotes\: the generic notes plus the label-specific notes when Documentation\Project\ReleaseNotes\<label>.md exists.
$releaseNotesOut = Join-Path $releaseRoot "ReleaseNotes"
New-Item -ItemType Directory -Path $releaseNotesOut -Force | Out-Null
Copy-Item -LiteralPath (Join-Path $releaseRoot "RELEASE_NOTES.md") -Destination $releaseNotesOut -Force
if ($ReleaseLabel) {
    $labelNotes = Join-Path $repoRoot "Documentation\Project\ReleaseNotes\$ReleaseLabel.md"
    if (Test-Path -LiteralPath $labelNotes -PathType Leaf) { Copy-Item -LiteralPath $labelNotes -Destination (Join-Path $releaseNotesOut "RELEASE_NOTES_$ReleaseLabel.md") -Force }
}

# A checksum proves integrity, not publisher identity.  Never present an unsigned
# build as commercially deployable: retain a machine-readable inspection report
# and put a prominent operator-facing release classification in every package.
$signatureResults = @(Test-ReleaseAuthenticodeSignature -Root $releaseRoot)
$invalidSignatures = @($signatureResults | Where-Object { $_.Status -ne 'Valid' })
$signatureReport = Join-Path $releaseRoot "AUTHENTICODE-VERIFICATION.json"
$signatureResults | ConvertTo-Json -Depth 3 | Set-Content -LiteralPath $signatureReport -Encoding UTF8
if ($RequireAuthenticode -and $invalidSignatures.Count -gt 0) {
    $summary = ($invalidSignatures | Select-Object -First 10 | ForEach-Object { "$($_.RelativePath): $($_.Status)" }) -join "`n"
    throw "Authenticode is required for this build, but $($invalidSignatures.Count) release artifact(s) are not validly signed:`n$summary"
}

# Complete-Pc1Deployment.ps1 looks for the "UNSIGNED ... CANDIDATE" heading below to demand its acknowledgement phrase;
# keep the two in step (Scripts/Tests/ReleaseManifest.Tests.ps1 checks this).
$releaseLabelText = if ($ReleaseLabel) { $ReleaseLabel } else { '(not set)' }
if ($invalidSignatures.Count -gt 0) {
@"
# UNSIGNED INTERNAL TESTING CANDIDATE - NOT APPROVED FOR UNRESTRICTED COMMERCIAL DISTRIBUTION

Release label: $releaseLabelText

Authenticode verification found $($invalidSignatures.Count) unsigned or invalid executable/script artifact(s).
This package may be used only for controlled internal acceptance testing. Obtain an approved organizational code-signing certificate, sign all executable and PowerShell deployment artifacts, then rebuild with `-RequireAuthenticode` before commercial deployment.

Physical two-PC acceptance remains a separate required release gate. It is PENDING until the checklist in Documentation\TWO_PC_ACCEPTANCE_CHECKLIST.md has been completed on real hardware.

RELEASE-MANIFEST.json lists each component with its version, SHA-256 value and Authenticode status. SOURCE-MANIFEST.json records the source commit and the working-tree fingerprint.
"@ | Set-Content -LiteralPath (Join-Path $releaseRoot "RELEASE_STATUS.md") -Encoding UTF8
} else {
@"
# SIGNATURES VERIFIED - PHYSICAL ACCEPTANCE STILL REQUIRED

Release label: $releaseLabelText

All executable and PowerShell deployment artifacts passed Authenticode validation during packaging. This does not replace the physical two-PC acceptance gate.

RELEASE-MANIFEST.json lists each component with its version, SHA-256 value and Authenticode status. SOURCE-MANIFEST.json records the source commit and the working-tree fingerprint.
"@ | Set-Content -LiteralPath (Join-Path $releaseRoot "RELEASE_STATUS.md") -Encoding UTF8
}

$finalSource = Get-ReleaseSource -Repository $repoRoot -OutputDirectory $releaseRoot
if ($finalSource.baseCommit -ne $source.baseCommit -or $finalSource.workingTreeSha256 -ne $source.workingTreeSha256) {
    throw "Release source changed during the build. Start a new release from a stable working tree."
}
$source["sdkVersion"] = [string]$sdkVersion
$source["efCliVersion"] = ($efVersion -match '^10\.') -join ', '
$source["migrationOrder"] = $migrationOrder
$source | ConvertTo-Json -Depth 4 | Set-Content -LiteralPath (Join-Path $releaseRoot "SOURCE-MANIFEST.json") -Encoding UTF8

# One consolidated manifest: source commit and working-tree provenance, tool and component versions, SHA-256 and the
# Authenticode status of every key component, the Admin build, the database scripts and the migration order.
$nodeVersion = & { $ErrorActionPreference = "Continue"; (& node.exe --version 2>$null) -join '' }
$npmVersion = & { $ErrorActionPreference = "Continue"; (& npm.cmd --version 2>$null) -join '' }
$releaseManifest = New-ReleaseManifest -Root $releaseRoot -Source $source -SignatureResults $signatureResults `
    -MigrationOrder $migrationOrder -ReleaseLabel $ReleaseLabel -SigningMode $SigningMode `
    -Tools ([ordered]@{ dotnetSdk = [string]$sdkVersion; efCli = (($efVersion -match '^10\.') -join ', '); node = $nodeVersion; npm = $npmVersion })
if ($SigningCertificateThumbprint -and $releaseManifest.componentsNotValidlySigned.Count -gt 0) {
    throw 'Required GCMS component signatures did not all verify; the signed release is incomplete.'
}
$releaseManifestJson = $releaseManifest | ConvertTo-Json -Depth 8
[void]($releaseManifestJson | ConvertFrom-Json)   # the manifest must parse before it is shipped
[IO.File]::WriteAllText((Join-Path $releaseRoot "RELEASE-MANIFEST.json"), $releaseManifestJson, [Text.UTF8Encoding]::new($false))
Assert-ReleaseContent -Root $releaseRoot

# Checksums are generated only after every release artifact has been written.
$manifest = Join-Path $releaseRoot "SHA256SUMS.txt"
[IO.File]::WriteAllLines($manifest, [string[]]@(Get-ReleaseChecksums -Root $releaseRoot), [Text.UTF8Encoding]::new($false))
if (Compare-Object -ReferenceObject @(Get-Content -LiteralPath $manifest -Encoding UTF8) -DifferenceObject @(Get-ReleaseChecksums -Root $releaseRoot) -CaseSensitive) {
    Remove-Item -LiteralPath $manifest
    throw "Release checksum verification failed. Rebuild in a new output directory."
}

# Checksums\ holds a copy of the verified manifest and the setup checksum for operators; the root SHA256SUMS.txt stays the
# manifest the deployment tooling reads (Get-ReleaseChecksums skips the Checksums folder).
$checksumDirectory = Join-Path $releaseRoot 'Checksums'
New-Item -ItemType Directory -Path $checksumDirectory | Out-Null
Copy-Item -LiteralPath $manifest -Destination (Join-Path $checksumDirectory 'SHA256SUMS.txt')
$setupHash = (Get-FileHash -LiteralPath (Join-Path $clientOut 'GamingCafe.ClientSetup.exe') -Algorithm SHA256).Hash
[IO.File]::WriteAllText((Join-Path $checksumDirectory 'GamingCafe.ClientSetup.exe.sha256'), "$setupHash *Client/GamingCafe.ClientSetup.exe`r`n", [Text.UTF8Encoding]::new($false))

Write-Host "[OK] Release packages built under $releaseRoot" -ForegroundColor Green
