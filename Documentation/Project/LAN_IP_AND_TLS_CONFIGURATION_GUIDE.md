# LAN IP and TLS configuration guide

## PC 1: identify and bind the server

Run `ipconfig` in PowerShell and find the IPv4 address on the active Ethernet or Wi-Fi adapter. Use a router DHCP reservation for that adapter's MAC address so the address stays stable. No public IP address, port forwarding, or PostgreSQL firewall exposure is needed for LAN operation.

The released server configuration is `Server\appsettings.json`, generated from `Server\Configuration\appsettings.template.json` by:

```powershell
.\Scripts\Install-Server.ps1 -ServerPort 5022 -CertificateThumbprint <thumbprint>
```

It writes `Kestrel:Endpoints:Https:Url` as `https://0.0.0.0:5022`; change `-ServerPort` to use another approved TCP port. The generated configuration must not be copied to another machine because it contains a database password and a random JWT key.

Choose a DNS name that resolves to the reserved server IP, such as `gcms-pc1.local`. Generate the certificate on PC 1:

```powershell
.\Scripts\Configure-LanTls.ps1 -ServerIp <PC1 IPv4> -ServerHostname <DNS name>
```

The command exports `gcms-lan-server.cer` under `%ProgramData%\GamingCafe\Certs`. Copy only this public certificate to PC 2 and import it under **Local Computer / Trusted Root Certification Authorities**. Open `https://<DNS name>:5022/api/health` from PC 2; a certificate error means the name, IP, chain, or trust store is wrong and must be corrected rather than bypassed.

## PC 2: configure the Agent

The packaged example is `Client\Configuration\agent_config.template.json`; the active protected configuration is `%ProgramData%\GamingCafe\agent_config.json`, written by:

```powershell
.\Scripts\Install-ClientSuite.ps1 -ServerHost <DNS name or certificate-SAN IP> -ServerPort 5022
```

The properties are `ServerHost`, `ServerPort`, `UseHttps`, `DisplayName`, `HeartbeatIntervalSeconds`, and `TokenRefreshMarginSeconds`. `UseHttps` must remain `true`. `ServerHost` must exactly be a certificate SAN name or IP. Do not use `localhost` for a two-PC deployment.

## Firewall test

The server installer creates one inbound TCP rule for the chosen port, limited to Domain/Private profiles and `LocalSubnet` by default. From PC 2 run:

```powershell
Test-NetConnection <PC1 IPv4> -Port 5022
```

`TcpTestSucceeded : True` confirms routing and firewall reachability, not certificate trust or device authorization.
