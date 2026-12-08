#Requires -Version 7.5
#Requires -RunAsAdministrator
[CmdletBinding(SupportsShouldProcess, ConfirmImpact='High')]
param([switch]$BackendReviewConfirmed)

$ErrorActionPreference = 'Stop'
$PSNativeCommandUseErrorActionPreference = $false
if (-not $BackendReviewConfirmed) {
    throw 'Verify the old enrollment on the Admin PC and revoke any matched obsolete credential through the dashboard before confirming recovery.'
}

$serviceName = 'GamingCafeClientAgent'
$exe = Join-Path $env:ProgramFiles 'GamingCafe/Agent/GamingCafe.ClientAgent.exe'
$root = Get-Item -LiteralPath (Join-Path $env:ProgramData 'GamingCafe')
$config = Join-Path $root.FullName 'agent_config.json'
$identity = Join-Path $root.FullName 'identity.bin'
$admin = [Security.Principal.SecurityIdentifier]::new('S-1-5-32-544')
$system = [Security.Principal.SecurityIdentifier]::new('S-1-5-18')
foreach ($path in @($root.FullName, $config, $identity, $exe)) {
    if ((Get-Item -LiteralPath $path).Attributes -band [IO.FileAttributes]::ReparsePoint) {
        throw 'Recovery requires local files and directories.'
    }
}
$rootAcl = Get-Acl -LiteralPath $root.FullName
if ($rootAcl.GetOwner([Security.Principal.SecurityIdentifier]) -notin @($admin,$system) -or
    @($rootAcl.GetAccessRules($true,$true,[Security.Principal.SecurityIdentifier]) | Where-Object {
        $_.AccessControlType -eq 'Allow' -and $_.IdentityReference -notin @($admin,$system)
    }).Count) {
    throw 'Run the current Client Suite upgrade to establish the protected Agent data directory first.'
}

& $exe --check-identity
if ($LASTEXITCODE -ne 2) { throw 'Recovery requires an existing identity that failed validation.' }
if (-not $PSCmdlet.ShouldProcess($root.FullName, 'Stop the service, back up the identity and config, then replace the legacy enrollment')) { return }

$service = Get-Service $serviceName
if ($service.Status -ne 'Stopped') {
    Stop-Service -Name $serviceName
    $service.WaitForStatus('Stopped',[TimeSpan]::FromSeconds(15))
}

$backup = [IO.DirectoryInfo]::new((Join-Path $root.FullName ("reenrollment-" + [Guid]::NewGuid().ToString('N'))))
$security = [Security.AccessControl.DirectorySecurity]::new()
$security.SetOwner($admin)
$security.SetAccessRuleProtection($true,$false)
foreach ($sid in @($admin,$system)) {
    $security.AddAccessRule([Security.AccessControl.FileSystemAccessRule]::new(
        $sid,'FullControl','ContainerInherit, ObjectInherit','None','Allow'))
}
[IO.FileSystemAclExtensions]::Create($backup,$security)
foreach ($path in @($identity,$config)) {
    $destination = Join-Path $backup.FullName ([IO.Path]::GetFileName($path))
    [IO.File]::WriteAllBytes($destination,[IO.File]::ReadAllBytes($path))
    if ((Get-FileHash -LiteralPath $destination).Hash -ne (Get-FileHash -LiteralPath $path).Hash) {
        throw "Recovery backup failed verification. Original files remain. Backup: $($backup.FullName)"
    }
}
"Protected backup: $($backup.FullName)"

$settings = Get-Content -LiteralPath $config -Raw | ConvertFrom-Json -AsHashtable -DateKind String
$settings['BackendDeviceId'] = $null
$temporary = "$config.$([Guid]::NewGuid().ToString('N')).tmp"
try {
    [IO.File]::WriteAllText($temporary,($settings | ConvertTo-Json -Depth 100))
    [IO.File]::Replace($temporary,$config,[NullString]::Value)
    Remove-Item -LiteralPath $identity
} finally {
    if ([IO.File]::Exists($temporary)) { [IO.File]::Delete($temporary) }
}

Start-Service -Name $serviceName
$service.WaitForStatus('Running',[TimeSpan]::FromSeconds(15))
Start-Sleep -Seconds 6
$service.Refresh()
if ($service.Status -ne 'Running') { throw 'The Agent stopped after restart. Preserve the backup and inspect the Agent logs.' }
& $exe --check-identity
if ($LASTEXITCODE -ne 0) { throw 'Replacement identity is not available yet. Check the Agent logs and keep the backup.' }
'Replacement identity validated. Verify the new device in Pending Approvals with the Admin operator.'
'Keep the backup on this PC under its existing permissions.'
