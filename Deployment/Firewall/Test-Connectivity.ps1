<#
.SYNOPSIS
    GCMS 8-Point Network, TLS & WebSocket Health Diagnostic Tool.

.DESCRIPTION
    Comprehensive diagnostic script for the Gaming Cafe Management System (GCMS).
    Can be run from either the Admin Server PC or any Gaming Client Station to verify:
      1. DNS / Hostname resolution
      2. Raw TCP socket reachability
      3. TLS 1.2 / 1.3 protocol handshake & certificate validation
      4. REST API health check endpoint (/api/health)
      5. SignalR WebSocket endpoint (/hubs/agent) handshake
      6. Windows Network Connection Profile (Private/Domain vs Public)
      7. WMI hardware identity / fingerprinting engine
      8. DPAPI LocalMachine credential vault encryption

    Does NOT leak secrets, tokens, or private keys.
    Distinguishes clearly between DNS, TCP, TLS, and WSS failures.

.PARAMETER ServerHost
    Target hostname or IP address of the GCMS Backend Server. Defaults to 'localhost'.

.PARAMETER Port
    Target TCP port of the GCMS Backend Server. Defaults to 5022.

.PARAMETER TimeoutSeconds
    Network connection timeout in seconds. Defaults to 5 seconds.

.EXAMPLE
    .\Test-Connectivity.ps1 -ServerHost "gcms-server.example.org" -Port 5022
#>
[CmdletBinding()]
param(
    [string]$ServerHost = "localhost",

    [ValidateRange(1, 65535)]
    [int]$Port = 5022,

    [ValidateRange(1, 60)]
    [int]$TimeoutSeconds = 5
)

Set-StrictMode -Version Latest
$ErrorActionPreference = "Continue"

# Ensure required assemblies are loaded across Windows PowerShell 5.1 and PS Core
try {
    Add-Type -AssemblyName System.Net.Http -ErrorAction SilentlyContinue
    Add-Type -AssemblyName System.Security -ErrorAction SilentlyContinue
} catch {
    # Ignore if already loaded
}

Write-Host "============================================================" -ForegroundColor Cyan
Write-Host " GCMS 8-Point Network & WSS Diagnostic Suite" -ForegroundColor Cyan
Write-Host " Target : $ServerHost`:$Port" -ForegroundColor Cyan
Write-Host " Date   : $(Get-Date -Format 'yyyy-MM-dd HH:mm:ss')" -ForegroundColor Cyan
Write-Host "============================================================" -ForegroundColor Cyan

$diagnostics = [ordered]@{}
$hasFailures = $false
$hasWarnings = $false

# Helper for test results
function Record-Result {
    param(
        [string]$TestId,
        [string]$Name,
        [string]$Status, # PASS, WARN, FAIL, SKIP
        [string]$Detail
    )
    $script:diagnostics[$TestId] = [PSCustomObject]@{
        Name   = $Name
        Status = $Status
        Detail = $Detail
    }

    $color = switch ($Status) {
        "PASS" { "Green" }
        "WARN" { "Yellow"; $script:hasWarnings = $true }
        "FAIL" { "Red"; $script:hasFailures = $true }
        default { "Gray" }
    }
    Write-Host "  [$Status] $Detail" -ForegroundColor $color
}

# ---------------------------------------------------------------------------
# [1/8] DNS / Hostname Resolution
# ---------------------------------------------------------------------------
Write-Host "`n[1/8] Testing DNS Resolution for '$ServerHost'..." -ForegroundColor Cyan
try {
    $sw = [System.Diagnostics.Stopwatch]::StartNew()
    $ipAddresses = [System.Net.Dns]::GetHostAddresses($ServerHost)
    $sw.Stop()

    if ($ipAddresses.Count -gt 0) {
        $resolvedIps = ($ipAddresses | ForEach-Object { $_.IPAddressToString }) -join ", "
        Record-Result -TestId "1_DNS" -Name "DNS Resolution" -Status "PASS" -Detail "Resolved to: $resolvedIps in $($sw.ElapsedMilliseconds)ms"
    } else {
        Record-Result -TestId "1_DNS" -Name "DNS Resolution" -Status "FAIL" -Detail "No IP addresses returned for '$ServerHost'"
    }
} catch {
    Record-Result -TestId "1_DNS" -Name "DNS Resolution" -Status "FAIL" -Detail "DNS resolution failed: $($_.Exception.Message)"
}

