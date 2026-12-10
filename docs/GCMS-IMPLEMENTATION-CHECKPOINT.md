# GCMS implementation checkpoint

Date: 2026-12-08. Branch: `Dev-roo`. Baseline commit: `8c4155ab3e9ea9dc626838021c0d623d3a79ccb2`.

This is a working checkpoint, not a production acceptance report. The worktree already contained substantial modified, untracked and deleted files at the start of this task; preserve them.

## Latest release-package hardening (2026-12-09)

- Updated `Deployment/Scripts/Build-ProductionRelease.ps1` so it runs Authenticode inspection for every packaged `.exe` and `.ps1`, writes `AUTHENTICODE-VERIFICATION.json`, and adds an explicit `RELEASE_STATUS.md`. Unsigned or invalid artifacts are labelled **UNSIGNED RELEASE CANDIDATE — NOT APPROVED FOR UNRESTRICTED COMMERCIAL DISTRIBUTION**. `-RequireAuthenticode` now fails the build until all such artifacts validate.
- Rebuilt `Release/GamingCafe-Production-20261209-103513` from the current source snapshot. It includes matching self-contained API, Admin frontend, EF migration bundle, client agent, LockScreen and `Client/Setup/GCMS-Client-Setup.exe`.
- Package integrity verification: **959/959 SHA-256 entries passed**. Authenticode inspection found **25 unsigned or invalid executable/script artifacts**, so this package is restricted to controlled acceptance testing.
- No operational database migration, deployment, signing, or PC 2 physical test was performed. Production approval remains blocked by organizational signing and the unavailable authorized PC 2 acceptance environment.

## Current PC 1 deployment preparation (2026-12-09)

- Verified this host is the designated PC 1: Wi-Fi `192.168.29.98/24`. No GCMS backend service or process is currently installed/running and TCP `5022` is not listening. PostgreSQL 18 is installed as `postgresql-x64-18` and running; no operational database name or credential was inferred or used.
- PC 2 (`192.168.29.226`) remains unreachable on TCP `5022` and ICMP. No PC 2 action was attempted.
- Fixed the server deployment gap: `GamingCafe.Api` now detects Windows Service hosting and uses its application directory as content root; `Install-Server.ps1` registers/updates delayed-start `GamingCafeServer` with recovery actions; `Start-Server.ps1` and `Stop-Server.ps1` use that service when present. Targeted Release build and PowerShell parser validation passed.
- Operational migration, certificate issuance and service installation remain deliberately blocked pending the exact production database target/credential, backup/restore rehearsal target, and confirmation that there are no active or paused paid sessions.

## Controlled PC 1 migration preparation (2026-12-09)

- The operator confirmed `gamingcafe_gcms` is the operational target. Read-only safeguards found 27 `COMPLETED` sessions and **no `ACTIVE` or `PAUSED` sessions**. Core preservation counts are: 35 customers, 12 devices/stations, 27 sessions, 37 invoices, 12 payments, 2 rates, 3 roles, and 15 permissions.
- Existing `gcms_app` has CONNECT/USAGE plus SELECT/INSERT/UPDATE/DELETE on every checked core table. Its password was not requested, logged, or exposed.
- Protected backup created at `C:\ProgramData\GamingCafe\Backups\gamingcafe_gcms_20261209_110237.dump`; SHA-256 `4D3BC3929BF3519FD7D304068203C3D2ED824F6FAA696EAD030C287DCFB16231`; archive listing succeeded. It was restored into new isolated `gcms_rehearsal_20261209_110237`, where all preservation counts and session states matched.
- Existing LAN certificate `CN=ROOPESH`, thumbprint `228A7BC5BCC96950B1A2D8B6E11AE1ECBACC3CD5`, is valid for `ROOPESH` / `192.168.29.98`, has a private key, expires 2028-12-02, and its public trust file remains `C:\ProgramData\GamingCafe\Certs\gcms-lan-server.cer`.
- The migration rehearsal stopped before DDL: PostgreSQL 18 has `ssl = off`, while the package requires `SSL Mode=VerifyFull`; the secure wrapper also requires local entry of the `gcms_app` password for host-based validation. Do not disable TLS or use a trust bypass. Enabling PostgreSQL TLS requires a deliberate elevated maintenance action because the local PostgreSQL instance also hosts unrelated databases.

### PostgreSQL TLS maintenance safety check (2026-12-09)

