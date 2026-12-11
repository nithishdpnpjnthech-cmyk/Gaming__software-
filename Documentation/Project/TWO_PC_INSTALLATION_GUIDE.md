# Two-PC installation guide

This guide installs one server (PC 1) and one gaming station (PC 2). It assumes a single active API server instance. Device availability is derived from persisted PostgreSQL heartbeats, not an individual server's temporary SignalR connection cache; do not load-balance this release without a SignalR backplane and a reviewed multi-instance deployment design.

## PC 1 — server

1. Copy the `Server` release folder to a protected local folder. Run PowerShell as Administrator.
2. Install PostgreSQL 18 (or a supported PostgreSQL version) and create a dedicated database and least-privilege application user. Configure server TLS for PostgreSQL and keep its root certificate on PC 1. Do not use the development database.
3. Back up the target database, then run `Scripts\Apply-Migrations.ps1 -ConnectionString '<connection string with SSL Mode=VerifyFull and Root Certificate=...>'`. The command is explicit; neither installer nor API startup migrates a production database.
4. Discover PC 1's LAN address with `ipconfig`; use the IPv4 address on the active Ethernet/Wi-Fi adapter. Choose a stable DNS name (for example `gcms-pc1.local`) that resolves to that address on PC 2.
5. Create a server certificate with `Scripts\Configure-LanTls.ps1 -ServerIp <IPv4> -ServerHostname <DNS name>`. The supplied DNS name and IP are written as SANs. Copy only `gcms-lan-server.cer` to PC 2.
6. Run `Scripts\Install-Server.ps1`, providing the PostgreSQL host, root certificate, database credentials, service port, and the generated server-certificate thumbprint. It creates a random JWT key, creates an HTTPS-only configuration, and scopes the firewall rule to Private/Domain networks. Do not copy `appsettings.Development.json`, use seed `02_seeds.sql`, or add default credentials.
7. Run `Scripts\Start-Server.ps1 -Foreground` for the first start. From a trusted client, browse `https://<DNS name>:<port>/api/health` and `/api/health/ready`. Certificate validation must succeed; do not bypass it.
8. At the physical PC 1 console, open an elevated interactive PowerShell in the server directory and run `GamingCafe.Api.exe --provision-first-admin`. This is the only first-admin path. It requires an empty, migrated installation, a `VerifyFull` PostgreSQL connection, a username, and a confirmed 12+ character password. It creates a BCrypt password hash and permanently records completion. There is no HTTP bootstrap endpoint.

If the first admin is lost, restore the database from a verified pre-provisioning backup only if that is appropriate for the installation. Otherwise an existing `SUPER_ADMIN` must create another administrator through the authenticated UI/API. Never delete the provisioning marker or edit password hashes to reopen bootstrap.

## PC 2 — client agent

1. Copy the `Client` release folder locally and import PC 1's public `.cer` into **Local Computer → Trusted Root Certification Authorities**. Confirm it opens without a certificate warning at the DNS name used above; use the DNS name, not an unrelated IP/alias.
2. Run `Scripts\Install-ClientSuite.ps1 -ServerHost <DNS name or SAN IP> -ServerPort <port>` as Administrator. The packaged Setup Wizard is `Setup\GamingCafeAgentSetup-x64.exe`; the Agent service is installed by the script. The Agent creates a local device identity, registers, and remains **PENDING**.
   `Setup\GCMS-Client-Setup.exe` is the same wizard under its operator-facing name. After the service starts, the script checks automatic start at boot, crash recovery (restart after 5, 10 and 30 seconds), that the Agent and Lock Screen are installed and that a device identity exists, and rolls the installation back if one of them fails. It then prints the protection state the Agent itself reports: ACTIVE, staged off, recovery required or unverified. It does not prove that the Lock Screen overlay appears on the interactive desktop or that it comes back after a crash or a Windows restart; those are items in `TWO_PC_ACCEPTANCE_CHECKLIST.md`.
3. Sign in to the server's dashboard as the provisioned administrator, inspect the pending device code/thumbprint/hostname, and approve it. Do not approve an unexpected identity.
4. The agent performs the signed challenge/login handshake, opens authenticated WSS SignalR, and sends heartbeats. Confirm the dashboard reports Online and the device status shows recent `LastSeenAt`.
5. Disconnect PC 2 from the LAN long enough to exceed the configured heartbeat timeout; confirm Offline. Restore networking; confirm re-authentication, WSS reconnection, and Online status. A revoked device locks and closes its current agent connection, then remains unable to authenticate.

## Troubleshooting

- `ipconfig` shows a different active adapter/IP: recreate the TLS certificate with the actual LAN IP and update DNS; then reinstall trust on PC 2.
- TLS name error: the URL host must be a SAN in the server certificate. Do not disable validation.
- Readiness is `NotReady`: verify the PostgreSQL endpoint, credentials, `SSL Mode=VerifyFull`, and root certificate. Do not run migrations against an unknown database.
- Device stays Pending: verify the agent's displayed identity against the dashboard and approve it as an administrator.
- Device stays Offline: check the Windows firewall's Private/Domain rule, PC 2 certificate trust, server address, server logs, and heartbeat timeout. A server restart loses only process-local connection mappings; a new heartbeat restores visibility.
