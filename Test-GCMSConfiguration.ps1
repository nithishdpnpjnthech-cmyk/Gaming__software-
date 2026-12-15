<#
.SYNOPSIS
    Checks the GCMS configuration of this PC (Admin Server or development workstation) and reports each item as
    PASS, FAIL, ACTION REQUIRED, NOT CONFIGURED or INFO. Read-only: it changes nothing.
.DESCRIPTION
    Configuration files: Backend\.env and Frontend\.env present, valid TLS mode, the Frontend proxy pointing at the Backend
    endpoint, no Frontend .env.local overriding the endpoint, no secret-looking VITE_ variables, the Node trust file.
    Local mode: the trusted ASP.NET Core development certificate.
    LAN mode: approved certificate binding (present, unexpired, name/SAN, private key usable by this account, hostname/IP),
    Backend\appsettings.LanTls.json matching it, DNS resolution of the host to an IPv4 address of this PC, the firewall rule.
    Running services (when started): Backend health and readiness, SignalR route, Vite proxy.
    Also: PostgreSQL listening only on loopback, the latest GamingCafe.ClientSetup.exe, and no Client Agent service on this PC.
    Exit code 1 when any check FAILs.
.PARAMETER Mode
    Auto (default) reads GCMS_TLS_MODE from Backend\.env.
#>
[CmdletBinding()]
param([ValidateSet('Auto', 'Local', 'Lan')][string]$Mode = 'Auto', [switch]$PassThru)
Set-StrictMode -Version Latest
$ErrorActionPreference = 'Stop'
$root = $PSScriptRoot
. (Join-Path $root 'Scripts\Tools\Dev\GcmsDevHelpers.ps1')

function New-GcmsCheck {
    param([string]$Area, [string]$Check, [ValidateSet('PASS', 'FAIL', 'ACTION REQUIRED', 'NOT CONFIGURED', 'INFO')][string]$Status, [string]$Detail, [string]$Action = '')
    [pscustomobject]@{ Area = $Area; Check = $Check; Status = $Status; Detail = $Detail; Action = $Action }
}