- Pre-maintenance inspection found no client/application connections: only the local PostgreSQL administrative session and seven PostgreSQL background processes were present. The only related running Windows service is `postgresql-x64-18`.
- The current shared instance listens on `*:5432`; `ssl = off`. Its live configuration files were copied before modification to `C:\ProgramData\GamingCafe\PostgreSqlTlsBackup\20261209_112631` with hashes recorded in the command transcript.
- No PostgreSQL configuration, authentication rule, certificate, private key, service setting, or database data was changed. The next action requires an interactive elevated Windows Administrator token to generate/protect TLS key material and restart the shared PostgreSQL service; the current execution token is non-elevated.

## Final single-EXE installer hardening (2026-12-09)

- `GamingCafeAgentSetup` now requires elevation at launch, so public trust import and protected service installation happen in one administrator-approved wizard flow rather than failing before install.
- Added an explicit fourth finish screen with service, certificate, device registration and honest backend-observation status. The installer no longer permits service installation until trusted HTTPS, API health and SignalR authentication challenge checks pass; it never claims that a local service start proves authenticated Agent traffic.
- The production packager can optionally embed an approved public `.cer` (`-ServerPublicCertificatePath`) directly in `GCMS-Client-Setup.exe`. The wizard adds only that public certificate, rejects private-key artifacts, still performs standard TLS identity validation, and avoids duplicate trust-store additions.
- Focused setup build passed with 0 warnings/errors; focused `BatchEInstallerAndUpdateTests` passed 3/3. Physical PC 2 install, UI screenshots, service recovery and authenticated-heartbeat acceptance remain pending because PC 2 is unreachable.

## Latest continuation (2026-12-09)

- **Batch A completed & verified (Agent architecture, certificates, connection & device authentication):**
  - Modularized Agent lifecycle into dedicated DI services in `client/GamingCafeClientAgent`: `DeviceEnrollmentService`, `DeviceAuthenticationService`, `HeartbeatService`, and `ServerTlsDiagnostics`, while keeping existing `AgentWorkerService` test hooks compatible.
  - Added challenge-signed device credential rotation (`POST /api/auth/device/renew`, `IDeviceIdentityManager.CreateRenewalCandidate` / `CommitRenewedIdentityAsync`) and admin-authorized controlled re-enrollment (`POST /api/devices/approvals/{id}/authorize-reenroll`) requiring explicit admin approval after replacement.
  - Added server-side graphical/API LAN certificate management (`Services/LanCertificateService.cs`, `Controllers/CertificatesController.cs`, `Program.cs` `appsettings.LanTls.json`, and Admin `SettingsPage.tsx` LAN HTTPS Certificate UI) with automatic hostname/LAN IPv4 detection, CA+leaf issuance/rotation, expiry warnings, and public-only `.cer` trust export (`GET /api/certificates/public-trust`, never exporting private keys).
  - Expanded hardware telemetry in `HardwareMonitor.cs` & `HeartbeatDto` / `AgentHub.SendHeartbeat` with real CPU model, RAM MB capacity, Windows version, uptime, network connectivity, and non-blocking ACPI thermal-zone temperature (honestly returning `null` when blocked/unavailable without fabricated data).
  - **Verification:** Solution build **0 warnings / 0 errors**, `BackendTests` **144/144**, `ClientTests` **118/118**, `SecurityTests` **17/17**, Admin `tsc && vite build` **0 errors**. Next pending work: Batch B (remote commands, Lock/Unlock, session lifecycle).
- D01 implementation is complete. The device-authenticated catalog now refreshes safely during agent operation and supplies a customer-initiated LockScreen library only for active sessions. Catalog entries are locally revalidated before display or launch; timer notifications cannot open the library and arbitrary paths/arguments are never permitted. The Admin workflow persists bounded PNG/JPEG/WebP artwork, configures station-specific executable paths, rejects missing/unapproved PC mappings, scopes non-super-admin game access by branch, and provides an authorized maintenance handoff for local installation/configuration. Focused `GameLaunchCatalogTests` passed **3/3**, focused Admin Games tests passed **4/4**, and `GamingCafe.slnx` built with **0 warnings / 0 errors**. Browser and physical-PC launch acceptance remain open.
- B01 enforcement-marker recovery is implemented: an existing persistent marker now keeps the LockScreen watchdog active when its contents, credential, or storage ACL are corrupt, instead of silently disabling enforcement. Recovery remains a deliberate elevated-administrator staging action. Focused `MaintenanceAccessTests` passed **10/10**; real Windows administrator recovery remains pending physical acceptance.

## Latest continuation (supersedes older test counts below)

