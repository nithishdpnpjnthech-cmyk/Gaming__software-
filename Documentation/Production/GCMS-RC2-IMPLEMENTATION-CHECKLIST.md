# GCMS 1.0.2-rc2 implementation checklist

This is the working list for the two-PC, TLS, configuration and release-candidate requests of 13 December 2026.

Status words: FIXED, IMPLEMENTED, AUTOMATED TEST PASSED, MANUAL TEST PASSED, PENDING MANUAL TEST, FAILED, NOT IMPLEMENTED, BLOCKED. "Real run" means the item was exercised on PC1 with real processes. It is not a two-PC test.

The full report is `Documentation/Project/GCMS_RC2_Release_Report.docx`, and the release notes are `Documentation/Project/ReleaseNotes/1.0.2-rc2.md`.

| # | Item | Status | Evidence |
|---|------|--------|----------|
| 1 | Verify that the rc1 fixes are still present: CLI, single instance, heartbeat reasons, duplicate connections, session guard, installer runner, storage repair, replay, uninstall, kiosk guards, versions | AUTOMATED TEST PASSED | Baseline: build plus 428/347/29 tests green before rc2 changes. Final: 455/370/29. |
| 2 | Client endpoint migration that preserves identity: `--set-endpoint`, `Set-AgentEndpoint.ps1` on Windows PowerShell 5.1, installer `-MigrateEndpoint` | FIXED; AUTOMATED TEST PASSED; PENDING MANUAL TEST on PC2 | The old script edited only `agent_config.json`, which the Agent rejects against the protected identity. The identity now keeps its device ID and key and changes only the server URL. Covered by `EndpointMigrationAndDevInstanceTests`, `SetAgentEndpoint.Tests.ps1` (11) and `ClientInstallVerification.Tests.ps1` (86). |
| 3 | Isolated development Agent (`--dev-instance`): its own identity, config, data, IPC and logs; no power or kiosk actions | IMPLEMENTED; AUTOMATED TEST PASSED; real run | Approved and online for 331 s (local), and over LAN TLS for 40 s. Shutdown, restart, sleep, update and wake are refused as UNSUPPORTED. |
| 4 | Backend loads `Backend/.env` (content root) automatically: `GCMS_*` names, TLS mode, endpoint/approval conflict checks | IMPLEMENTED; AUTOMATED TEST PASSED; real run | `GcmsSettingsTests` and the environment tests (33), including a real-process start from `.env` with a stale `appsettings.LanTls.json`. The startup summary line names the files and the connection source. |
| 5 | Actual `Backend/.env` and `Frontend/.env` (Local, LAN and Production profiles); detection of a stale `.env.local` | IMPLEMENTED; AUTOMATED TEST PASSED; real run | `Configure-GCMS.ps1` writes both files. Vite refuses an endpoint override in `.env.local` (devServerSettings tests). `Test-GCMSConfiguration.ps1` reports it. |
| 6 | Certificate Manager: change endpoint, renew, import, export CER+PEM, details, roll back, service-account key access | IMPLEMENTED; AUTOMATED TEST PASSED; PENDING MANUAL TEST (elevated GUI) | `CertificateLifecycle.Tests.ps1` (13). Real `Details` and `Sync` runs. Generate, renew and roll back on the real store were not run, to keep the approved certificate in place. |
| 7 | `Configure-GCMS.ps1`, `Test-GCMSConfiguration.ps1`, `Start-`/`Stop-LanGCMS.ps1`, `Start-`/`Stop-LocalGCMS.ps1`, VS Code tasks and launch | IMPLEMENTED; AUTOMATED TEST PASSED; real run | `ConfigureGcms` (14), `TestGcmsConfiguration` (24) and `GcmsDevHelpers` (4) tests. Real local, LAN and check runs. |
| 8 | Server deployment entry point in the release | IMPLEMENTED | `Server\Scripts\Install-Server.ps1` (existing) plus the Certificate Manager. New: `Server\Configuration\gcms.env.example` (Production-safe, all commented out), the Server README and `Documentation\ENVIRONMENT_CONFIGURATION.md`. |
| 9 | Real runs: local mode with `.env`; LAN TLS with the existing certificate (Schannel key access); proxy, login, SignalR | AUTOMATED TEST PASSED (real processes on PC1) | Local: login 200, negotiate 200. LAN: `https://ROOPESH:5022` validated, no `0x8009030D`; proxy with `NODE_EXTRA_CA_CERTS`; login 200; negotiate 200. |
| 10 | Session start, extend and end with the real Agent (PostgreSQL scratch database) | AUTOMATED TEST PASSED (real processes) | Start 200 (the repeated key returns the same session). Extend +30: 90 minutes, no double charge. End: COMPLETED. The Agent logged UNLOCK, then TIMESYNC (about 5,386 s), then "locked". |
| 11 | Full automated suites: PostgreSQL integration (scratch), frontend, PowerShell, dependency audit | AUTOMATED TEST PASSED | Client 455, backend 370, security 29, integration 216/216 (191 + 25 M03), frontend 509, ESLint and tsc clean, 24 PowerShell test files, npm audit 0, NuGet: no vulnerable packages (9 projects, transitive included). |
| 12 | Release `Release\GCMS-1.0.2-rc2` with `Server/`, `Client/`, `Documentation/`, `Checksums/`, `ReleaseNotes/` | see the release notes | Built after this checklist was written; the result and checksums are in the release report. |
| 13 | Documentation (Word, validated) | IMPLEMENTED | `Documentation/Project/GCMS_RC2_Release_Report.docx` (15 pages, 20 sections; Word table of contents updated; schema validation passed; rendered and checked) plus `Documentation/Project/ReleaseNotes/1.0.2-rc2.md` |
| 14 | Physical two-PC acceptance | PENDING MANUAL TEST | No PC2 was available to this work. Not production ready until it is completed. |
| 15 | Firewall rule for TCP 5022 on PC1 | PENDING (administrator action) | `Test-GCMSConfiguration.ps1` reports ACTION REQUIRED. The command is printed by `Configure-GCMS.ps1 -Mode Lan`. |

