[CmdletBinding()]
param(
    [ValidatePattern('^[A-Fa-f0-9]{40}$')][string]$Thumbprint,
    [string]$ServerName = [Environment]::MachineName,
    [string]$ListenAddress = '0.0.0.0',
    [ValidateRange(1,65535)][int]$Port = 5022,
    [ValidateSet('LocalMachine','CurrentUser')][string]$StoreLocation = 'LocalMachine',
    [string]$EnvironmentFile
)
Set-StrictMode -Version Latest
$ErrorActionPreference = 'Stop'

$project = Join-Path $PSScriptRoot '../../../Backend/GamingCafe.Api.csproj'
if (-not (Test-Path -LiteralPath $project -PathType Leaf)) { throw 'Run this launcher from the source checkout.' }
$expectedIp = $null
$binding = $null
if (-not $Thumbprint) {
    $bindingFile = Join-Path $env:ProgramData 'GamingCafe\Certs\approved-lan-binding.json'
    if (-not (Test-Path -LiteralPath $bindingFile -PathType Leaf)) {
        throw 'No approved LAN certificate binding found. Open GCMS Server Certificate Manager as an administrator and configure the server first.'
    }
    . (Join-Path $PSScriptRoot 'GcmsServerCertificateHelpers.ps1')
    $binding = Get-Content -LiteralPath $bindingFile -Raw | ConvertFrom-Json
    Assert-GcmsServerSelection -Hostname $binding.Host -IpAddress $binding.IpAddress -Port ([int]$binding.Port)
    Assert-GcmsExistingBinding -Binding $binding -Hostname $binding.Host -IpAddress $binding.IpAddress -Port ([int]$binding.Port)
    $Thumbprint = $binding.Thumbprint
    $ServerName = $binding.Host
    $Port = [int]$binding.Port
    $expectedIp = $binding.IpAddress
}
$readinessBinding = if ($binding) { $binding } else { $null }
if ($readinessBinding) {
    . (Join-Path $PSScriptRoot 'Test-LanCertificate.ps1')
    $readiness = Test-GcmsServerStartupReadiness -Binding $readinessBinding
    foreach ($warning in $readiness.Warnings) { Write-Warning $warning }
    if ($readiness.Problems.Count -gt 0) {
        throw ("The Backend was not started because the approved HTTPS configuration is not usable:`n - " + ($readiness.Problems -join "`n - "))
    }
    Write-Host "Approved HTTPS certificate verified for $($binding.Host) / $($binding.IpAddress):$($binding.Port). Starting the Backend." -ForegroundColor Green
}
$override = Join-Path (Split-Path -Parent $project) 'appsettings.LanTls.json'
if (Test-Path -LiteralPath $override -PathType Leaf) {
    $approved = (Get-Content -LiteralPath $override -Raw | ConvertFrom-Json).LanTls
    if (-not $approved.Enabled -or $approved.Thumbprint -ine $Thumbprint -or $approved.Host -ine $ServerName -or [int]$approved.Port -ne $Port) {
        throw 'The requested launch differs from the Backend LAN TLS configuration. Review it in the certificate manager.'
    }
}
$settings = @{
    DOTNET_ENVIRONMENT = 'Development'
    ASPNETCORE_ENVIRONMENT = 'Development'
    ASPNETCORE_URLS = $null
    LanTls__Enabled = 'true'
    LanTls__Host = $ServerName
    LanTls__ListenAddress = $ListenAddress
    LanTls__Port = [string]$Port
    LanTls__StoreLocation = $StoreLocation
    LanTls__Thumbprint = $Thumbprint
    LanTls__ExpectedIp = $expectedIp
}
if ($EnvironmentFile) {
    foreach ($line in Get-Content -LiteralPath $EnvironmentFile) {
        if ($line -match '^\s*(ConnectionStrings__DefaultConnection|Jwt__SecretKey)\s*=\s*(.*)$') {
            $value = $Matches[2].Trim()
            if ($value.Length -ge 2 -and ($value[0] -eq '"' -or $value[0] -eq "'") -and $value[-1] -eq $value[0]) {
                $value = $value.Substring(1, $value.Length - 2)
            }
            $settings[$Matches[1]] = $value
        }
    }
}
$previous = @{}
try {
    foreach ($name in $settings.Keys) {
        $previous[$name] = [Environment]::GetEnvironmentVariable($name,'Process')
        [Environment]::SetEnvironmentVariable($name,$settings[$name],'Process')
    }
    dotnet run --project $project -c Release --no-launch-profile
    $exitCode = $LASTEXITCODE
} finally {
    foreach ($name in $previous.Keys) { [Environment]::SetEnvironmentVariable($name,$previous[$name],'Process') }
}
exit $exitCode