function Get-GcmsEnvironmentFindings {
    # Pure: evaluates the parsed Backend\.env, Frontend\.env and Frontend\.env.local values.
    param([hashtable]$BackendEnv, [hashtable]$FrontendEnv, [hashtable]$FrontendLocalEnv = @{}, [bool]$BackendFileExists = $true,
          [bool]$FrontendFileExists = $true, [string]$ProcessNodeTls = $null)
    $area = 'Configuration'
    if (-not $BackendFileExists) { New-GcmsCheck $area 'Backend\.env' 'NOT CONFIGURED' 'Missing.' '.\Configure-GCMS.ps1 -Mode Local (or -Mode Lan)'; return }
    $mode = [string]$BackendEnv['GCMS_TLS_MODE']
    if ($mode -notin @('DevelopmentCertificate', 'LanCertificate', 'Production')) {
        New-GcmsCheck $area 'Backend TLS mode' 'FAIL' "GCMS_TLS_MODE '$mode' is not DevelopmentCertificate, LanCertificate or Production." '.\Configure-GCMS.ps1'
        return
    }
    $hostName = if ($BackendEnv['GCMS_SERVER_HOST']) { [string]$BackendEnv['GCMS_SERVER_HOST'] } else { 'localhost' }
    $port = if ($BackendEnv['GCMS_BACKEND_HTTPS_PORT']) { [string]$BackendEnv['GCMS_BACKEND_HTTPS_PORT'] } elseif ($mode -eq 'DevelopmentCertificate') { '7071' } else { '5022' }
    $endpoint = if ($mode -eq 'DevelopmentCertificate') { "https://localhost:$port" } else { "https://${hostName}:$port" }
    New-GcmsCheck $area 'Backend\.env' 'PASS' "Mode $mode, endpoint $endpoint, environment $(if ($BackendEnv['GCMS_ENVIRONMENT']) { $BackendEnv['GCMS_ENVIRONMENT'] } else { '(not set)' })."
    if ($mode -eq 'DevelopmentCertificate' -and $BackendEnv['GCMS_ENVIRONMENT'] -and $BackendEnv['GCMS_ENVIRONMENT'] -ne 'Development') {
        New-GcmsCheck $area 'Development certificate mode' 'FAIL' 'DevelopmentCertificate mode is only allowed with GCMS_ENVIRONMENT=Development.' '.\Configure-GCMS.ps1 -Mode Local'
    }
    if (-not $FrontendFileExists) { New-GcmsCheck $area 'Frontend\.env' 'NOT CONFIGURED' 'Missing.' ".\Configure-GCMS.ps1 -Mode $(if ($mode -eq 'LanCertificate') { 'Lan' } else { 'Local' })"; return }
    # Configure-GCMS writes both files together and labels the Frontend file with its profile; a label that disagrees with the
    # Backend's TLS mode means the two files were mixed by hand (for example one restored from another profile).
    $expectedLabel = switch ($mode) { 'DevelopmentCertificate' { 'Local' } 'LanCertificate' { 'Lan' } default { 'Production' } }
    $label = [string]$FrontendEnv['VITE_APP_ENVIRONMENT']
    if ($label -and $label -ne $expectedLabel) {
        New-GcmsCheck $area 'Profile consistency' 'ACTION REQUIRED' "Frontend\.env was written for '$label' but Backend\.env is in $mode mode." ".\Configure-GCMS.ps1 -Mode $expectedLabel"
    }
    $target = [string]$FrontendEnv['VITE_DEV_PROXY_TARGET']
    if ($mode -ne 'Production') {
        if ($target -ieq $endpoint) { New-GcmsCheck $area 'Frontend proxy target' 'PASS' "$target matches the Backend endpoint." }
        else { New-GcmsCheck $area 'Frontend proxy target' 'ACTION REQUIRED' "Frontend\.env proxies to '$target', the Backend endpoint is $endpoint." ".\Configure-GCMS.ps1 -Mode $(if ($mode -eq 'LanCertificate') { 'Lan' } else { 'Local' })" }
    }
    $conflicts = @(foreach ($key in @('VITE_DEV_PROXY_TARGET', 'VITE_DEV_PORT', 'VITE_API_BASE_URL')) {
        if ($FrontendLocalEnv.ContainsKey($key) -and [string]$FrontendLocalEnv[$key] -ne [string]$FrontendEnv[$key]) { $key }
    })
    if ($conflicts.Count -gt 0) { New-GcmsCheck $area 'Frontend .env.local' 'FAIL' "Overrides $($conflicts -join ', ') with a different value; Vite refuses to start." 'Delete those lines from Frontend\.env.local (Configure-GCMS.ps1 owns the endpoint).' }
    elseif ($FrontendLocalEnv.Count -gt 0) { New-GcmsCheck $area 'Frontend .env.local' 'INFO' 'Present; it does not change the endpoint.' }
    $secretKeys = @(@($FrontendEnv.Keys) + @($FrontendLocalEnv.Keys) | Where-Object { $_ -like 'VITE_*' -and $_ -match '(SECRET|PASSWORD|PASSWD|PRIVATE|CONNECTION|JWT|TOKEN|CREDENTIAL|API_?KEY)' } | Sort-Object -Unique)
    $secretValues = @(@($FrontendEnv.Keys) + @($FrontendLocalEnv.Keys) | Where-Object { $_ -like 'VITE_*' } | Where-Object {
        $value = if ($FrontendLocalEnv.ContainsKey($_)) { [string]$FrontendLocalEnv[$_] } else { [string]$FrontendEnv[$_] }
        $value -match '(?i)(password|pwd)\s*=|BEGIN [A-Z ]*PRIVATE KEY' } | Sort-Object -Unique)
    if ($secretKeys.Count + $secretValues.Count -gt 0) {
        New-GcmsCheck $area 'Browser-visible variables' 'FAIL' "VITE_ variables are published to every browser; these look like secrets: $(@($secretKeys + $secretValues | Sort-Object -Unique) -join ', ')." 'Remove them; secrets belong only in Backend configuration.'
    } else { New-GcmsCheck $area 'Browser-visible variables' 'PASS' 'No secret-looking VITE_ variables.' }
    if ($mode -eq 'LanCertificate') {
        $pem = [string]$FrontendEnv['GCMS_NODE_EXTRA_CA_CERTS']
        if (-not $pem) { New-GcmsCheck $area 'Node trust file' 'ACTION REQUIRED' 'GCMS_NODE_EXTRA_CA_CERTS is not set; the Vite proxy cannot validate the LAN certificate.' '.\Configure-GCMS.ps1 -Mode Lan' }
        elseif (-not (Test-Path -LiteralPath $pem -PathType Leaf)) { New-GcmsCheck $area 'Node trust file' 'ACTION REQUIRED' "$pem does not exist." '.\Configure-GCMS.ps1 -Mode Lan' }
        else { New-GcmsCheck $area 'Node trust file' 'PASS' $pem }
    }
    if ($ProcessNodeTls -eq '0') { New-GcmsCheck $area 'NODE_TLS_REJECT_UNAUTHORIZED' 'FAIL' 'Set to 0 in this environment: Node would accept any certificate.' 'Remove the variable (user and system environment).' }
}

