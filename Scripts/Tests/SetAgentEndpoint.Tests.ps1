# Set-AgentEndpoint.ps1 runs on Windows PowerShell 5.1, installs only the verified public certificate and migrates through the
# Agent. The trust check is exercised with throw-away certificates created in memory; nothing is installed.
Set-StrictMode -Version Latest
$ErrorActionPreference = 'Stop'
$path = (Resolve-Path (Join-Path $PSScriptRoot '..\Deployment\Scripts\Set-AgentEndpoint.ps1')).Path
$text = [IO.File]::ReadAllText($path)
$checks = 0
function Assert-True([bool]$Condition, [string]$Message) { $script:checks++; if (-not $Condition) { throw "FAILED: $Message" } }
$tokens = $null; $errors = $null
$ast = [System.Management.Automation.Language.Parser]::ParseFile($path, [ref]$tokens, [ref]$errors)
Assert-True ($errors.Count -eq 0) 'the script parses'
Assert-True ($text -notmatch '#Requires -Version 7') 'the script runs on the Windows PowerShell 5.1 that every gaming PC has'
$function = $ast.Find({ param($n) $n -is [System.Management.Automation.Language.FunctionDefinitionAst] -and $n.Name -eq 'Test-GcmsEndpointTrustCertificate' }, $true)
. ([scriptblock]::Create($function.Extent.Text))

Add-Type -AssemblyName System.Security
function New-TestCertificate([string[]]$Dns, [bool]$ServerAuth = $true, [bool]$Ca = $false, [int]$Days = 30) {
    $rsa = [Security.Cryptography.RSA]::Create(2048)
    $request = New-Object Security.Cryptography.X509Certificates.CertificateRequest('CN=test', $rsa, [Security.Cryptography.HashAlgorithmName]::SHA256, [Security.Cryptography.RSASignaturePadding]::Pkcs1)
    $san = New-Object Security.Cryptography.X509Certificates.SubjectAlternativeNameBuilder
    foreach ($name in $Dns) { $ip = $null; if ([Net.IPAddress]::TryParse($name, [ref]$ip)) { $san.AddIpAddress($ip) } else { $san.AddDnsName($name) } }
    $request.CertificateExtensions.Add($san.Build())
    $oids = New-Object Security.Cryptography.OidCollection
    [void]$oids.Add((New-Object Security.Cryptography.Oid($(if ($ServerAuth) { '1.3.6.1.5.5.7.3.1' } else { '1.3.6.1.5.5.7.3.2' }))))
    $request.CertificateExtensions.Add((New-Object Security.Cryptography.X509Certificates.X509EnhancedKeyUsageExtension($oids, $false)))
    if ($Ca) { $request.CertificateExtensions.Add((New-Object Security.Cryptography.X509Certificates.X509BasicConstraintsExtension($true, $false, 0, $true))) }
    $cert = $request.CreateSelfSigned([DateTimeOffset]::UtcNow.AddMinutes(-5), [DateTimeOffset]::UtcNow.AddDays($Days))
    $bytes = $cert.Export([Security.Cryptography.X509Certificates.X509ContentType]::Cert)
    $sha = [Security.Cryptography.SHA256]::Create()
    try { $hash = [BitConverter]::ToString($sha.ComputeHash($bytes)).Replace('-', '') } finally { $sha.Dispose() }
    $cert.Dispose(); $rsa.Dispose()
    [pscustomobject]@{ Bytes = $bytes; Sha = $hash }
}

$good = New-TestCertificate -Dns @('cafe-server', '172.20.10.3')
Assert-True ($null -eq (Test-GcmsEndpointTrustCertificate -Bytes $good.Bytes -ExpectedSha256 $good.Sha -HostName 'cafe-server')) 'a matching server certificate for the hostname is accepted'
Assert-True ($null -eq (Test-GcmsEndpointTrustCertificate -Bytes $good.Bytes -ExpectedSha256 $good.Sha.ToLowerInvariant() -HostName '172.20.10.3')) 'an IP SAN is accepted and the fingerprint is case-insensitive'
Assert-True ((Test-GcmsEndpointTrustCertificate -Bytes $good.Bytes -ExpectedSha256 ('0' * 64) -HostName 'cafe-server') -match 'does not match') 'a different fingerprint is refused (no silent trust)'
$code = (($good.Sha -replace '[^0-9A-Fa-f]', '').Substring(0, 20) -split '(.{4})' | Where-Object { $_ }) -join '-'
Assert-True ($null -eq (Test-GcmsEndpointTrustCertificate -Bytes $good.Bytes -ExpectedSha256 $code -HostName 'cafe-server')) 'the 20-character pairing code from the Admin PC is accepted'
Assert-True ((Test-GcmsEndpointTrustCertificate -Bytes $good.Bytes -ExpectedSha256 ('FFFF-' + $code.Substring(5)) -HostName 'cafe-server') -match 'does not match') 'a wrong pairing code is refused'
Assert-True ((Test-GcmsEndpointTrustCertificate -Bytes $good.Bytes -ExpectedSha256 $code.Substring(0, 9) -HostName 'cafe-server') -match '20-character pairing code') 'a shortened code is refused'
Assert-True ($text -match 'return \$false   # capture only' -and $text -match '\[switch\]\$FetchFromServer' -and $text -match 'GCMS_SET_ENDPOINT_FUNCTIONS_ONLY') 'fetching captures the certificate and rejects the connection (never trust-all)'
Assert-True ((Test-GcmsEndpointTrustCertificate -Bytes $good.Bytes -ExpectedSha256 $good.Sha -HostName 'other-server') -match 'does not name') 'a certificate for another name is refused'
$client = New-TestCertificate -Dns @('cafe-server') -ServerAuth $false
Assert-True ((Test-GcmsEndpointTrustCertificate -Bytes $client.Bytes -ExpectedSha256 $client.Sha -HostName 'cafe-server') -match 'Server Authentication') 'a certificate without Server Authentication is refused'
$ca = New-TestCertificate -Dns @('cafe-server') -Ca $true
Assert-True ((Test-GcmsEndpointTrustCertificate -Bytes $ca.Bytes -ExpectedSha256 $ca.Sha -HostName 'cafe-server') -match 'certificate authority') 'a certificate authority is refused'
Assert-True ((Test-GcmsEndpointTrustCertificate -Bytes ([byte[]](1, 2, 3)) -ExpectedSha256 $good.Sha -HostName 'cafe-server') -match 'Only a single public') 'a non-certificate file is refused'

$guard = $text.IndexOf('& $agentExe --check-session-guard'); $import = $text.IndexOf('$store.Add('); $migrate = $text.IndexOf('& $agentExe --set-endpoint')
Assert-True ($guard -gt 0 -and $guard -lt $import -and $import -lt $migrate) 'session guard, then verified trust, then the Agent migration'
Assert-True ($text -match '\$store\.Remove\(\$match\)') 'a certificate added by a failed run is removed again'
"PASS: $checks endpoint migration checks"
