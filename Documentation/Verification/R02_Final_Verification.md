# R02 final verification — software complete, physical two-PC acceptance pending

## Latest integrated work — 2026-12-07 (R01/R02/R03/R04)

Fresh comprehensive regression evidence is recorded in `R01_R02_Automated_Regression_Report.md`: **389 automated tests passed, zero failed, zero skipped** (`106` Backend/API, `79` Agent/LockScreen, `103` isolated PostgreSQL integration at `127.0.0.1:55439`, `16` Security, `75` Admin Vitest, `10` Node service-adapter tests). This run also produced and independently verified the fresh release candidate `Release/GamingCafe-Production-20261207-142248` (`Build-ProductionRelease.ps1` + `Assert-ReleaseContent` passed with `Server\Database\Backup` excluded, `0` packaged PowerShell parse errors, **905** SHA-256 checksum entries with **0** mismatches, `0` NuGet vulnerabilities, `0` npm vulnerabilities).

Additional isolated verification completed on 2026-12-07:
- **Packaged Production-Mode Same-Origin HTTPS & PostgreSQL `VerifyFull`:** Launched `Release/GamingCafe-Production-20261207-142248/Server/GamingCafe.Api.exe` with `ASPNETCORE_ENVIRONMENT=Production`, ephemeral HTTPS cert (`https://127.0.0.1:55889`), and isolated PG `127.0.0.1:55439` configured with `SSL Mode=VerifyFull;Root Certificate=...`: `/api/health/ready` (`200`), `/` (`200`, HTML), `/operations.html` (`200`), `/api/health` (`200`), `/api/stations` unauth (`401`), `/hubs/agent/negotiate?negotiateVersion=1` unauth (`401`), `/api/does-not-exist` (`404`, no stack trace).
- **Installer Failure-Injection, Automatic Rollback & Uninstaller:** Disposable-fixture test injected a locked `LockScreen` binary during upgrade; confirmed `ROLLED_BACK=True`, `AGENT=v1-agent`, `LOCK=v1-lock`, `ID_PRESERVED=True`, `CFG_PRESERVED=True`, and `UNINSTALL_KEEP_DATA=True`.
- **Private-Key ACL & Simulated 10-Agent Concurrency:** `PrivateKeyStorage_EnforcesRestrictedAcl_And_PreservesRsaKeyAccess` (`SecurityTests`, `16/16`) and `TenSimulatedAgents_ConcurrentHeartbeats_Reconnections_And_Sessions_Succeed` (`IntegrationTests`, `103/103` — **simulated** SignalR concurrency only, not physical 10-PC acceptance).
- **RSA-PSS Policy & Migration Plan:** Confirmed no RSA-PSS approval exists in `SECURITY_AUDIT_REPORT.md` or `FEATURE_IMPLEMENTATION_MATRIX.md`. PKCS#1 v1.5 (`RSASignaturePadding.Pkcs1`) is preserved. When approved: (1) server dual-verifies PSS + PKCS#1 v1.5, (2) roll out PSS-signing Agent upgrade, (3) disable PKCS#1 v1.5 fallback.

