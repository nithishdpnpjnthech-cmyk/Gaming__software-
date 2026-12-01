# TLS certificate setup

Use a DNS name under a domain your organization controls, such as a private DNS record under your organization's domain. Configure the DNS record to resolve to the admin PC's reserved LAN address. An internal enterprise CA works for private LAN issuance. A publicly trusted issuer is also suitable for an eligible name under your domain. The URL must match the certificate SAN. If an IP URL is required, have the CA issue an IP-address SAN and check that IP explicitly.

## Issue and install a certificate with an existing enterprise CA

Run PowerShell as an administrator on the server. Replace the DNS name, CA configuration string, and CA template name with values supplied by your CA administrator. The template must allow the requested SAN and include Server Authentication. Use a dedicated deployment directory outside the repository.

~~~powershell
$ServerName = Read-Host 'Server DNS name'
$CaConfig = Read-Host 'CA configuration in host\CA-name form'
$Template = Read-Host 'Approved server TLS certificate template'
if ([Uri]::CheckHostName($ServerName) -ne 'Dns') { throw 'Enter a valid DNS name' }
$Work = New-Item -ItemType Directory -Force (Join-Path $env:ProgramData 'GamingCafeServer\cert-request')
@"
[Version]
Signature="`$Windows NT`$"
[NewRequest]
Subject = "CN=$ServerName"
MachineKeySet = TRUE
Exportable = FALSE
KeyAlgorithm = RSA
KeyLength = 3072
HashAlgorithm = sha256
RequestType = PKCS10
[Extensions]
2.5.29.17 = "{text}dns=$ServerName"
[RequestAttributes]
CertificateTemplate = $Template
"@ | Set-Content (Join-Path $Work 'server.inf') -Encoding ASCII
certreq.exe -new (Join-Path $Work 'server.inf') (Join-Path $Work 'server.req')
certreq.exe -submit -config $CaConfig (Join-Path $Work 'server.req') (Join-Path $Work 'server.cer')
certreq.exe -accept -machine (Join-Path $Work 'server.cer')
$leaf = [System.Security.Cryptography.X509Certificates.X509Certificate2]::new((Join-Path $Work 'server.cer'))
Get-Item "Cert:\LocalMachine\My\$($leaf.Thumbprint)" | Select-Object Subject,DnsNameList,NotAfter,HasPrivateKey
certutil.exe -verify -urlfetch (Join-Path $Work 'server.cer')
~~~

When the CA returns a pending request ID, obtain approval and use `certreq.exe -retrieve -config $CaConfig <request-id> <server.cer>` before acceptance. Grant Read on the private key only to the chosen server process account via Certificates (Local Computer) → Personal → Manage Private Keys. Keep the root CA signing key on CA infrastructure.

## Trust distribution

Obtain the public CA certificates from your CA administrator and compare their SHA-256 hashes with values supplied over a separate trusted channel. Apply the root and intermediate certificates to the server and every client through domain policy or elevated Windows PowerShell.

~~~powershell
Get-FileHash C:\Deployment\gcms-root.cer -Algorithm SHA256
Import-Certificate -FilePath C:\Deployment\gcms-root.cer -CertStoreLocation Cert:\LocalMachine\Root
# If the chain contains an intermediate, verify its hash separately.
Import-Certificate -FilePath C:\Deployment\gcms-issuing.cer -CertStoreLocation Cert:\LocalMachine\CA
~~~

Configure Kestrel with the endpoint commands in the LAN guide. After deployment, check `Invoke-RestMethod "https://${ServerName}:5022/api/health"` from each machine without skip-check flags. Verify an unauthenticated hub connection is rejected using the connectivity script. Verify the authenticated dashboard live indicator and WSS transport in browser DevTools without copying WebSocket URLs or credentials into logs.

For renewal, repeat the CA request with the same SAN and new key, verify dates/chain/private-key access, then restart the server in a maintenance window. Kestrel selects a matching valid store certificate by subject. Confirm the served certificate serial number and expiration from a client after restart. Keep the old leaf available for an authorized maintenance rollback until verification succeeds. A root rollover requires distributing and verifying new trust before switching the leaf.

[Microsoft certreq reference](https://learn.microsoft.com/en-us/windows-server/administration/windows-commands/certreq_1) · [Kestrel endpoint and certificate configuration](https://learn.microsoft.com/en-us/aspnet/core/fundamentals/servers/kestrel/endpoints?view=aspnetcore-10.0)