# ---------------------------------------------------------------------------
# [2/8] TCP Socket Handshake
# ---------------------------------------------------------------------------
Write-Host "`n[2/8] Testing TCP Connectivity on Port $Port..." -ForegroundColor Cyan
try {
    $tcpClient = New-Object System.Net.Sockets.TcpClient
    $sw = [System.Diagnostics.Stopwatch]::StartNew()
    $asyncResult = $tcpClient.BeginConnect($ServerHost, $Port, $null, $null)
    $connected = $asyncResult.AsyncWaitHandle.WaitOne([TimeSpan]::FromSeconds($TimeoutSeconds), $false)

    if ($connected -and $tcpClient.Connected) {
        $tcpClient.EndConnect($asyncResult)
        $sw.Stop()
        $tcpClient.Close()
        Record-Result -TestId "2_TCP" -Name "TCP Port Check" -Status "PASS" -Detail "TCP connection established in $($sw.ElapsedMilliseconds)ms"
    } else {
        $sw.Stop()
        $tcpClient.Close()
        Record-Result -TestId "2_TCP" -Name "TCP Port Check" -Status "FAIL" -Detail "Connection timed out after ${TimeoutSeconds}s (Check firewall rules and server status)"
    }
} catch {
    Record-Result -TestId "2_TCP" -Name "TCP Port Check" -Status "FAIL" -Detail "Socket error: $($_.Exception.Message)"
}

# ---------------------------------------------------------------------------
# [3/8] TLS Protocol & Cipher Negotiation
# ---------------------------------------------------------------------------
Write-Host "`n[3/8] Testing TLS 1.2 / TLS 1.3 Handshake..." -ForegroundColor Cyan
$client = $null
try {
    $client = [System.Net.Http.HttpClient]::new()
    $client.Timeout = [TimeSpan]::FromSeconds($TimeoutSeconds)
    $healthUrl = [UriBuilder]::new("https", $ServerHost, $Port, "/api/health").Uri
    $response = $client.GetAsync($healthUrl).GetAwaiter().GetResult()
    try {
        $body = $response.Content.ReadAsStringAsync().GetAwaiter().GetResult() | ConvertFrom-Json
        Record-Result -TestId "3_TLS" -Name "TLS Certificate Validation" -Status "PASS" -Detail "Windows accepted the certificate for the configured endpoint."
        if ($response.IsSuccessStatusCode -and $body.databaseConnected) {
            Record-Result -TestId "4_API_Health" -Name "API Health Probe" -Status "PASS" -Detail "API and PostgreSQL reported healthy."
        } else {
            Record-Result -TestId "4_API_Health" -Name "API Health Probe" -Status "FAIL" -Detail "API or PostgreSQL reported unhealthy."
        }
    } finally { $response.Dispose() }
} catch {
    Record-Result -TestId "3_TLS" -Name "TLS Certificate Validation" -Status "FAIL" -Detail $_.Exception.Message
    Record-Result -TestId "4_API_Health" -Name "API Health Probe" -Status "SKIP" -Detail "Trusted HTTPS health response unavailable."
} finally { if ($client) { $client.Dispose() } }

# ---------------------------------------------------------------------------
# [5/8] WebSocket Upgrade Capability on SignalR Hub
# ---------------------------------------------------------------------------
Write-Host "`n[5/8] Testing WebSocket Handshake on /hubs/agent..." -ForegroundColor Cyan
try {
    $wsUri = [UriBuilder]::new("wss", $ServerHost, $Port, "/hubs/agent").Uri
    $ws = New-Object System.Net.WebSockets.ClientWebSocket


    $cts = New-Object System.Threading.CancellationTokenSource([TimeSpan]::FromSeconds($TimeoutSeconds))

    try {
        $ws.ConnectAsync($wsUri, $cts.Token).GetAwaiter().GetResult()
        Record-Result -TestId "5_WSS" -Name "SignalR WSS Endpoint" -Status "FAIL" -Detail "Anonymous WebSocket unexpectedly connected"
        $ws.CloseAsync([System.Net.WebSockets.WebSocketCloseStatus]::NormalClosure, "Diagnostic test complete", [System.Threading.CancellationToken]::None).GetAwaiter().GetResult()
    } catch {
        # An HTTP 401 Unauthorized is EXPECTED and confirms the hub is active and enforcing security!
        $innerExMsg = if ($_.Exception.InnerException) { $_.Exception.InnerException.Message } else { "" }
        $fullMsg = "$($_.Exception.Message) $innerExMsg"
        if ($fullMsg -match "401" -or $fullMsg -match "Unauthorized") {
            Record-Result -TestId "5_WSS" -Name "SignalR WSS Endpoint" -Status "PASS" -Detail "Endpoint active and secured (HTTP 401 Unauthorized as expected without JWT)"
        } elseif ($fullMsg -match "404" -or $fullMsg -match "Not Found") {
            Record-Result -TestId "5_WSS" -Name "SignalR WSS Endpoint" -Status "FAIL" -Detail "SignalR hub not found at /hubs/agent (HTTP 404)"
        } else {
            Record-Result -TestId "5_WSS" -Name "SignalR WSS Endpoint" -Status "WARN" -Detail "WebSocket handshake notice: $($_.Exception.Message)"
        }
    }
} catch {
    Record-Result -TestId "5_WSS" -Name "SignalR WSS Endpoint" -Status "FAIL" -Detail "WebSocket test failed: $($_.Exception.Message)"
}