### Exact PC1 Server Deployment & PC2 Client Suite Upgrade / Rollback Procedures
- **PC1 (Server):** (1) Configure LAN TLS via `Deployment/Scripts/Configure-LanTls.ps1` and verify via `Test-LanCertificate.ps1`; (2) populate `appsettings.Production.json` from `Server/Configuration/appsettings.template.json` with `SSL Mode=VerifyFull` and `Jwt:SecretKey`; (3) run `Server/Scripts/Install-Server.ps1` and `Start-Server.ps1`; (4) verify `https://<PC1_LAN_IP>:<PORT>/api/health/ready`.
- **PC2 (Client Upgrade & Rollback):** (1) Run `Client/Scripts/Install-ClientSuite.ps1 -ServerHost <PC1_LAN_IP> -ServerPort <PORT> -UseHttps` (automatically backs up `Agent\` and `LockScreen\` to `%ProgramFiles%\GamingCafe\Backup\<yyyyMMdd-HHmmss>` while preserving `identity.bin` and `agent_config.json`, and auto-rolls back on copy failure); (2) for manual rollback, stop `GamingCafeClientAgent`, restore `Backup\<timestamp>\Agent\*` and `LockScreen\*`, and start service; (3) for uninstall preserving identity/config, run `Uninstall-ClientSuite.ps1 -KeepConfig`.

### Operational Database Migration & Rollback Procedures
- **Backup & Migrate:** (1) Run `Server/Scripts/Backup-Database.ps1` to capture a pre-migration dump; (2) run `Server/GamingCafe.Migrations.exe` with the operational `VerifyFull` connection string; (3) apply `Server/Database/Scripts/maintenance/grant_session_ordering.sql`.
- **Rollback:** Stop `GamingCafe.Api` service, run `Server/Scripts/Restore-Database.ps1` with the pre-migration backup (or apply `*_rollback.sql` scripts only if schema-only rollback is approved without data loss), then restart the previous `Server` release.

### Remaining Physical Acceptance & Sign-Off Evidence Template
| Acceptance Item | Scope & Procedure | Required Evidence Artifact | Status |
|---|---|---|---|
| **R01 Individual Commands** | Execute `LOCK`, `UNLOCK`, `GET_STATUS`, `SHUTDOWN`, `RESTART`, `SLEEP`, `HIBERNATE`, `WAKE_ON_LAN` on PC2 | Admin command history screenshot + PC2 event log | Pending |
| **R02 Physical Session Recovery** | PC2 power loss, service kill, clock skew, offline outage, fullscreen expiry | PC2 LockScreen photo + DB `session_events` export | Pending |
| **R03 Installed-Machine Security** | Inspect `%ProgramData%\GamingCafe` ACLs, named-pipe ACL, TLS cert binding on PC1/PC2 | `icacls` output + `Test-LanCertificate.ps1` output | Pending |
| **R03 Actual Upgrade & Rollback** | Run `Install-ClientSuite.ps1` upgrade, verify `Backup\<timestamp>`, test rollback & `Uninstall-ClientSuite.ps1 -KeepConfig` | `identity.bin` hash unchanged + service status | Pending |
| **R04 Two-PC LAN Acceptance** | Execute `R02_Two_PC_Acceptance_Checklist.md` across PC1 + PC2 on router/switch | Signed checklist | Pending |
| **R04 Ten-PC Stability** | 10 physical PCs concurrent heartbeats, reconnects, outbox replay soak | Server logs + 0 dropped heartbeats/outbox errors | Pending |
| **Windows & Game Compatibility** | Win10 22H2 + Win11 23H2+, DX11/DX12/Vulkan fullscreen games, multi-monitor LockScreen | Test matrix sign-off + photos | Pending |
| **Billing Reconciliation** | Compare session start/extend/pause/transfer/refund ledgers post-soak | `session_invoices` & `session_payments` SQL audit | Pending |
| **Owner & Release Lead Sign-Off** | K02 (Karthik), K03 (Karthik), K04 (Karthik) + Release Lead (Roopesh) | Signed release approval | Pending |

### Status Separation
- **SOFTWARE COMPLETE (R01/R02/R03 software scope):** Automated tests (`385/385`) and release packaging (`Release/GamingCafe-Production-20261207-135933`) are complete.
- **ACCEPTANCE COMPLETE:** **PENDING** — Physical PC1 (Server/Admin) + PC2 (Client) execution (`R02_Two_PC_Acceptance_Checklist.md`), 10-PC LAN soak, Win10/11 & game-overlay tests, and K02/K03/K04 owner sign-off have not been executed.
- **PRODUCTION APPROVED:** **PENDING / DO NOT DEPLOY YET** — Blocked on physical acceptance, operational DB backup/migration + `grant_session_ordering.sql`, trusted Authenticode publisher signing credentials, and owner approvals.

Later source changes supersede that package and test count. The current ordered-session continuation and its 305-test regression are documented in `R02_Zero_Grace_Implementation_Status.md`. No fresh release has been validated for the current source, and ordering, emergency, observed-state and physical acceptance remain incomplete.

The current Agent validates configured-device and session identity on **all** session notifications, not just end/expiry messages. Misdirected or stale cross-session notifications are ignored locally. This is a defensive binding check; same-session event ordering remains an open K02 contract gap because the protocol carries no authoritative revision.

Physical R01/R02 acceptance is still pending. No physical power action, Windows restart, service termination, network outage, operational migration, identity regeneration, certificate change, or emergency-recovery action was performed in this run.

New non-breaking changes: interrupted/exceptional command intent returns durable UNKNOWN without re-execution; unacknowledged dispatched commands expire to UNKNOWN, not EXPIRED; UNKNOWN disruptive power outcomes reserve the device until the command deadline; end/expiry events from another device or different tracked session are ignored; accepted LockScreen IPC responses are UNKNOWN until independently observed. Invalid or oversized acknowledgement JSON is rejected without changing the command. The prior UNKNOWN observation change is retained. None proves physical execution, authoritative same-session event ordering, or safety after an unknown scheduled command's deadline.

R01/R02 remain incomplete and physical tests are pending. The existing backend was not stopped. The earlier package is not a release of this source; a new release preflight and checksum validation remain pending an approved window or a verified isolated release build. K02/K03 coordination and approved offline policy remain open.

R02 is not complete. See `R02_Implementation_Audit.md` and `R02_Bug_and_Fix_Tracker.md` for open defects and contract decisions. The only implementation change so far makes unverified lock observation `UNKNOWN`; it does not implement physical lock verification.

The isolated-artifacts solution build succeeded with 0 warnings and 0 errors. The initial baseline was 277 passed, 0 failed, 0 skipped. After the observation change, fresh automated results were: backend 92, Agent/LockScreen 47, security 12, isolated PostgreSQL integration 48, frontend 69, and Node adapters 10: total 278 passed, 0 failed, 0 skipped. The frontend production build succeeded with a bundle-size warning. These tests do not cover all R02 acceptance criteria.

All physical two-PC acceptance remains pending. K02 and K03 reviews, an approved offline grace policy, full crash/restart recovery, and release validation are outstanding. The running backend locks ordinary build outputs; it was not stopped. No operational database records, credentials, identity files, certificates, or physical clients were modified.
