# Install-Server.ps1 - GamingCafe-RC1 Server Setup (TESTING RELEASE ONLY)
[CmdletBinding()]
param(
    [string]$DbHost = "localhost",
    [int]$DbPort = 5432,
    [string]$DbName = "gamingcafe_gcms",
    [string]$DbUser = "gcms_app",
    [string]$DbPassword,
    [string]$DbRootCertificate,
    [int]$ServerPort = 5022,
    [string]$RemoteAddress = "LocalSubnet",
    [switch]$ForceOverwriteConfig
)

Set-StrictMode -Version Latest
$ErrorActionPreference = "Stop"

$isAdmin = ([Security.Principal.WindowsPrincipal][Security.Principal.WindowsIdentity]::GetCurrent()).IsInRole([Security.Principal.WindowsBuiltInRole]::Administrator)
if (-not $isAdmin) {
    Write-Error "Administrator privileges are required to configure firewall rules and server directories."
    exit 1
}

$rc1Root = Split-Path -Parent $PSScriptRoot
$serverDir = Join-Path $rc1Root "Server"
$serverExe = Join-Path $serverDir "GamingCafe.Api.exe"
$templatePath = Join-Path $serverDir "appsettings.template.json"
$configPath = Join-Path $serverDir "appsettings.json"

if (-not (Test-Path $serverExe)) {
    Write-Error "Missing server executable: $serverExe"
    exit 1
}
if (-not (Test-Path $templatePath)) {
    Write-Error "Missing configuration template: $templatePath"
    exit 1
}

$existingConfig = if (Test-Path $configPath) { Get-Content $configPath -Raw | ConvertFrom-Json }
$hasDatabaseConfig = $existingConfig -and $existingConfig.PSObject.Properties['ConnectionStrings']
if ($hasDatabaseConfig -and -not $ForceOverwriteConfig) {
    Write-Host "[SKIP] Existing $configPath preserved. Use -ForceOverwriteConfig to regenerate." -ForegroundColor Yellow
} else {
    if ([string]::IsNullOrWhiteSpace($DbPassword)) {
        $securePwd = Read-Host "Enter PostgreSQL password for user '$DbUser'" -AsSecureString
        $bstr = [Runtime.InteropServices.Marshal]::SecureStringToBSTR($securePwd)
        try { $DbPassword = [Runtime.InteropServices.Marshal]::PtrToStringAuto($bstr) } finally { [Runtime.InteropServices.Marshal]::ZeroFreeBSTR($bstr) }
    }
    if ([string]::IsNullOrWhiteSpace($DbPassword)) {
        Write-Error "Database password cannot be empty."
        exit 1
    }

    $secretBytes = New-Object byte[] 48
    $random = [System.Security.Cryptography.RandomNumberGenerator]::Create()
    try { $random.GetBytes($secretBytes) } finally { $random.Dispose() }
    $jwtSecret = [Convert]::ToBase64String($secretBytes)

    $database = [System.Data.Common.DbConnectionStringBuilder]::new()
    $database['Host'] = $DbHost
    $database['Port'] = $DbPort
    $database['Database'] = $DbName
    $database['Username'] = $DbUser
    $database['Password'] = $DbPassword
    $database['SSL Mode'] = 'VerifyFull'
    if ($DbRootCertificate) { $database['Root Certificate'] = (Resolve-Path -LiteralPath $DbRootCertificate).Path }
    $config = Get-Content $templatePath -Raw | ConvertFrom-Json
    $config.ConnectionStrings.DefaultConnection = $database.ConnectionString
    $config.Jwt.SecretKey = $jwtSecret
    $config.Kestrel.Endpoints.Https.Url = "https://0.0.0.0:$ServerPort"
    $config | ConvertTo-Json -Depth 10 | Set-Content -LiteralPath $configPath -Encoding UTF8
    Write-Host "[OK] Generated $configPath with cryptographic JWT secret." -ForegroundColor Green
}

# Configure scoped Windows Firewall (Domain/Private only, never Public)
$ruleName = "GamingCafe-RC1 Server (TCP $ServerPort)"
$existing = Get-NetFirewallRule -DisplayName $ruleName -ErrorAction SilentlyContinue
if ($existing) { Remove-NetFirewallRule -DisplayName $ruleName | Out-Null }

New-NetFirewallRule -DisplayName $ruleName `
    -Description "GCMS RC1 Testing Release inbound rule (Private/Domain only)" `
    -Direction Inbound -Action Allow -Protocol TCP -LocalPort $ServerPort `
    -Profile @("Domain", "Private") -RemoteAddress $RemoteAddress `
    -Program $serverExe -Enabled True | Out-Null

Write-Host "[OK] Windows Firewall rule '$ruleName' configured (Profile: Domain/Private, RemoteAddress: $RemoteAddress)." -ForegroundColor Green
Write-Host "[NOTICE] Database migrations are NOT executed automatically in RC1." -ForegroundColor Yellow
Write-Host "         Review Database/Scripts/ and Documentation/03-PostgreSQL-Setup-Guide.md before running migrations." -ForegroundColor Yellow