- The latest complete default-release PostgreSQL suite finished **139 passed, 5 failed, 0 skipped** in reused isolated databases (`artifacts/integration-full-v5/integration-full-v5.trx`). Four tests expect the membership migration excluded by the default build; one cannot create a test-only PostgreSQL role. No production migration was applied in this continuation.
- The default release still excludes membership and wallet. An opt-in experimental build compiles the existing service, controller, model and migration into a separate output for isolated development. Four migration-history tests and focused wallet ledger, replay and concurrent-debit tests passed in disposable PostgreSQL schemas. Membership assignment now serializes replacement and adds a partial unique index; the concurrency test and a direct duplicate-insert constraint check pass. Downgrade also refuses to discard populated plans or wallet accounts, verified on isolated PostgreSQL. The migration still requires protected backup, restore rehearsal, data review and a maintenance window before any operational application. Unverified electronic top-ups are rejected.
- Dashboard SignalR subscriptions now disconnect on in-process branch changes, role demotion and deactivation; a PostgreSQL-backed test passed those cases and stale-token rejection. Cross-process or direct database changes are not yet covered.
- LockScreen observations now require a visible maximized topmost window; IPC observations are captured on the UI dispatcher. Client notification activation and a standalone-launch primitive have focused automated tests, but the launcher is not connected to a trusted catalog or UI and real PC behavior remains unverified.
- Installer rollback now covers more post-copy errors and configuration/ACL restoration, endpoint reconfiguration preserves identity, and certificate export avoids overwrites and cleans partial exports. Focused PowerShell tests passed. Live upgrade, certificate rotation and paid-session safeguards remain unverified; safe paid-session protection requires an atomic backend maintenance lease.
- The compact task tracker is `docs/GCMS-TASK-QUEUE.md`. Layout branch isolation remains blocked on an explicit safe disposition for existing empty or mixed-branch layouts.
- Additional focused work: failed-payment replays now compare amount and reason, refunded/cancelled receipts do not display the original charge as due, and booking/offer/tournament forms use local-time defaults. Billing/receipt tests (7) and frontend time-zone/business tests (7) passed. The default backend build passed; an offline EF migration listing confirms the default build still excludes MembershipAndWalletsFoundation.
- Setup configuration writes now use a same-directory atomic replacement and verify owner/group/ACL preservation. Three isolated tests passed for inherited and protected ACLs and a locked-file failure; the Setup project builds. No installed client was modified.
- The latest complete integration run, with serial collections and reused isolated scratch databases, finished **138 passed, 6 failed, 0 skipped**: `artifacts/integration-full-v4/integration-full-v4.trx`. Four failures expect the excluded membership migration; one test cannot create its restricted role using the scratch connection; the remaining transfer test connected its destination without the required heartbeat. The transfer test now sends a real authenticated heartbeat and passed in a focused rerun. The full suite has not been rerun since that test change.
- The prior full integration run used previously used isolated scratch databases and finished with **133 passed, 11 failed, 0 skipped**: `artifacts/integration-full-v3/integration-full-v3.trx`. Four failures expect the excluded membership migration; the scratch connection used for another case cannot create roles. Other failures included a redacted scratch password, an outdated outbox-group assertion, timeouts, a session-transfer online check, and a lock-recovery race. Do not treat this run as a clean release validation.
- The integration runner's existing serial-collection configuration was not being copied to the test output, so earlier full runs did not honor it. The project now copies it. Six focused cases subsequently passed together with that configuration, including the lock race, lifecycle timeout, snapshot, branch isolation, completion retry and scoped outbox assertion. The serial full-run result is listed above; the suite needs another run after the later transfer-test change.
- Packaged-migration tests that opened new connections from an already-open Npgsql connection lost the redacted password. The isolated fixture now reconstructs connections from the original test input and current scratch schema; the device-revision concurrency and paid-ledger extension cases passed together (2 passed).
- A fresh full PostgreSQL integration run completed with **136 passed, 7 failed, 0 skipped**, before the subsequent real-time changes. Four packaged-migration tests expect the excluded membership migration; the other failures are an admin snapshot count affected by other sessions, a completion-lock retry count mismatch, and a device lifecycle timeout. Their causes remain under investigation. Details: `artifacts/integration-full-v2/integration-full-v2.trx`.
- The snapshot fixture now creates its own branch and its focused lifecycle/reconnect test passes on isolated PostgreSQL. This addresses that fixture's cross-test snapshot contamination; the full suite still needs a rerun.
- The completion-lock retry and K01 heartbeat/timeout/revocation cases also passed on a focused isolated PostgreSQL rerun (2 passed). Their earlier full-suite failures are not proven resolved under full-suite conditions.
- Branch-scoped SignalR snapshots, device events and durable outbox routing were implemented. An authenticated PostgreSQL-backed test passes for two branches and an unrestricted super-administrator, and the focused outbox routing test passes. This is not a full branch-isolation certification: layouts lack branch ownership, and long-lived connections after a role or branch change need review.
- Backend unit tests: 136 passed after the real-time changes. The current solution build succeeded with 0 warnings and 0 errors. The full integration suite has not been rerun after those changes.
- The HTTPS test now uses an appropriately persisted test server certificate. The security suite reported 16 passed outside the sandbox, with certificate validation enabled. An unrestricted `dotnet list GamingCafe.slnx package --vulnerable --include-transitive` reported no known vulnerable packages at that time; ordinary build settings suppress NU1901 through NU1904, so a successful build alone is not a vulnerability scan. This does not establish production certificate acceptance.
- Client warning policy has 5 focused tests passing. The non-modal notification window and actual game/fullscreen behavior need physical testing.
- Isolated PowerShell staging/copy rollback test passed. Post-copy configuration, firewall, service start and health failures are not transactional; delayed automatic startup and active-session protection are not fully addressed. A live installed client upgrade has not been tested.

