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
    [string]$CertificateThumbprint,
    [string[]]$RemoteAddress,
    [string]$InterfaceAlias,
    [switch]$ApproveFirewallChange,
    [switch]$ForceOverwriteConfig,
    [string]$ServiceName = "GamingCafeServer"
)

Set-StrictMode -Version Latest
$ErrorActionPreference = "Stop"

$isAdmin = ([Security.Principal.WindowsPrincipal][Security.Principal.WindowsIdentity]::GetCurrent()).IsInRole([Security.Principal.WindowsBuiltInRole]::Administrator)
if (-not $isAdmin) {
    Write-Error "Administrator privileges are required to configure firewall rules and server directories."
    exit 1
}
if ($ServerPort -lt 1 -or $ServerPort -gt 65535) { throw "ServerPort must be between 1 and 65535." }
if ($DbPort -lt 1 -or $DbPort -gt 65535) { throw "DbPort must be between 1 and 65535." }

$serverDir = Split-Path -Parent $PSScriptRoot
$serverExe = Join-Path $serverDir "GamingCafe.Api.exe"
$templatePath = Join-Path $serverDir "Templates\appsettings.template.json"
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
    if ([string]::IsNullOrWhiteSpace($CertificateThumbprint)) { throw "Specify -CertificateThumbprint for the server certificate in LocalMachine\My." }
    $certificate = Get-Item -LiteralPath ("Cert:\LocalMachine\My\" + $CertificateThumbprint) -ErrorAction Stop
    if (-not $certificate.HasPrivateKey) { throw "The server certificate must have a private key." }
    if ($certificate.NotBefore -gt (Get-Date) -or $certificate.NotAfter -le (Get-Date)) { throw "The server certificate is not currently valid." }
    $eku = @($certificate.Extensions | Where-Object { $_.Oid.Value -eq '2.5.29.37' })
    if ($eku.Count -ne 1) { throw "The server certificate must include the Server Authentication EKU." }
    $ekuValue = New-Object System.Security.Cryptography.X509Certificates.X509EnhancedKeyUsageExtension($eku[0], $eku[0].Critical)
    if (-not @($ekuValue.EnhancedKeyUsages | Where-Object { $_.Value -eq '1.3.6.1.5.5.7.3.1' }).Count) { throw "The server certificate must include the Server Authentication EKU." }
    $subjectName = $certificate.GetNameInfo([System.Security.Cryptography.X509Certificates.X509NameType]::SimpleName, $false)
    if ([string]::IsNullOrWhiteSpace($subjectName)) { throw "Certificate subject name is empty." }
    $matches = @(Get-ChildItem Cert:\LocalMachine\My | Where-Object { $_.Subject -like "*$subjectName*" })
    if ($matches.Count -ne 1 -or $matches[0].Thumbprint -ne $certificate.Thumbprint) { throw "Certificate subject is ambiguous in LocalMachine\My. Resolve the duplicate before configuring Kestrel." }
    if (-not $certificate.Verify()) { throw "Server certificate is not trusted by the local machine. Establish certificate trust before installation." }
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
    $config.Kestrel.Endpoints.Https | Add-Member -NotePropertyName Certificate -NotePropertyValue ([pscustomobject]@{ Subject = $subjectName; Store = 'My'; Location = 'LocalMachine'; AllowInvalid = $false })
    $config | ConvertTo-Json -Depth 10 | Set-Content -LiteralPath $configPath -Encoding UTF8
    Write-Host "[OK] Generated $configPath with cryptographic JWT secret." -ForegroundColor Green
}

if ($ApproveFirewallChange) {
    if (-not $RemoteAddress -or -not $InterfaceAlias) { throw 'Firewall setup requires -RemoteAddress and -InterfaceAlias.' }
    & (Join-Path $serverDir 'Firewall/Configure-Firewall.ps1') -Port $ServerPort -ServerBinaryPath $serverExe `
        -InterfaceAlias $InterfaceAlias -RemoteAddress $RemoteAddress -ApproveFirewallChange
}
$serviceCommand = '"' + $serverExe + '" --contentRoot "' + $serverDir + '"'
$existingService = Get-Service -Name $ServiceName -ErrorAction SilentlyContinue
if ($existingService) {
    # Preserve a running service until the administrator deliberately starts the
    # newly configured version after migration/recovery checks have completed.
    & sc.exe config $ServiceName binPath= $serviceCommand start= delayed-auto | Out-Null
    if ($LASTEXITCODE -ne 0) { throw "Could not update Windows service '$ServiceName'." }
} else {
    New-Service -Name $ServiceName -BinaryPathName $serviceCommand -DisplayName "Gaming Cafe Server" -Description "Gaming Cafe Management System backend API" -StartupType Automatic
    & sc.exe config $ServiceName start= delayed-auto | Out-Null
    if ($LASTEXITCODE -ne 0) { throw "Could not configure delayed startup for Windows service '$ServiceName'." }
}
& sc.exe failure $ServiceName reset= 86400 actions= restart/5000/restart/15000/restart/60000 | Out-Null
if ($LASTEXITCODE -ne 0) { throw "Could not configure recovery actions for Windows service '$ServiceName'." }
Write-Host "[OK] Windows service '$ServiceName' is registered with delayed startup and recovery actions." -ForegroundColor Green
Write-Host "[NOTICE] Database migrations are NOT executed automatically in RC1." -ForegroundColor Yellow
Write-Host "         Run the backup/rehearsal procedure and apply verified migrations before starting '$ServiceName'." -ForegroundColor Yellow
Write-Host "         The service connects as '$DbUser'. Create that least-privilege role with Scripts\Apply-Migrations.ps1 -GrantApplicationRole" -ForegroundColor Yellow
Write-Host "         (or Scripts\Grant-ApplicationRole.ps1) and set its password from the secret store; it needs DML only, never DDL." -ForegroundColor Yellow
