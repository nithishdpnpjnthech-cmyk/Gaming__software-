<#
.SYNOPSIS
    Safely resolves ConnectionStrings:DefaultConnection from .NET User Secrets into
    GAMINGCAFE_MIGRATIONS_CONNECTION for the current PowerShell process only.
    Never prints passwords or complete connection strings.
#>
[CmdletBinding()]
param(
    [string]$ExpectedDatabase = "gamingcafe_gcms"
)

Set-StrictMode -Version Latest
$ErrorActionPreference = "Stop"

$repoRoot = Split-Path -Parent (Split-Path -Parent $PSScriptRoot)
$csprojPath = Join-Path $repoRoot "Backend\GamingCafe.Api.csproj"
if (-not (Test-Path -LiteralPath $csprojPath -PathType Leaf)) {
    Write-Error "Project file not found: $csprojPath"
    exit 1
}

[xml]$projXml = Get-Content -LiteralPath $csprojPath -Raw
$userSecretsId = @($projXml.Project.PropertyGroup | ForEach-Object {
    $node = $_.SelectSingleNode('UserSecretsId')
    if ($null -ne $node) { $node.InnerText }
} | Where-Object { -not [string]::IsNullOrWhiteSpace($_) }) | Select-Object -First 1
if ([string]::IsNullOrWhiteSpace($userSecretsId)) {
    Write-Error "UserSecretsId is not configured in GamingCafe.Api.csproj."
    exit 1
}

$secretsPath = Join-Path $env:APPDATA "Microsoft\UserSecrets\$userSecretsId\secrets.json"
if (-not (Test-Path -LiteralPath $secretsPath -PathType Leaf)) {
    Write-Error "User Secrets file not found for ID $userSecretsId."
    exit 1
}

$secrets = Get-Content -LiteralPath $secretsPath -Raw | ConvertFrom-Json
$rawConn = $null
if ($secrets.PSObject.Properties.Name -contains "ConnectionStrings:DefaultConnection") {
    $rawConn = [string]$secrets.'ConnectionStrings:DefaultConnection'
} elseif (($secrets.PSObject.Properties.Name -contains "ConnectionStrings") -and $null -ne $secrets.ConnectionStrings) {
    $rawConn = [string]$secrets.ConnectionStrings.DefaultConnection
}

if ([string]::IsNullOrWhiteSpace($rawConn)) {
    Write-Error "ConnectionStrings:DefaultConnection is missing in User Secrets."
    exit 1
}

# Use explicit CLR setter to avoid PowerShell IDictionary property-vs-key collision on DbConnectionStringBuilder.
$csb = [System.Data.Common.DbConnectionStringBuilder]::new()
try {
    $csb.set_ConnectionString($rawConn)
} catch {
    Write-Error "ConnectionStrings:DefaultConnection is malformed and could not be parsed."
    exit 1
}

$dbHost = if ($csb.ContainsKey("Host")) { [string]$csb["Host"] } elseif ($csb.ContainsKey("Server")) { [string]$csb["Server"] } else { "" }
$dbPort = if ($csb.ContainsKey("Port")) { [string]$csb["Port"] } else { "5432" }
$dbName = if ($csb.ContainsKey("Database")) { [string]$csb["Database"] } else { "" }
$dbUser = if ($csb.ContainsKey("Username")) { [string]$csb["Username"] } elseif ($csb.ContainsKey("User ID")) { [string]$csb["User ID"] } else { "" }

if ([string]::IsNullOrWhiteSpace($dbHost) -or [string]::IsNullOrWhiteSpace($dbUser) -or [string]::IsNullOrWhiteSpace($dbName)) {
    Write-Error "ConnectionStrings:DefaultConnection must specify Host, Database, and Username."
    exit 1
}

if ($dbName -ne $ExpectedDatabase) {
    Write-Error "Database mismatch: expected '$ExpectedDatabase', found '$dbName'."
    exit 1
}

$env:GAMINGCAFE_MIGRATIONS_CONNECTION = $rawConn
$env:GAMINGCAFE_EXPECTED_MIGRATION_DATABASE = $ExpectedDatabase

Write-Host "[OK] GAMINGCAFE_MIGRATIONS_CONNECTION set for Host=$dbHost Port=$dbPort Database=$dbName Username=$dbUser (password redacted)." -ForegroundColor Green