## Release decision

**No-go / not assessed in full.** The requested two-PC physical acceptance, signed installers, customer/wallet expansion, external payment and messaging integrations, and complete end-to-end regression are not verified. Do not distribute existing outputs as an accepted production release on the strength of this checkpoint.

## Priority findings

| Priority | Finding | Status / evidence |
| --- | --- | --- |
| P0 | Client upgrade previously disabled the service and stopped the LockScreen before verifying protected maintenance storage; failure at staging could leave the old installation stopped. The upgrade also removed enforcement and recovery markers. | Source changed to check maintenance storage before stopping processes and preserve markers when an installation, identity, or marker already exists. Physical upgrade and rollback are not verified. |
| P0 | The local maintenance enforcement watchdog treats unreadable or invalid enforcement state as disabled. | Needs security and recovery design review plus isolated physical tests; do not assume fail-closed behavior. |
| P1 | Reported staging error was collapsed to a generic message. | Preflight now reports relevant ACL/IO errors to the local installer; the exact cause on the reported PC remains unverified. |
| P1 | Installer rollback currently covers only file-copy exceptions, not all later failures or active paid-session protection. | Open. Do not claim transactional repair or upgrade. |
| P1 | Wallet and membership source and migration are excluded from the current compiled release; the new brief requests them. | Requires complete model, endpoint, payment and migration review, isolated rehearsal, backup and a safe maintenance window before operational application. |
| P1 | No EF Core model snapshot was found during the prior migration rehearsal. | Open. Future model-difference checks require a reviewed baseline. |
| P1 | Full PostgreSQL integration run on fresh isolated databases reported 127 passed, 16 failed, 0 skipped. | Open. The station fixture now retains the original isolated connection instead of reusing a redacted connection string. Its session-end 500 was caused by the fixture missing the device-session revision stage; after applying the current command/session migration SQL, all 8 station fixture tests passed. Two stale deadline assertions were corrected to require the existing truthful UNKNOWN outcome and late-success rejection; both passed. The complete suite has not been rerun. Other failures include a migration expectation for currently excluded membership and scratch-role creation privileges. |
| P1 | Actual Lock/Unlock and kiosk behavior on a second authorized physical PC is not established by source inspection or simulated-agent tests. | Physical acceptance remains open. |
| P1 | Production installers, signing, certificate rotation and end-to-end recovery are not established for this revision. | Open. Do not equate existing setup binaries with accepted distributables. |
| P2 | Security suite previously reported a Schannel failure under the sandbox account. | Requires rerun in a suitable Windows environment; do not report TLS acceptance as passed. |

## Evidence collected during this task