function Get-GcmsPostgresExposure {
    # Pure: listening addresses of TCP 5432 -> finding.
    param([string[]]$ListenAddresses)
    if (-not $ListenAddresses -or $ListenAddresses.Count -eq 0) { return New-GcmsCheck 'Database' 'PostgreSQL listener' 'INFO' 'Nothing listens on TCP 5432 on this PC.' }
    $public = @($ListenAddresses | Where-Object { $_ -notin @('127.0.0.1', '::1') } | Sort-Object -Unique)
    if ($public.Count -eq 0) { return New-GcmsCheck 'Database' 'PostgreSQL listener' 'PASS' 'Loopback only.' }
    New-GcmsCheck 'Database' 'PostgreSQL listener' 'ACTION REQUIRED' "Listens on $($public -join ', '): reachable from the LAN unless the firewall blocks it." "Set listen_addresses = 'localhost' in postgresql.conf, or ensure no inbound firewall rule allows TCP 5432."
}

if ($env:GCMS_TEST_CONFIGURATION_FUNCTIONS_ONLY -eq '1') { return }

$results = New-Object System.Collections.Generic.List[object]
$backendPath = Join-Path $root 'Backend\.env'
$frontendPath = Join-Path $root 'Frontend\.env'
$backendEnv = Read-GcmsEnvFile $backendPath
$frontendEnv = Read-GcmsEnvFile $frontendPath
$frontendLocal = Read-GcmsEnvFile (Join-Path $root 'Frontend\.env.local')
foreach ($finding in @(Get-GcmsEnvironmentFindings -BackendEnv $backendEnv -FrontendEnv $frontendEnv -FrontendLocalEnv $frontendLocal `
        -BackendFileExists (Test-Path -LiteralPath $backendPath -PathType Leaf) -FrontendFileExists (Test-Path -LiteralPath $frontendPath -PathType Leaf) `
        -ProcessNodeTls $env:NODE_TLS_REJECT_UNAUTHORIZED)) { $results.Add($finding) }

$effectiveMode = if ($Mode -ne 'Auto') { $Mode } elseif ($backendEnv['GCMS_TLS_MODE'] -eq 'LanCertificate') { 'Lan' } elseif ($backendEnv['GCMS_TLS_MODE'] -eq 'DevelopmentCertificate') { 'Local' } else { 'None' }
$port = if ($backendEnv['GCMS_BACKEND_HTTPS_PORT']) { [int]$backendEnv['GCMS_BACKEND_HTTPS_PORT'] } elseif ($effectiveMode -eq 'Local') { 7071 } else { 5022 }
$serverHost = if ($effectiveMode -eq 'Lan' -and $backendEnv['GCMS_SERVER_HOST']) { [string]$backendEnv['GCMS_SERVER_HOST'] } else { 'localhost' }
$api = "https://${serverHost}:$port"
$resolution = $null