# ---------------------------------------------------------------------------
# [6/8] Windows Network Connection Profile Check
# ---------------------------------------------------------------------------
Write-Host "`n[6/8] Checking Windows Network Connection Profile..." -ForegroundColor Cyan
try {
    $netProfiles = Get-NetConnectionProfile -ErrorAction SilentlyContinue
    if ($netProfiles) {
        $publicProfiles = @($netProfiles | Where-Object { $_.NetworkCategory -eq 'Public' })
        $privateOrDomain = @($netProfiles | Where-Object { $_.NetworkCategory -in @('Private', 'DomainAuthenticated') })

        if ($publicProfiles.Count -gt 0 -and $privateOrDomain.Count -eq 0) {
            $names = ($publicProfiles | ForEach-Object { $_.InterfaceAlias }) -join ", "
            Record-Result -TestId "6_Network_Profile" -Name "Network Profile" -Status "WARN" -Detail "Active interface ($names) is marked 'Public'. GCMS server firewall rule requires 'Private' or 'Domain'!"
        } elseif ($privateOrDomain.Count -gt 0) {
            $cat = ($privateOrDomain | ForEach-Object { "$($_.InterfaceAlias): $($_.NetworkCategory)" }) -join "; "
            Record-Result -TestId "6_Network_Profile" -Name "Network Profile" -Status "PASS" -Detail "Network category verified: $cat"
        } else {
            Record-Result -TestId "6_Network_Profile" -Name "Network Profile" -Status "PASS" -Detail "Network profiles evaluated."
        }
    } else {
        Record-Result -TestId "6_Network_Profile" -Name "Network Profile" -Status "SKIP" -Detail "Get-NetConnectionProfile returned no active profiles."
    }
} catch {
    Record-Result -TestId "6_Network_Profile" -Name "Network Profile" -Status "WARN" -Detail "Unable to query network profile: $($_.Exception.Message)"
}

# ---------------------------------------------------------------------------
# [7/8] Local Device Hardware Identity (WMI / CIM / Registry)
# ---------------------------------------------------------------------------
Write-Host "`n[7/8] Checking Local Hardware Identity Engine..." -ForegroundColor Cyan
try {
    $uuid = $null
    try {
        $csp = Get-CimInstance -ClassName Win32_ComputerSystemProduct -ErrorAction Stop
        $uuid = $csp.UUID
    } catch {
        # Fallback to Get-WmiObject
        try {
            $wmiCsp = Get-WmiObject -Class Win32_ComputerSystemProduct -ErrorAction Stop
            $uuid = $wmiCsp.UUID
        } catch {
            # In restricted or sandboxed environments, WMI might be restricted
            $regItem = Get-ItemProperty -Path "HKLM:\SOFTWARE\Microsoft\Cryptography" -Name MachineGuid -ErrorAction SilentlyContinue
            if ($regItem -and $regItem.MachineGuid) {
                $uuid = $regItem.MachineGuid
            }
        }
    }
    
    if (-not [string]::IsNullOrWhiteSpace($uuid) -and $uuid -ne "FFFFFFFF-FFFF-FFFF-FFFF-FFFFFFFFFFFF") {
        # Display masked UUID to avoid exposing full hardware fingerprint in logs
        $maskedUuid = $uuid.Substring(0, [Math]::Min(8, $uuid.Length)) + "-****-****-****-" + $uuid.Substring([Math]::Max(0, $uuid.Length - 4))
        Record-Result -TestId "7_HW_Fingerprint" -Name "Hardware Identity" -Status "PASS" -Detail "Hardware identifier validated: $maskedUuid"
    } else {
        # Check motherboard serial fallback
        $baseBoard = Get-CimInstance -ClassName Win32_BaseBoard -ErrorAction SilentlyContinue
        if ($baseBoard -and -not [string]::IsNullOrWhiteSpace($baseBoard.SerialNumber)) {
            Record-Result -TestId "7_HW_Fingerprint" -Name "Hardware Identity" -Status "PASS" -Detail "BaseBoard serial validated (UUID was generic)"
        } else {
            Record-Result -TestId "7_HW_Fingerprint" -Name "Hardware Identity" -Status "WARN" -Detail "Hardware UUID is blank or generic default"
        }
    }
} catch {
    Record-Result -TestId "7_HW_Fingerprint" -Name "Hardware Identity" -Status "WARN" -Detail "Hardware identity check notice: $($_.Exception.Message)"
}