- Client agent tests: `dotnet test Tests\ClientTests\GamingCafe.Agent.Tests.csproj --no-restore -p:NuGetAudit=false --logger "console;verbosity=minimal"` — 92 passed, including the new isolated storage-preflight regression.
- Backend unit tests: `dotnet test Tests\BackendTests\GamingCafe.Api.Tests.csproj --no-build --logger "console;verbosity=minimal"` — 134 passed.
- Admin frontend tests: `npm.cmd test -- --run` from `frontend\GamingCafeAdmin` — 204 passed in 22 files when run outside the restricted sandbox because esbuild could not traverse the parent path inside it.
- Admin frontend verification build: `npm.cmd run build -- --outDir ..\..\artifacts\gcms-frontend-verification-20261208` — passed; this directory is a build check, not a customer release.
- Security tests: `dotnet test Tests\SecurityTests\GamingCafe.SecurityTests.csproj --no-build --logger "console;verbosity=minimal"` — 15 passed, 1 failed during a real HTTPS handshake. The restricted run reported unavailable Schannel credentials; an unrestricted retry failed with an unexpected TLS EOF, so the cause is not established and TLS acceptance remains open.
- Solution build: `dotnet build GamingCafe.slnx --no-restore -p:NuGetAudit=false` — passed; four NU1900 vulnerability-feed connectivity warnings.
- Focused PostgreSQL session/idempotency/completion and authenticated SignalR command tests: 40 passed on `gcms_integration_scratch_20261208`.
- Full integration suite: 127 passed, 16 failed, 0 skipped on isolated `gcms_full_regression_20261208` and `gcms_branch_stage1_test_20261208_full`; the full run predates the station-fixture connection fix.
- After fixing the scratch connection and applying the missing lifecycle stages to its isolated fixture, `dotnet test Tests\IntegrationTests\GamingCafe.IntegrationTests.csproj --no-build --filter "FullyQualifiedName~StationMigrationTests"` — 8 passed.
- Installer PowerShell parser accepted the modified script; actual Windows service installation was not exercised.
- The local machine's `C:\ProgramData\GamingCafe` had an untrusted owner and additional inherited rules, but it is not established that this is the physical PC or protected subdirectory from the user's report. No ACLs were modified during inspection.
- PC 2 was authorized by the user for physical tests after verifying safety. The current host Wi-Fi address is `172.20.10.3`; the supplied PC 2 address `192.168.29.226` did not respond to one ping and the supplied server address `192.168.29.98:5022` was unreachable, including an unrestricted network check. No physical tests or disruptive commands were performed.
- Production database was not migrated or modified as part of this task.

## Next work

1. Complete isolated regression tests for fresh install, upgrade, marker preservation and preflight failure; implement full service/binary/configuration rollback and active-session safeguards.
2. Reproduce lock, unlock and command reconciliation using isolated authenticated SignalR and IPC tests, then verify actual Windows operation on an authorized client PC.
3. Reconcile membership and wallet scope with the current schema and thoroughly test financial integrity before a migration proposal.
4. Run backend, client, integration, frontend and security suites against explicit isolated targets; retain failures and skipped counts.
5. Complete the remaining feature inventory, UI, installer, recovery, certificate and release work requested in the brief. Use the final Word report and workbook only when their evidence and coverage can be validated.

## PC 2 acceptance prerequisites

The following is a pending test procedure, not evidence that any step passed:

1. Put the server, this development host and the dedicated client on the intended LAN. Verify their current IPv4 addresses and the server HTTPS certificate identity; do not assume the historical addresses still apply.
2. From the authorized Admin UI, identify PC 2 by device and station identity. Confirm it has no active or paused session, customer, or unsaved work. Verify an authorized administrator is physically present and can recover the PC if its network connection or LockScreen fails.
3. Record the installed Client version, service state, existing device identity and configuration, current kiosk/lock state, backup and recovery readiness. Never delete or disclose the identity or private keys.
4. Using a verified test package and approved credentials, perform the fresh-install, upgrade, repair and rollback, certificate trust and rotation, enrollment, lock/unlock, session lifecycle and 15/10/5-minute notification cases in the user's section 43. Record each request, actual PC observation, acknowledgement and final Admin state separately.
5. Only with the same safety checks still satisfied, run restart, shutdown, sleep, hibernate and wake tests; observe the actual PC and distinguish scheduled commands from observed outcomes. Exercise disconnect/reconnect, offline expiry, recovery, IP-change handling, game installation and launch, revocation and authorized re-enrollment.
6. Test multi-monitor, real game/launcher and security compatibility; report unsupported modes. Record payment, wallet and membership cases only after those features have been implemented and tested on isolated data.
7. Record exact versions, machine identities, dates, outcomes, logs with secrets removed, failures and remediation. Re-run failed cases after repair; do not mark skipped or unobserved cases passed.

## Batch B Completed (Remote Commands, Observation & Modular Agent Services)

