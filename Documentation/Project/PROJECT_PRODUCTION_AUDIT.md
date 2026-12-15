# Project production audit

Date: 2026-12-02

## Result

The source is materially hardened for a single-server, two-PC LAN deployment, but it is **not production accepted** in this workspace. The .NET 10 SDK, PostgreSQL tooling/service, trusted LAN certificate, and two physical PCs are unavailable, so publishing, migration execution, WSS verification, and physical acceptance cannot be truthfully claimed.

## Verified by source review

| Area | Status | Evidence |
|---|---|---|
| Server binding | FIXED BUT NOT PHYSICALLY VERIFIED | Production accepts only explicit HTTPS Kestrel endpoints. `Install-Server.ps1` writes `https://0.0.0.0:<ServerPort>` using `Scripts/Deployment/Templates/appsettings.template.json`. |
| First administrator | FIXED AND AUTOMATED-TESTED | The only setup path is the elevated interactive `GamingCafe.Api.exe --provision-first-admin` command. It uses BCrypt, a one-time marker, and a PostgreSQL advisory transaction lock. |
| Device lifecycle | FIXED AND AUTOMATED-TESTED | Registration, approval, challenge/login, active credential validation, revocation, and SignalR revalidation are implemented. |
| Presence | FIXED AND AUTOMATED-TESTED | Persisted heartbeat state, not connection-cache disconnects, determines online state. The dashboard now uses the validated `heartbeat_timeout_seconds` setting rather than a fixed 15 seconds. |
| TLS | FIXED BUT NOT PHYSICALLY VERIFIED | The server script creates a TLS server-auth certificate with DNS/IP SANs and exports only its public certificate. |
| Release automation | FIXED BUT NOT VERIFIED | The builder creates a unique directory, uses the actual Setup executable name, embeds the Agent payload, excludes development seed/settings, validates x64 PE files, and verifies generated checksums. |

## Remaining release gates

1. Install a .NET 10 SDK on a controlled Windows build host and run the complete build/test sequence.
2. Create an isolated PostgreSQL database with TLS `VerifyFull`; apply and inspect the migration bundle without touching a development database.
3. Build a new release; verify every checksum and start the executable artifacts under controlled conditions.
4. Create and trust the LAN certificate on PC 2, then prove HTTPS hostname validation and an authenticated WSS upgrade.
5. Complete the physical two-PC checklist. Until then, use the label **FIXED BUT NOT PHYSICALLY VERIFIED**, not production-ready.
