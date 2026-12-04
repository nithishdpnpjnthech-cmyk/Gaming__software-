[CmdletBinding()]
param(
    [Parameter(Mandatory)][ValidatePattern('^[A-Fa-f0-9]{40}$')][string]$Thumbprint,
    [string]$ServerName = [Environment]::MachineName,
    [string]$ListenAddress = '0.0.0.0',
    [ValidateRange(1,65535)][int]$Port = 5022,
    [ValidateSet('LocalMachine','CurrentUser')][string]$StoreLocation = 'LocalMachine',
    [string]$EnvironmentFile
)
Set-StrictMode -Version Latest
$ErrorActionPreference = 'Stop'

$project = Join-Path $PSScriptRoot '../../backend/GamingCafeApi/GamingCafe.Api.csproj'
if (-not (Test-Path -LiteralPath $project -PathType Leaf)) { throw 'Run this launcher from the source checkout.' }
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