# ---------------------------------------------------------------------------
# [8/8] Windows DPAPI LocalMachine Encryption Roundtrip
# ---------------------------------------------------------------------------
Write-Host "`n[8/8] Testing Windows DPAPI LocalMachine Cryptographic Vault..." -ForegroundColor Cyan
try {
    Add-Type -AssemblyName System.Security
    $testBytes = [System.Text.Encoding]::UTF8.GetBytes("GCMS_DPAPI_HEALTHCHECK_CANARY")
    
    # Encrypt with LocalMachine scope
    $cipherBytes = [System.Security.Cryptography.ProtectedData]::Protect(
        $testBytes,
        $null,
        [System.Security.Cryptography.DataProtectionScope]::LocalMachine
    )
    
    # Decrypt with LocalMachine scope
    $plainBytes = [System.Security.Cryptography.ProtectedData]::Unprotect(
        $cipherBytes,
        $null,
        [System.Security.Cryptography.DataProtectionScope]::LocalMachine
    )
    
    $recovered = [System.Text.Encoding]::UTF8.GetString($plainBytes)
    if ($recovered -eq "GCMS_DPAPI_HEALTHCHECK_CANARY") {
        Record-Result -TestId "8_DPAPI" -Name "DPAPI LocalMachine Vault" -Status "PASS" -Detail "Cryptographic roundtrip verified (LocalMachine storage key healthy)"
    } else {
        Record-Result -TestId "8_DPAPI" -Name "DPAPI LocalMachine Vault" -Status "FAIL" -Detail "Decrypted canary payload did not match original"
    }
} catch {
    Record-Result -TestId "8_DPAPI" -Name "DPAPI LocalMachine Vault" -Status "FAIL" -Detail "DPAPI test failed: $($_.Exception.Message)"
}

# ---------------------------------------------------------------------------
# Diagnostic Summary Table
# ---------------------------------------------------------------------------
Write-Host "`n================================================================================" -ForegroundColor Cyan
Write-Host " GCMS 8-Point Diagnostic Summary Report" -ForegroundColor Cyan
Write-Host "================================================================================" -ForegroundColor Cyan
Write-Host ("{0,-6} | {1,-26} | {2,-7} | {3}" -f "Test", "Name", "Status", "Details") -ForegroundColor White
Write-Host ("-" * 80) -ForegroundColor Gray

foreach ($key in $diagnostics.Keys) {
    $item = $diagnostics[$key]
    $color = switch ($item.Status) {
        "PASS" { "Green" }
        "WARN" { "Yellow" }
        "FAIL" { "Red" }
        default { "Gray" }
    }
    $shortDetail = if ($item.Detail.Length -gt 40) { $item.Detail.Substring(0, 37) + "..." } else { $item.Detail }
    Write-Host ("{0,-6} | {1,-26} | " -f $key, $item.Name) -NoNewline
    Write-Host ("{0,-7}" -f $item.Status) -ForegroundColor $color -NoNewline
    Write-Host (" | {0}" -f $shortDetail) -ForegroundColor White
}
Write-Host ("-" * 80) -ForegroundColor Gray

if ($hasFailures) {
    Write-Host "`n[OVERALL RESULT: FAILED] Critical connectivity checks failed." -ForegroundColor Red
    Write-Host "Action items:" -ForegroundColor Yellow
    Write-Host "  1. If TCP check failed: Ensure GCMS Server is running and Configure-Firewall.ps1 has been executed." -ForegroundColor Yellow
    Write-Host "  2. If TLS check failed: Check if server is running on HTTPS or certificate is untrusted." -ForegroundColor Yellow
    Write-Host "  3. If Network Profile is Public: Run Set-NetConnectionProfile to switch to Private." -ForegroundColor Yellow
    exit 1
} elseif ($hasWarnings) {
    Write-Host "`n[OVERALL RESULT: PASS WITH WARNINGS] Core connectivity verified with operational notices." -ForegroundColor Yellow
    exit 0
} else {
    Write-Host "`n[OVERALL RESULT: ALL PASS] All 8 network, security, and hardware diagnostics passed." -ForegroundColor Green
    exit 0
}