## rc3 follow-up (13 December 2026, later the same day)

| # | Item | Status | Evidence |
|---|------|--------|----------|
| R1 | Setup wizard prerequisites: Windows version and edition, architecture, administrator rights, disk space, runtime, pending restart, existing installation and versions, rollback readiness (the certificate and connection check was already required before Install) | IMPLEMENTED; AUTOMATED TEST PASSED; PENDING MANUAL TEST (UI on PC2) | `SetupPrerequisites` (17 tests). Any FAIL blocks Next and Install. |
| R2 | Same-version repair replaces binaries and verifies SHA-256; build revision 1.0.2.N | FIXED; AUTOMATED TEST PASSED | `Get-ClientPayloadMismatches`; `ClientInstallVerification` 93 checks |
| R3 | Firewall: guarded, confirmed, roll-back-able, no duplicates, PostgreSQL never opened | IMPLEMENTED; AUTOMATED TEST PASSED; PENDING ADMINISTRATOR ACTION | `GcmsDevHelpers` (28) tests. The live Status found Public Wi-Fi and 7 Windows-created any-address rules for `gamingcafe.api.exe`. |
| R4 | Hostname ambiguity detection with supported alternatives | IMPLEMENTED; AUTOMATED TEST PASSED; real run | ROOPESH resolves to Wi-Fi 172.20.10.3 and WSL 172.25.48.1: reported as Ambiguous |
| R5 | Certificate lifecycle on the real store | Read-only parts real run (Details, export, key access); the rest PENDING MANUAL TEST | `Server\AcceptanceTests\Invoke-CertificateLifecycleAcceptance.ps1`, for a disposable machine |
| R6 | .env variables all consumed | FIXED | `VITE_APP_ENVIRONMENT` checked; `GCMS_APP_NAME` undocumented |
| R7 | CMD/PowerShell restrictions for the customer | IMPLEMENTED (was missing); AUTOMATED TEST PASSED; PENDING MANUAL TEST | `Set-GcmsCustomerShellRestrictions.ps1` (10 checks) |
| R8 | Separate locked and active-session restriction sets | NOT IMPLEMENTED (design decision pending) | The overlay provides the locked state; the policies are static. |
| R9 | Stale `Agent\publish\appsettings.json` in packages | FIXED | csproj exclusion plus a release-build guard |
