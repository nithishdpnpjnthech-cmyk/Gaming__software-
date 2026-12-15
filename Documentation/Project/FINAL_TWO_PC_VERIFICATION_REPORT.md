# Final two-PC verification report

Date: 2026-12-02

This report distinguishes code review and local automated coverage from execution evidence. No development database was reset or modified, and no changes were committed or pushed.

| Requirement | Status | Evidence / limitation |
|---|---|---|
| Secure first administrator | FIXED AND AUTOMATED-TESTED | Local, elevated, interactive `--provision-first-admin` path only; no HTTP setup endpoint; BCrypt hashing and one-time marker are covered by `FirstAdminProvisionerTests`. Re-running tests is blocked in this workspace because no .NET SDK is installed. |
| Duplicate SignalR device tracking | FIXED AND AUTOMATED-TESTED | Atomic connection and reverse-device indexes allow multiple devices and connections, clean individual disconnects, and never use a disconnect to mark a device offline. `DeviceConnectionTrackerTests` covers duplicate IDs, concurrent cleanup, disconnect ordering and restart-empty state. The persisted heartbeat is the availability authority. |
| Revocation and expired credentials | FIXED AND AUTOMATED-TESTED | Hub authorization rechecks active credentials; expired/revoked hub calls abort; revocation sends `DeviceRevoked` to tracked local sockets and the Agent stops its hub connection. Coverage is in `SessionRecoveryHubTests`. |
| PostgreSQL clean migration | BLOCKED | No `psql`, PostgreSQL service/container, or .NET SDK exists in this workspace. No isolated database was created, no bundle was applied, and no development database was touched. |
| PostgreSQL schema, health, readiness and integration tests | NOT VERIFIED | Requires an isolated PostgreSQL instance after the migration bundle is built. Verify `__EFMigrationsHistory`, `notification_outbox`, maintenance columns, required indexes, `/api/health`, `/api/health/ready`, then run the PostgreSQL integration suite against that database only. |
| TLS SAN, trust and hostname validation | NOT VERIFIED | The SAN-generation script was reviewed; certificate issuance, trust import and hostname validation were not run on a LAN client. |
| HTTPS API, authenticated negotiate and WebSocket upgrade | NOT VERIFIED | HTTP negotiation is not proof of WebSocket transport. No trusted-certificate live server or approved agent is available here. |
| Authenticated heartbeat transport and recovery | NOT VERIFIED | Unit/local simulation coverage does not establish live WSS heartbeat delivery, network interruption recovery, revocation delivery, or restart recovery. |
| Physical two-PC acceptance | NOT VERIFIED | Two physical PCs on the LAN were not available. Complete every unchecked item in `TWO_PC_LAN_ACCEPTANCE_CHECKLIST.md`. |
| New production release | BLOCKED | Build tooling cannot run without a .NET SDK. The prior candidate is retained but is not releasable: it contains Agent development configuration, lacks checksums and has no Agent Setup artifact. |

## Required release-gate sequence

1. Install a compatible .NET 10 SDK and PostgreSQL client tooling on a controlled build host. Create a new, isolated PostgreSQL database; do not use or reset a development database.
2. Build with `Scripts\Deployment\Scripts\Build-ProductionRelease.ps1 -OutputDirectory Release\GamingCafe-two-pc-20261202-r3`. The directory must not already exist.
3. Confirm the generated `SHA256SUMS.txt`, migration bundle, Server, Agent, Lock Screen and Setup executables. Confirm the package has neither `02_seeds.sql` nor `appsettings.Development.json`.
4. Explicitly apply the migration bundle to the isolated database with `SSL Mode=VerifyFull`; verify tables, indexes, outbox and maintenance schema; then start the backend and run health/readiness and PostgreSQL integration checks.
5. On physical PC 1 and PC 2, follow the installation guide and acceptance checklist. Record certificate SAN/trust validation, HTTPS request, authenticated SignalR negotiation, an actual WSS upgrade, accepted heartbeats, interruption/recovery, revocation and server-restart recovery.

Only completion of steps 1–5 permits a physical two-PC acceptance claim.