if ($effectiveMode -eq 'Local') {
    & dotnet dev-certs https --check --trust 2>$null | Out-Null
    if ($LASTEXITCODE -eq 0) { $results.Add((New-GcmsCheck 'TLS' 'Development certificate' 'PASS' 'Trusted ASP.NET Core development certificate present.')) }
    else { $results.Add((New-GcmsCheck 'TLS' 'Development certificate' 'ACTION REQUIRED' 'Missing or not trusted.' 'dotnet dev-certs https --trust')) }
}

if ($effectiveMode -eq 'Lan') {
    $bindingFile = Join-Path $env:ProgramData 'GamingCafe\Certs\approved-lan-binding.json'
    if (-not (Test-Path -LiteralPath $bindingFile -PathType Leaf)) {
        $results.Add((New-GcmsCheck 'TLS' 'Approved certificate binding' 'NOT CONFIGURED' 'No approved LAN certificate.' 'GCMS Server Certificate Manager (administrator) > Generate and Configure'))
    } else {
        $binding = Get-Content -LiteralPath $bindingFile -Raw | ConvertFrom-Json
        $scripts = Join-Path $root 'Scripts\Deployment\Scripts'
        . (Join-Path $scripts 'GcmsServerCertificateHelpers.ps1')
        . (Join-Path $scripts 'Test-LanCertificate.ps1')
        if ([string]$binding.Host -ine $serverHost -or [int]$binding.Port -ne $port) {
            $results.Add((New-GcmsCheck 'TLS' 'Endpoint matches approval' 'FAIL' "Backend\.env uses ${serverHost}:$port, the approval is $($binding.Host):$($binding.Port); the Backend refuses to start." 'Certificate Manager > Change endpoint, then .\Configure-GCMS.ps1 -Mode Lan'))
        } else { $results.Add((New-GcmsCheck 'TLS' 'Endpoint matches approval' 'PASS' "$($binding.Host):$($binding.Port), thumbprint $($binding.Thumbprint).")) }
        $readiness = Test-GcmsServerStartupReadiness -Binding $binding
        if ($readiness.Problems.Count -gt 0) { foreach ($p in $readiness.Problems) { $results.Add((New-GcmsCheck 'TLS' 'Certificate readiness' 'FAIL' $p)) } }
        else { $results.Add((New-GcmsCheck 'TLS' 'Certificate readiness' 'PASS' 'Present, unexpired, name/SAN match, private key usable by this account.')) }
        foreach ($w in $readiness.Warnings) { $results.Add((New-GcmsCheck 'TLS' 'Certificate notice' 'INFO' $w)) }
        $lanTlsFile = Join-Path $root 'Backend\appsettings.LanTls.json'
        $approval = if (Test-Path -LiteralPath $lanTlsFile -PathType Leaf) { (Get-Content -LiteralPath $lanTlsFile -Raw | ConvertFrom-Json).LanTls } else { $null }
        if ($approval -and [string]$approval.Thumbprint -ieq [string]$binding.Thumbprint -and [int]$approval.Port -eq [int]$binding.Port) { $results.Add((New-GcmsCheck 'TLS' 'appsettings.LanTls.json' 'PASS' 'Matches the approved binding.')) }
        else { $results.Add((New-GcmsCheck 'TLS' 'appsettings.LanTls.json' 'ACTION REQUIRED' 'Missing or different from the approved binding.' "& '$scripts\Invoke-GcmsCertificateLifecycle.ps1' -Action Sync -AdministratorAuthorized")) }
        $pem = [string]$frontendEnv['GCMS_NODE_EXTRA_CA_CERTS']
        if ($pem -and (Test-Path -LiteralPath $pem -PathType Leaf)) {
            if ((Get-GcmsCertificateFileSha256 -Path $pem) -eq ([string]$binding.Sha256).ToUpperInvariant()) { $results.Add((New-GcmsCheck 'TLS' 'Node trust file content' 'PASS' 'The approved public certificate (SHA-256 matches).')) }
            else { $results.Add((New-GcmsCheck 'TLS' 'Node trust file content' 'ACTION REQUIRED' 'Not the approved certificate (renewed or changed since export).' '.\Configure-GCMS.ps1 -Mode Lan')) }
        }
    }
    $localIpv4 = @(Get-NetIPAddress -AddressFamily IPv4 -ErrorAction SilentlyContinue | ForEach-Object { $_.IPAddress })
    $resolution = Get-GcmsHostResolution -HostName $serverHost -PreferredIp $backendEnv['GCMS_SERVER_IP']
    switch ($resolution.Status) {
        'Clear' { $results.Add((New-GcmsCheck 'Network' 'Host name resolution' 'PASS' "'$serverHost' resolves only to $($resolution.Text). Gaming PCs must resolve it the same way.")) }
        'Ambiguous' { $results.Add((New-GcmsCheck 'Network' 'Host name resolution' 'ACTION REQUIRED' "'$serverHost' resolves to $($resolution.Text). Gaming PCs may be given an address they cannot reach (the Agent tries each IPv4 address, 4 s each, but other tools may not)." ($resolution.Advice -join ' | '))) }
        'NotLocal' { $results.Add((New-GcmsCheck 'Network' 'Host name resolution' 'FAIL' "'$serverHost' resolves to $($resolution.Text), not to a Wi-Fi/Ethernet address of this PC." ($resolution.Advice -join ' | '))) }
        default { $results.Add((New-GcmsCheck 'Network' 'Host name resolution' 'FAIL' "'$serverHost' does not resolve to an IPv4 address." ($resolution.Advice -join ' | '))) }
    }
    if ($backendEnv['GCMS_SERVER_IP']) {
        if ($localIpv4 -contains $backendEnv['GCMS_SERVER_IP']) { $results.Add((New-GcmsCheck 'Network' 'Server IP on an adapter' 'PASS' $backendEnv['GCMS_SERVER_IP'])) }
        else { $results.Add((New-GcmsCheck 'Network' 'Server IP on an adapter' 'FAIL' "$($backendEnv['GCMS_SERVER_IP']) is not on any adapter (the network changed)." '.\Configure-GCMS.ps1 -Mode Lan')) }
    }
    $serverAdapter = if ($resolution.Selected) { $resolution.Selected.Adapter } else { $null }
    $backendExe = Join-Path $root 'Backend\bin\Debug\net10.0\GamingCafe.Api.exe'
    $coverage = Get-GcmsFirewallCoverage -Port $port -InterfaceAlias $serverAdapter -Program $backendExe
    $network = if ($coverage.Category) { "network '$serverAdapter' is $($coverage.Category)" } else { 'network category unknown' }
    switch ($coverage.Status) {
        'Open' {
            if ($coverage.Broad.Count -gt 0) {
                $results.Add((New-GcmsCheck 'Network' 'Firewall rule' 'ACTION REQUIRED' "TCP $port is reachable ($network), but through $($coverage.Broad -join ', '), which admits ANY remote address (often created by the Windows 'Allow access' prompt)." 'Add the LAN-scoped rule (.\Configure-GCMS.ps1 -Mode Lan -ConfigureFirewall, administrator), then disable the broad rule in Windows Defender Firewall.'))
            } else { $results.Add((New-GcmsCheck 'Network' 'Firewall rule' 'PASS' "TCP $port allowed for the Backend by $($coverage.Applicable -join ', ') ($network).")) }
        }
        'NotForThisNetwork' { $results.Add((New-GcmsCheck 'Network' 'Firewall rule' 'ACTION REQUIRED' "Rules exist for TCP $port ($($coverage.Rules -join ', ')) but none applies: $network." "If this is the cafe LAN, an administrator sets it to Private: Set-NetConnectionProfile -InterfaceAlias '$serverAdapter' -NetworkCategory Private")) }
        default { $results.Add((New-GcmsCheck 'Network' 'Firewall rule' 'ACTION REQUIRED' "No enabled inbound rule admits TCP $port to the Backend; gaming PCs cannot connect." '.\Configure-GCMS.ps1 -Mode Lan -ConfigureFirewall (administrator, LAN scope only).')) }
    }
}