- **Backend (`backend/GamingCafeApi`):** Updated `DeviceCommandService.DispatchCommandAsync`, `DeviceCommandsController`, and `BulkDeviceCommandsController` (`CommandTypes.Normalize` maps `WAKE_ON_LAN` -> `WAKE`, `PayloadJson` forwarded on single and bulk dispatch, `PLAYER_MESSAGE` and `CLOSE_APPROVED_APPLICATION` validate non-empty target/message payloads, `ENTER_MAINTENANCE` and `UPDATE_CLIENT` block on active/paused/created sessions).
- **Client Agent (`client/GamingCafeClientAgent` & `client/GamingCafeLockScreen`):**
  - Updated `CommandExecutor` to verify live companion overlay observation (`CompanionConnected && OverlayVerified`) for confirmed `LOCK`/`UNLOCK` results while preserving unconfirmed fallback behavior, plus implementations for `WAKE`, `GET_STATUS`, `PLAYER_MESSAGE`, `ENTER_MAINTENANCE`, `EXIT_MAINTENANCE`, `REFRESH_CONFIGURATION`, `CLOSE_APPROVED_APPLICATION` (strictly limited to synced approved catalog executables), and `UPDATE_CLIENT` (HTTPS + SHA-256 + active-session guard).
  - Extracted modular services registered in `Program.cs`: `GameCatalogStore`, `CommandExecutionExtensions`, `CommandRouterService`, and `SessionSyncService`.
  - Updated `LockScreenIpcServer` and `MainWindow.xaml.cs` for remote maintenance transitions and `PLAYER_MESSAGE` IPC confirmation.
- **Verification after final Batch B edits:**
  - `dotnet build GamingCafe.slnx -c Release --no-restore -m:1 -p:UseSharedCompilation=false -p:NuGetAudit=false` -> `0 Warning(s), 0 Error(s)`.
  - `BackendTests` (`dotnet test Tests\BackendTests\GamingCafe.Api.Tests.csproj -c Release --no-build`): `151/151` passed (`0` failed, `0` skipped).
  - `ClientTests` (`dotnet test Tests\ClientTests\GamingCafe.Agent.Tests.csproj -c Release --no-build`): `124/124` passed (`0` failed, `0` skipped).

## Batch C Completed (Gaming Client Dashboard UI, 14-State LockScreen, Multi-Monitor & Kiosk Hardening)

- **Shared & Backend Catalog (`SharedDtos.cs`, `DeviceControllers.cs`, `StandaloneGameLauncher.cs`):** Added nullable `Category` and `Publisher` projection on `ApprovedGameLaunchDto` and local executable existence (`IsInstalled`) detection in `ApprovedStandaloneGameCatalog`.
- **Theme & ViewModels (`client/GamingCafeLockScreen/Styles/ThemeResources.xaml`, `App.xaml`, `ViewModels/`):**
  - Applied cohesive `#0B0D12` / `#151922` / `#E11D48` / `#22C55E` / `#F59E0B` / `#F1F5F9` palette tokens.
  - Added `DashboardViewModel` and `PlayerPreferencesStore` covering all 14 LockScreen presentation states (`Starting`, `Connecting`, `AwaitingApproval`, `AvailablePc`, `CustomerLogin`, `GuestSession`, `Paused`, `Expired`, `AdminLock`, `Revoked`, `ServerDisconnected`, `Maintenance`, `Updating`, `RecoveryRequired`), game search, category filters, favorites, recently played, installed badges, announcements, and support request tracking without placing business logic in code-behind.
- **LockScreen & Non-Activating Overlays (`MainWindow.xaml(.cs)`, `QuickHudWindow.xaml(.cs)`, `SessionNotificationWindow.xaml(.cs)`, `SecondaryOverlayWindow.xaml(.cs)`, `MultiMonitorOverlayManager.cs`, `Apply-LockScreenHardening.ps1`):**
  - Implemented multi-monitor secondary display dark cover overlays (`EnumDisplayMonitors` / `GetMonitorInfoW`) active only while locked/restricted and cleared cleanly during active sessions or maintenance.
  - Kept `QuickHudWindow` and `SessionNotificationWindow` non-activating (`ShowActivated=False`, `WM_MOUSEACTIVATE` -> `MA_NOACTIVATE`) and preserved `UiObservationPolicy.Evaluate` contracts (`LOCKED` / `UNLOCKED`).
  - Added `-Status` inspection support to `Deployment/Scripts/Apply-LockScreenHardening.ps1`.
- **Verification after final Batch C edits:**
  - `dotnet build GamingCafe.slnx -c Release --no-restore -m:1 -p:UseSharedCompilation=false -p:NuGetAudit=false` -> `0 Warning(s), 0 Error(s)`.
  - `BackendTests` (`dotnet test Tests\BackendTests\GamingCafe.Api.Tests.csproj -c Release --no-build`): `151/151` passed (`0` failed, `0` skipped).
  - `ClientTests` (`dotnet test Tests\ClientTests\GamingCafe.Agent.Tests.csproj -c Release --no-build`): `138/138` passed (`0` failed, `0` skipped).

## Batch D Completed (Authenticated Recovery Center, Server IP Recovery & Game Installation Mode)

