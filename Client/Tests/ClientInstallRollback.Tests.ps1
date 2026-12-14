$ErrorActionPreference = 'Stop'
Set-StrictMode -Version Latest

# Load only the rollback function, never execute the elevated installer.
$installer = Join-Path $PSScriptRoot '..\..\Scripts\Deployment\Scripts\Install-ClientSuite.ps1'
$tokens = $null
$errors = $null
$ast = [System.Management.Automation.Language.Parser]::ParseFile((Resolve-Path -LiteralPath $installer), [ref]$tokens, [ref]$errors)
if ($errors.Count -ne 0) { throw ($errors -join '; ') }
foreach ($name in @('Restore-ClientCopySnapshot', 'Recover-ClientBeforeCopyCommit', 'Restore-ClientConfigurationSnapshot', 'Recover-ClientAfterDeploymentFailure', 'Update-ClientEndpointConfiguration', 'Assert-ClientEndpoint')) {
    $function = $ast.Find({ param($node) $node -is [System.Management.Automation.Language.FunctionDefinitionAst] -and $node.Name -eq $name }, $true)
    if ($null -eq $function) { throw "Client rollback function '$name' was not found." }
    . ([scriptblock]::Create($function.Extent.Text))
}

$tempRoot = [IO.Path]::GetFullPath([IO.Path]::GetTempPath()).TrimEnd('\')
$fixture = Join-Path $tempRoot ('gcms-copy-rollback-' + [Guid]::NewGuid().ToString('N'))
New-Item -ItemType Directory -Path $fixture | Out-Null
try {
    $agent = Join-Path $fixture 'Agent'
    $lock = Join-Path $fixture 'LockScreen'
    $backup = Join-Path $fixture 'Backup'
    foreach ($path in @($agent, $lock, (Join-Path $backup 'Agent'), (Join-Path $backup 'LockScreen'))) {
        New-Item -ItemType Directory -Path $path -Force | Out-Null
    }
    [IO.File]::WriteAllText((Join-Path $backup 'Agent\agent.exe'), 'old-agent')
    [IO.File]::WriteAllText((Join-Path $backup 'LockScreen\screen.dll'), 'old-screen')
    [IO.File]::WriteAllText((Join-Path $agent 'agent.exe'), 'new-agent')
    [IO.File]::WriteAllText((Join-Path $lock 'screen.dll'), 'new-screen')
    $newAgent = Join-Path $agent 'introduced-agent.dll'
    $newLock = Join-Path $lock 'introduced-screen.dll'
    [IO.File]::WriteAllText($newAgent, 'new-agent-file')
    [IO.File]::WriteAllText($newLock, 'new-screen-file')
    $introduced = @([pscustomobject]@{ Component = 'Agent'; Path = $newAgent },
                    [pscustomobject]@{ Component = 'LockScreen'; Path = $newLock })

    $events = [System.Collections.Generic.List[string]]::new()
    Recover-ClientBeforeCopyCommit -BinariesTouched $true -BackupComplete $true `
        -BackupDirectory $backup -AgentDirectory $agent -LockDirectory $lock -IntroducedFiles $introduced `
        -StartupChanged $true -WasRunning $true `
        -RestoreAfterFiles { $events.Add('acl') } `
        -RestoreStartup { $events.Add('startup') } `
        -RestartService {
            if ([IO.File]::ReadAllText((Join-Path $agent 'agent.exe')) -ne 'old-agent') { throw 'Service would start before restoration.' }
            $events.Add('restart')
        }
    if (($events -join ',') -ne 'acl,startup,restart') { throw 'Previous service state and ACL were not restored in order.' }
    if ([IO.File]::ReadAllText((Join-Path $agent 'agent.exe')) -ne 'old-agent') { throw 'Agent binary was not restored.' }
    if ([IO.File]::ReadAllText((Join-Path $lock 'screen.dll')) -ne 'old-screen') { throw 'LockScreen binary was not restored.' }
    if ((Test-Path -LiteralPath $newAgent) -or (Test-Path -LiteralPath $newLock)) { throw 'Introduced binaries remain in the installed directories.' }
    if ([IO.File]::ReadAllText((Join-Path $backup 'IntroducedFiles\Agent\introduced-agent.dll')) -ne 'new-agent-file') { throw 'Introduced Agent binary was not preserved.' }
    if ([IO.File]::ReadAllText((Join-Path $backup 'IntroducedFiles\LockScreen\introduced-screen.dll')) -ne 'new-screen-file') { throw 'Introduced LockScreen binary was not preserved.' }

    $outside = Join-Path $fixture 'do-not-move.txt'
    [IO.File]::WriteAllText($outside, 'untouched')
    $rejected = $false
    try {
        Restore-ClientCopySnapshot -BackupDirectory $backup -AgentDirectory $agent -LockDirectory $lock -IntroducedFiles @([pscustomobject]@{ Component = 'Agent'; Path = $outside })
    }
    catch { $rejected = $true }
    if (-not $rejected -or [IO.File]::ReadAllText($outside) -ne 'untouched') { throw 'Out-of-scope rollback path was not rejected.' }
    $events.Clear()
    $rejected = $false
    try {
        Recover-ClientBeforeCopyCommit -BinariesTouched $true -BackupComplete $false `
            -BackupDirectory $backup -AgentDirectory $agent -LockDirectory $lock -IntroducedFiles @() `
            -StartupChanged $true -WasRunning $true -RestoreStartup { $events.Add('startup') } -RestartService { $events.Add('restart') }
    }
    catch { $rejected = $true }
    if (-not $rejected -or $events.Count -ne 0) { throw 'Service recovery must not run without a complete binary snapshot.' }
    $events.Clear()
    Recover-ClientBeforeCopyCommit -BinariesTouched $false -BackupComplete $false `
        -BackupDirectory '' -AgentDirectory $agent -LockDirectory $lock -IntroducedFiles @() `
        -StartupChanged $true -WasRunning $true -RestoreStartup { $events.Add('startup') } -RestartService { $events.Add('restart') }
    if (($events -join ',') -ne 'startup,restart') { throw 'A failure before copying must restore the original running service.' }
    $events.Clear()
    Recover-ClientBeforeCopyCommit -BinariesTouched $false -BackupComplete $false `
        -BackupDirectory '' -AgentDirectory $agent -LockDirectory $lock -IntroducedFiles @() `
        -StartupChanged $true -WasRunning $false -RestoreStartup { $events.Add('startup') } -RestartService { $events.Add('restart') }
    if (($events -join ',') -ne 'startup') { throw 'A previously stopped service must remain stopped.' }
    $configuration = Join-Path $fixture 'agent_config.json'
    [IO.File]::WriteAllText((Join-Path $backup 'agent_config.before-install.json'), 'original configuration')
    [IO.File]::WriteAllText($configuration, 'partial upgrade configuration')
    $events.Clear()
    Recover-ClientAfterDeploymentFailure -StopNewService { $events.Add('stop') } `
        -RestoreConfig {
            $events.Add('config')
            Restore-ClientConfigurationSnapshot -ConfigPath $configuration -BackupDirectory $backup -OriginallyPresent $true
        } `
        -RestoreServiceConfiguration { $events.Add('service-path') } `
        -RestoreFilesAndStartup {
            if ([IO.File]::ReadAllText($configuration) -ne 'original configuration') { throw 'Service would restart with incorrect configuration.' }
            $events.Add('files-and-startup')
        } -RestoreFirewall { $events.Add('firewall') }
    if (($events -join ',') -ne 'stop,config,service-path,files-and-startup,firewall') { throw 'Post-copy recovery order is unsafe.' }
    [IO.File]::WriteAllText($configuration, 'fresh configuration')
    Restore-ClientConfigurationSnapshot -ConfigPath $configuration -BackupDirectory $backup -OriginallyPresent $false
    if (Test-Path -LiteralPath $configuration) { throw 'Fresh configuration should be quarantined on rollback.' }
    if ([IO.File]::ReadAllText((Join-Path $backup 'agent_config.failed-install.json')) -ne 'fresh configuration') { throw 'Fresh configuration was not preserved for diagnosis.' }
    $events.Clear()
    $rejected = $false
    try {
        Recover-ClientAfterDeploymentFailure -StopNewService { throw 'service did not stop' } `
            -RestoreConfig { $events.Add('config') } -RestoreServiceConfiguration { $events.Add('service') } `
            -RestoreFilesAndStartup { $events.Add('restart') } -RestoreFirewall { $events.Add('firewall') }
    } catch { $rejected = $true }
    if (-not $rejected -or ($events -join ',') -ne 'firewall') { throw 'A service that failed to stop must prevent restoration and restart while cleaning its temporary firewall rule.' }
    $oldJson = '{"ServerHost":"old","ServerPort":5022,"UseHttps":true,"BackendDeviceId":"2ab7cf87-7c6e-4ed6-8a36-afd8b879ae8a","HeartbeatIntervalSeconds":9,"Custom":{"Keep":"value"}}'
    $newConfig = Update-ClientEndpointConfiguration -ExistingJson $oldJson -HostName 'new-server' -Port 5023 -Https $true | ConvertFrom-Json
    if ($newConfig.ServerHost -ne 'new-server' -or $newConfig.ServerPort -ne 5023 -or -not $newConfig.UseHttps -or
        $newConfig.BackendDeviceId -ne '2ab7cf87-7c6e-4ed6-8a36-afd8b879ae8a' -or $newConfig.HeartbeatIntervalSeconds -ne 9 -or $newConfig.Custom.Keep -ne 'value') {
        throw 'Endpoint changes must preserve identity and unrelated client configuration.'
    }
    $rejected = $false
    try { Update-ClientEndpointConfiguration -ExistingJson '["invalid"]' -HostName 'server' -Port 5022 -Https $true | Out-Null } catch { $rejected = $true }
    if (-not $rejected) { throw 'Invalid existing configuration must not be replaced.' }
    [IO.File]::WriteAllText($configuration, '{malformed')
    $rejected = $false
    try {
        Update-ClientEndpointConfiguration -ExistingJson (Get-Content -LiteralPath $configuration -Raw) -HostName 'server' -Port 5022 -Https $true | Out-Null
    } catch { $rejected = $true }
    if (-not $rejected -or [IO.File]::ReadAllText($configuration) -ne '{malformed') { throw 'Preflight must reject malformed configuration without changing it.' }
    foreach ($valid in @('192.168.29.98', 'gcms.local', '::1')) {
        Assert-ClientEndpoint -HostName $valid -Port 5022 -Https $true
    }
    foreach ($invalid in @(
        @{ Name = 'https://server'; Port = 5022; Https = $true },
        @{ Name = 'server'; Port = 0; Https = $true },
        @{ Name = 'server'; Port = 65536; Https = $true },
        @{ Name = 'server'; Port = 5022; Https = $false }
    )) {
        $rejected = $false
        try { Assert-ClientEndpoint -HostName $invalid.Name -Port $invalid.Port -Https $invalid.Https } catch { $rejected = $true }
        if (-not $rejected) { throw 'Invalid or insecure installer endpoint was accepted.' }
    }
    Write-Host 'PASS Client copy rollback restores prior files, quarantines new files, rejects out-of-scope paths, and restores prior service intent.'
}
finally {
    $resolvedFixture = (Resolve-Path -LiteralPath $fixture).Path
    if ($resolvedFixture -ne [IO.Path]::GetFullPath($fixture) -or -not $resolvedFixture.StartsWith($tempRoot + '\', [StringComparison]::OrdinalIgnoreCase)) {
        throw 'Refusing to remove an unexpected test fixture path.'
    }
    Remove-Item -LiteralPath $resolvedFixture -Recurse -Force
}