if ($effectiveMode -ne 'None') {
    $health = Invoke-GcmsHttp -Url "$api/api/health" -TimeoutSec 5
    if ($health.Code -eq 200) {
        $results.Add((New-GcmsCheck 'Services' 'Backend health' 'PASS' "$api/api/health (certificate validated)."))
        $ready = Invoke-GcmsHttp -Url "$api/api/health/ready" -TimeoutSec 10
        $results.Add((New-GcmsCheck 'Services' 'Backend readiness (database)' $(if ($ready.Code -eq 200) { 'PASS' } else { 'FAIL' }) "HTTP $($ready.Code) $($ready.Error)"))
        $negotiate = Invoke-GcmsHttp -Url "$api/hubs/agent/negotiate?negotiateVersion=1" -Method POST -TimeoutSec 5
        $results.Add((New-GcmsCheck 'Services' 'SignalR route' $(if ($negotiate.Code -eq 401 -or $negotiate.Code -eq 200) { 'PASS' } else { 'FAIL' }) "HTTP $($negotiate.Code) (401 without a token is expected)."))
        if ($effectiveMode -eq 'Lan' -and $resolution -and $resolution.Entries.Count -gt 1) {
            # Each address the name resolves to, tested with the certificate still checked against the name.
            foreach ($entry in $resolution.Entries) {
                $probe = Invoke-GcmsHttp -Url "$api/api/health" -TimeoutSec 4 -ResolveAddress $entry.Address
                $results.Add((New-GcmsCheck 'Services' "Endpoint via $($entry.Address)" $(if ($probe.Code -eq 200 -and $entry.Kind -ne 'Virtual') { 'PASS' } else { 'INFO' }) $(if ($probe.Code -eq 200 -and $entry.Kind -eq 'Virtual') { "$api answers on $($entry.Address) from this PC, but it is a virtual-switch address that gaming PCs normally cannot reach." } elseif ($probe.Code -eq 200) { "$api answers on $($entry.Address) ($($entry.Kind)), certificate valid for $serverHost." } else { "$api does not answer on $($entry.Address) ($($entry.Kind)): $($probe.Error). Gaming PCs given this address cannot connect." })))
            }
        }
    } elseif ($health.ExitCode -eq 60 -or $health.ExitCode -eq 35) {
        $results.Add((New-GcmsCheck 'Services' 'Backend health' 'FAIL' "$api answered but TLS validation failed ($($health.Error))." 'Check the certificate (this report, TLS section).'))
    } else { $results.Add((New-GcmsCheck 'Services' 'Backend health' 'INFO' "Not running at $api ($($health.Error)). Start: .\Start-$(if ($effectiveMode -eq 'Lan') { 'Lan' } else { 'Local' })GCMS.ps1")) }
    $frontendPort = if ($frontendEnv['VITE_DEV_PORT']) { [int]$frontendEnv['VITE_DEV_PORT'] } else { 5173 }
    $proxy = Invoke-GcmsHttp -Url "http://127.0.0.1:$frontendPort/api/health" -TimeoutSec 5
    if ($proxy.Code -eq 200) { $results.Add((New-GcmsCheck 'Services' 'Admin dashboard proxy' 'PASS' "http://localhost:$frontendPort -> $api")) }
    elseif ($proxy.Code -eq 0) { $results.Add((New-GcmsCheck 'Services' 'Admin dashboard proxy' 'INFO' "Vite is not running on port $frontendPort.")) }
    else { $results.Add((New-GcmsCheck 'Services' 'Admin dashboard proxy' 'FAIL' "HTTP $($proxy.Code): Vite runs but cannot reach $api." 'Restart with the Start script; check Frontend\.env')) }
}

