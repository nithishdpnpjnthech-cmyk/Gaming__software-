# Endpoint change / renewal decisions and PEM export of Invoke-GcmsCertificateLifecycle.ps1 (pure functions; no store changes).
Set-StrictMode -Version Latest
$ErrorActionPreference = 'Stop'
$checks = 0
function Assert-True([bool]$Condition, [string]$Message) { $script:checks++; if (-not $Condition) { throw "FAILED: $Message" } }
$env:GCMS_CERT_LIFECYCLE_FUNCTIONS_ONLY = '1'
try { . (Join-Path $PSScriptRoot '..\Deployment\Scripts\Invoke-GcmsCertificateLifecycle.ps1') } finally { Remove-Item Env:GCMS_CERT_LIFECYCLE_FUNCTIONS_ONLY }

$binding = [pscustomobject]@{ Host = 'cafe-server'; IpAddress = '192.168.29.98'; Port = 5022; Thumbprint = ('A' * 40) }
Assert-True ((Get-GcmsEndpointPlan $binding @('cafe-server') @('192.168.29.98') 'cafe-server' '192.168.29.98' 5022 $false) -eq 'Unchanged') 'the same endpoint changes nothing'
Assert-True ((Get-GcmsEndpointPlan $binding @('cafe-server') @('192.168.29.98') 'cafe-server' '172.20.10.3' 5022 $false) -eq 'NewCertificate') 'a new IP outside the SANs needs a new certificate'
Assert-True ((Get-GcmsEndpointPlan $binding @('cafe-server') @('192.168.29.98', '172.20.10.3') 'cafe-server' '172.20.10.3' 5022 $false) -eq 'Rebind') 'a new IP already covered by the certificate reuses it (no needless regeneration)'
Assert-True ((Get-GcmsEndpointPlan $binding @('cafe-server') @('192.168.29.98') 'cafe-server' '192.168.29.98' 6022 $false) -eq 'Rebind') 'a port change reuses the certificate'
Assert-True ((Get-GcmsEndpointPlan $binding @('cafe-server') @('192.168.29.98') 'other-server' '192.168.29.98' 5022 $false) -eq 'NewCertificate') 'a new hostname outside the SANs needs a new certificate'
Assert-True ((Get-GcmsEndpointPlan $binding @('cafe-server') @('192.168.29.98') 'cafe-server' '192.168.29.98' 5022 $true) -eq 'NewCertificate') 'renewal always generates a new certificate'
Assert-True ((Get-GcmsEndpointPlan $null @() @() 'cafe-server' '192.168.29.98' 5022 $false) -eq 'NewCertificate') 'without an approval nothing is reused'

$rsa = [Security.Cryptography.RSA]::Create(2048)
$request = New-Object Security.Cryptography.X509Certificates.CertificateRequest('CN=cafe-server', $rsa, [Security.Cryptography.HashAlgorithmName]::SHA256, [Security.Cryptography.RSASignaturePadding]::Pkcs1)
$sanBuilder = New-Object Security.Cryptography.X509Certificates.SubjectAlternativeNameBuilder
$sanBuilder.AddDnsName('cafe-server'); $sanBuilder.AddIpAddress([Net.IPAddress]::Parse('172.20.10.3'))
$request.CertificateExtensions.Add($sanBuilder.Build())
$cert = $request.CreateSelfSigned([DateTimeOffset]::UtcNow.AddMinutes(-1), [DateTimeOffset]::UtcNow.AddDays(1))
$san = Get-GcmsSanEntries -Certificate $cert
Assert-True (($san.Dns -join ',') -eq 'cafe-server' -and ($san.Ip -join ',') -eq '172.20.10.3') 'DNS and IP SANs are read independent of the display language'
$pem = ConvertTo-GcmsPem -DerBytes $cert.RawData
Assert-True ($pem.StartsWith("-----BEGIN CERTIFICATE-----`n") -and $pem.TrimEnd().EndsWith('-----END CERTIFICATE-----')) 'the PEM export has the standard armour'
$roundTrip = New-Object Security.Cryptography.X509Certificates.X509Certificate2 -ArgumentList @(, [Convert]::FromBase64String(($pem -replace '-----[A-Z ]+-----', '' -replace '\s', '')))
Assert-True ($roundTrip.Thumbprint -eq $cert.Thumbprint -and -not $roundTrip.HasPrivateKey) 'the PEM holds only the public certificate'
$cert.Dispose(); $rsa.Dispose()

$text = [IO.File]::ReadAllText((Resolve-Path (Join-Path $PSScriptRoot '..\Deployment\Scripts\Invoke-GcmsCertificateLifecycle.ps1')).Path)
$backup = $text.IndexOf('Copy-Item -LiteralPath $file -Destination $history'); $write = $text.IndexOf('Write-GcmsFileAtomically -Path $lanTlsPath')
Assert-True ($backup -gt 0 -and $backup -lt $write) 'the previous binding is saved before anything is replaced'
Assert-True ($text.Contains("-not `$AdministratorAuthorized) { throw")) 'changes need explicit administrator authorization'
Assert-True ($text -notmatch "Export\('Pfx'|X509ContentType\]::Pfx|-ExportPolicy Exportable") 'the private key is never exported'
"PASS: $checks certificate lifecycle checks"