- **Shared (`client/GamingCafeClientShared/Security/AtomicConfigurationWriter.cs`):** Extracted atomic configuration writer with ACL descriptor preservation for shared use across Setup Wizard and Recovery Center.
- **Recovery Center & IPC (`client/GamingCafeLockScreen/Services/RecoveryCenterService.cs`, `RecoveryCenterWindow.xaml(.cs)`, `MainWindow.xaml.cs`, `LockScreenIpcServer.cs`, `AgentWorkerService.cs`):**
  - Implemented fail-closed Administrator Recovery Center (`Ctrl+Alt+Shift+F12` or LockScreen recovery trigger) gated by elevated Windows Administrator or verified local `MAINTENANCE_AUTH` IPC password.
  - Added Server IP/Port HTTPS update (preserving `identity.bin` and `BackendDeviceId`), live TLS endpoint testing and public `.cer` trust import (strictly rejecting private keys `.pfx`/`.p12`/`.key`), `RECOVERY_RECONNECT` live agent reload & SignalR reconnect, Game Installation Mode + `.exe` scanner (excluding installers/uninstallers/GCMS binaries) + instant kiosk lock restoration, verified SHA-256 backup & authorized re-enrollment reset, failed update state cleanup, and sanitized ZIP diagnostic bundle export (strictly excluding secrets/identity/private keys).
- **Verification after final Batch D edits:**
  - `dotnet build GamingCafe.slnx -c Release --no-restore -m:1 -p:UseSharedCompilation=false -p:NuGetAudit=false` -> `0 Warning(s), 0 Error(s)`.
  - `ClientTests` (`dotnet test Tests\ClientTests\GamingCafe.Agent.Tests.csproj -c Release --no-build`): `144/144` passed (`0` failed, `0` skipped).

## Batch E Completed (Single-EXE Installer, Server Maintenance Lease & Signed Update Verification)

- **Atomic Server Maintenance Lease (`Repositories.cs`, `IRepositories.cs`, `Services.cs`, `DeviceControllers.cs`, `SharedDtos.cs`):** Added `POST /api/devices/{id}/maintenance-lease` and `DELETE /api/devices/{id}/maintenance-lease` using `DeviceWriteTransaction` advisory lock (`session-power:{deviceId}`). Rejects `409 Conflict` when `ACTIVE`, `PAUSED`, or `CREATED` sessions exist, and blocks new paid sessions (`CreateSessionWithPowerCommandGuardAsync`) until released or expired.
- **3-Screen `GCMS-Client-Setup.exe` Wizard & Single-EXE Bundler (`client/GamingCafeAgentSetup/`, `Deployment/Scripts/Build-ClientSetup.ps1`, `Build-ProductionRelease.ps1`):**
  - Updated `MainViewModel.cs`, `MainWindow.xaml`, `InstallerService.cs`, and `GamingCafe.AgentSetup.csproj` into a streamlined 3-screen setup flow (`Welcome -> Connect, Verify TLS, Import Public .cer & Register -> Install Progress & Service Health Check`) preserving `identity.bin` on upgrades, embedding `GamingCafe.ClientPayload.zip` cleanly with zip-slip path containment checks, and verifying post-install Windows Service + binary health.
- **Signed Update Verification & Coordinator (`client/GamingCafeClientAgent/Updates/SignedUpdateVerifier.cs`, `ClientUpdateCoordinator.cs`, `Program.cs`):** Added constant-time SHA-256 verification and native Win32 `WinVerifyTrust` Authenticode signature validation with active-session guard and staging cleanup on failed verification.
- **Verification after final Batch E edits:**
  - `dotnet build GamingCafe.slnx -c Release --no-restore -m:1 -p:UseSharedCompilation=false -p:NuGetAudit=false` -> `0 Warning(s), 0 Error(s)`.
  - `BackendTests`: `155/155` passed (`0` failed, `0` skipped).
  - `ClientTests`: `147/147` passed (`0` failed, `0` skipped).
  - `Tests\ClientInstallRollback.Tests.ps1`: passed.

## Batch F Completed (Full-Suite Regression, Isolated PostgreSQL Verification & Release Packaging)