$pgListen = @(Get-NetTCPConnection -State Listen -LocalPort 5432 -ErrorAction SilentlyContinue | ForEach-Object { $_.LocalAddress })
$pgFinding = Get-GcmsPostgresExposure -ListenAddresses $pgListen
if ($pgFinding.Status -eq 'ACTION REQUIRED') {
    # Which inbound rules would admit PostgreSQL (port rules and program rules for the listening postgres.exe).
    $pgPids = @(Get-NetTCPConnection -State Listen -LocalPort 5432 -ErrorAction SilentlyContinue | ForEach-Object { $_.OwningProcess } | Select-Object -Unique)
    $pgExe = @($pgPids | ForEach-Object { (Get-Process -Id $_ -ErrorAction SilentlyContinue).Path } | Where-Object { $_ }) | Select-Object -First 1
    $open = @(Get-GcmsInboundTcpAllowRules -Port 5432 -Program $pgExe)
    if ($open.Count -eq 0) { $pgFinding = New-GcmsCheck 'Database' 'PostgreSQL listener' 'INFO' "Listens on $(@($pgListen | Sort-Object -Unique) -join ', '); no inbound firewall rule admits TCP 5432, so the LAN cannot reach it." }
    else { $pgFinding = New-GcmsCheck 'Database' 'PostgreSQL listener' 'ACTION REQUIRED' "Listens on all interfaces and inbound rule(s) $(@($open | ForEach-Object { "'$($_.DisplayName)' [$($_.Profile)]" }) -join ', ') admit it." "Disable those rules (GCMS never needs PostgreSQL from the LAN) or set listen_addresses = 'localhost' in postgresql.conf." }
}
$results.Add($pgFinding)

