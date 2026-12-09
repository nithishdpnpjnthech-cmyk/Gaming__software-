# LAN deployment guide

Install the backend, dashboard and PostgreSQL on the admin PC. Clients use a single HTTPS TCP listener on port 5022 and the existing `/hubs/agent` hub over WSS. Confirm certificates and CA trust using [TLS certificate setup](TLSCertificateSetup.md). The values below are deployment parameters.

Before rollout, complete the [multi-PC acceptance tests](MultiPCAcceptanceTests.md) and review the [remaining readiness blockers](FinalProductionReadinessReport.md).

From the repository, build a clean release using an approved PowerShell execution policy and the installed .NET 10 SDK. Use npm ci only when a matching lockfile is available. Otherwise use npm install, review the resolved dependencies, then run the publish script.

~~~powershell
.\Deployment\Scripts\Publish-GamingCafe.ps1 -OutputDirectory C:\Deployment\GamingCafe
Set-Location C:\Deployment\GamingCafe
$ServerName = Read-Host 'DNS name from the server certificate'
$LanAddress = Read-Host 'Static IPv4 address on the admin PC'
$LanSubnet = Read-Host 'Gaming LAN subnet in CIDR notation'
$LanInterface = Read-Host 'Authorized Windows LAN interface alias'
$ServerExe = (Resolve-Path .\Server\GamingCafe.Api.exe).Path
.\Firewall\Configure-Firewall.ps1 -Port 5022 -ServerBinaryPath $ServerExe -InterfaceAlias $LanInterface -RemoteAddress $LanSubnet -ApproveFirewallChange
~~~

The scoped rule requires Private or Domain Windows network profiles. Review existing inbound rules so an older unscoped rule cannot also admit traffic. PostgreSQL should listen on loopback only. Do not add a PostgreSQL or UDP firewall exception for the gaming LAN.

Set the following in the dedicated server launch process. Load database credentials and the JWT signing key using [Environment and secrets](EnvironmentAndSecrets.md).

~~~powershell
$env:ASPNETCORE_ENVIRONMENT = 'Production'
$env:AllowedHosts = $ServerName
$env:Kestrel__Endpoints__Https__Url = "https://${LanAddress}:5022"
$env:Kestrel__Endpoints__Https__Certificate__Subject = $ServerName
$env:Kestrel__Endpoints__Https__Certificate__Store = 'My'
$env:Kestrel__Endpoints__Https__Certificate__Location = 'LocalMachine'
$env:Kestrel__Endpoints__Https__Certificate__AllowInvalid = 'false'
.\Scripts\Start-Server.ps1 -Foreground
~~~

The published dashboard starts with Kestrel at `https://<server>:5022/`. Operational pages (approvals, devices, commands, users) are in the same dashboard; old `/operations.html` links redirect there. The default frontend API and hub origin is the same HTTPS origin. Leave `VITE_API_BASE_URL` unset when building this package. Separate hosting requires an HTTPS API origin at build time and the exact HTTPS dashboard origin under `AllowedCorsOrigins__0`.

From each client, verify DNS, port, TLS and health:

~~~powershell
$ServerName = Read-Host 'Server DNS name'
Resolve-DnsName $ServerName
Test-NetConnection $ServerName -Port 5022
Invoke-RestMethod "https://${ServerName}:5022/api/health"
.\Firewall\Test-Connectivity.ps1 -ServerHost $ServerName -Port 5022
~~~

The diagnostic script checks unauthenticated WSS rejection. Verify a full authenticated connection through the dashboard and the workstation procedure. Use an approved launcher or managed startup task for backend startup after reboot. Run it as the dedicated server account, with the same working directory, secrets and ACLs. Automatic server boot and recovery have not been validated.

## Local development

Leave `VITE_API_BASE_URL` unset in `frontend/GamingCafeAdmin/.env.local` and in the frontend shell. Remove any old `http://localhost:5022` override and restart Vite. The development API launch profile listens on loopback port 5268, and Vite proxies both `/api` and `/hubs` to it. Start the API with the isolated development database and a development JWT key, then start the frontend.

~~~powershell
dotnet run --project backend/GamingCafeApi --launch-profile http
# In a separate shell from the repository root
npm.cmd --prefix frontend/GamingCafeAdmin run dev
~~~

Open Vite's printed URL. The browser's login request should use the Vite origin, such as `http://localhost:5173/api/auth/login`. The LAN release uses the HTTPS listener on TCP 5022.

## Database deployment acceptance

Use a certificate issued for the database connection name, configure PostgreSQL `ssl=on`, set `listen_addresses='localhost'`, and select a `hostssl` SCRAM rule for the API's database and role on loopback. Remove matching plaintext or trust rules after staging testing. Set Npgsql `SSL Mode=VerifyFull` and `Root Certificate` for the approved CA. Resolve the database certificate name to loopback locally; alternatively include a loopback IP SAN and connect by that IP. Restart PostgreSQL in a maintenance window after reviewing existing local clients. On the admin PC use `Get-NetTCPConnection -LocalPort 5432 -State Listen` to check bindings. From a station, `Test-NetConnection $ServerName -Port 5432` must report no connection. Verify an API connection in `pg_stat_ssl` joined to `pg_stat_activity`. Rehearse backup and restore using pg_dump and pg_restore against a separate staging target (see [Database backup and recovery runbook](BackupAndRecoveryRunbook.md)) and follow the existing versioned SQL deployment notes. No live database changes were made during hardening.

[PostgreSQL host authentication configuration](https://www.postgresql.org/docs/current/auth-pg-hba-conf.html)