- **Integration & Contract Alignments for Final Regression:**
  - `backend/GamingCafeApi/Services/Services.cs`: Updated `RegisterDeviceAsync` (`credentialMatches`) so an existing `REJECTED` device re-submitting with its matching certificate thumbprint succeeds (`REVOKED` and thumbprint mismatches still fail cleanly).
  - `client/GamingCafeClientAgent/Commands/CommandExecutor.cs`: Updated `GET_STATUS` to probe live IPC health (`GetObservation()` / `UI_PING`) when LockScreen IPC is attached, cleanly transitioning or surfacing unhealthy UI state.
  - `Tests/IntegrationTests/PackagedMigrationTests.cs`, `PostgreSqlIntegrationTests.cs`, `StationMigrationTests.cs`: Updated migration test baseline with `#if EXPERIMENTAL_MEMBERSHIP` guard plus `ApprovedGameLaunchCatalog` and `GameCatalogArtwork`, seeded `00000000-0000-0000-0000-000000000100` in disposable audit tests, and ensured `device_commands.payload_json` exists in legacy station schema tests.
- **Full Verified Regression Results (after final code edits):**
  - `dotnet build GamingCafe.slnx -c Release --no-restore -m:1 -p:UseSharedCompilation=false -p:NuGetAudit=false` -> `0 Warning(s), 0 Error(s)`.
  - `Tests\BackendTests\GamingCafe.Api.Tests.csproj` (`Release`, `--no-build`): `155/155` passed (`0` failed, `0` skipped).
  - `Tests\ClientTests\GamingCafe.Agent.Tests.csproj` (`Release`, `--no-build`): `147/147` passed (`0` failed, `0` skipped).
  - `Tests\SecurityTests\GamingCafe.SecurityTests.csproj` (`Release`, `--no-build`): `17/17` passed (`0` failed, `0` skipped).
  - `Tests\IntegrationTests\GamingCafe.IntegrationTests.csproj` (`Release`, `--no-build`, isolated PG scratch DBs `gcms_integration_test_verify` & `gcms_branch_stage1_test_verify`): `145/145` passed (`0` failed, `0` skipped).
  - `Tests\ClientInstallRollback.Tests.ps1`: `PASS` (`0` failures).
  - `frontend/GamingCafeAdmin`: `npm run build` (`tsc && vite build`) succeeded + `npx vitest run` (`24 test files`, `211 passed`, `0` failed).
  - Standalone `GCMS-Client-Setup.exe` bundle verified at `Release\ClientSetup-Verify\GCMS-Client-Setup.exe` (`236,267,742` bytes, SHA-256 `B66AA1E37123A9969471905394ABBEA105D0105C3997BDC3C013CAAF90001E64`).
- **Remaining Operational / Hardware Prerequisites (Cannot Be Automated Locally):**
  - **Physical PC 2 Acceptance (`B03`, `C03`, `H05`):** Both `192.168.29.226` and `192.168.29.98` timed out on ICMP Ping and TCP ports `443`, `5022`, `3389`, and `5985` during final verification. Physical PC 2 installer execution, `.cer` trust import, multi-monitor secondary cover, kiosk focus lock, and hardware reporting remain pending until an authorized physical PC 2 is powered on and reachable.
  - **Authenticode PE Code Signing (`E04`):** Both `Deployment\Scripts\Build-ClientSetup.ps1` and `SignedUpdateVerifier` enforce `WinVerifyTrust` / PE signing checks in signed update workflows; applying a production Authenticode signature to `GCMS-Client-Setup.exe` / update packages requires supplying an organizational `.pfx` code-signing certificate with `signtool.exe`.

## Git Integration Checkpoint — 2026-12-10

- Fast-forwarded local `Dev-roo` from `8c4155a` to the confirmed intended GitHub review tip `9e02e6a` (`origin/Development/review`) after preserving the original commit on `backup/Dev-roo-pre-integration-20261209-0110` and in `stash@{0}` (tracked and untracked development work). No commit or push was made.
- Reconciled backend, Agent, LockScreen, installer, migration, Admin, billing, branch/TLS, wallet, reporting and test changes. Kept the newer Agent command/session/IPC protections and restored complete reviewed Admin implementations where the merge-tip copies were incomplete.
- Repaired integration regressions: duplicate branch model/DbSet mapping, duplicate session branch shadow mapping, user-controller/test contract drift, direct billing-list header handling, self-demotion conflict behavior, bounded session-duration validation, and Admin Settings/Users/Audit/Roles build regressions.
- Verification: `GamingCafe.slnx` Release build passed with `0` warnings and `0` errors; Admin `npm.cmd run build` passed; focused Agent tests `159/159`, backend command/device/session/auth tests `76/76`, and K04 security tests `4/4` passed. No migration was applied; 23 unique migration IDs were inspected.
- Remaining operational work: execute the authorized two-PC deployment/restart/reconnect/LockScreen IPC acceptance procedure on an isolated LAN target. The required `docs/Handover/GCMS-CLAUDE-AI-START-HERE.md` source was not present, so no handover document was generated in this integration pass.