$setup = Get-GcmsLatestClientSetup -RepositoryRoot $root
if ($setup) { $results.Add((New-GcmsCheck 'Release' 'Client Setup' 'PASS' $setup)) }
else { $results.Add((New-GcmsCheck 'Release' 'Client Setup' 'NOT CONFIGURED' 'No Release\*\Client\GamingCafe.ClientSetup.exe.' 'Scripts\Deployment\Scripts\Build-ProductionRelease.ps1')) }
if (Get-Service -Name 'GamingCafeClientAgent' -ErrorAction SilentlyContinue) {
    $results.Add((New-GcmsCheck 'Safety' 'Client Agent on this PC' 'ACTION REQUIRED' 'The gaming-PC Agent service is installed on the Admin Server / development PC.' 'Uninstall it (Uninstall-ClientSuite.ps1 keeps data by default); use .\Start-LocalGCMS.ps1 -WithAgent for development.'))
} else { $results.Add((New-GcmsCheck 'Safety' 'Client Agent on this PC' 'PASS' 'Not installed (correct for the Admin Server).')) }

if ($PassThru) { return $results }
$colors = @{ 'PASS' = 'Green'; 'FAIL' = 'Red'; 'ACTION REQUIRED' = 'Yellow'; 'NOT CONFIGURED' = 'Yellow'; 'INFO' = 'Gray' }
"GCMS configuration check - mode $effectiveMode - $(Get-Date -Format 'yyyy-MM-dd HH:mm')"
foreach ($r in $results) {
    Write-Host ('[{0,-15}] {1,-13} {2}: {3}' -f $r.Status, $r.Area, $r.Check, $r.Detail) -ForegroundColor $colors[$r.Status]
    if ($r.Action) { Write-Host ('{0,32}-> {1}' -f '', $r.Action) }
}
$summary = $results | Group-Object Status | ForEach-Object { "$($_.Name) $($_.Count)" }
"Summary: $($summary -join '; ')"
if (@($results | Where-Object Status -eq 'FAIL').Count -gt 0) { exit 1 }
exit 0
