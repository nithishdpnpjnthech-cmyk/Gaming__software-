# GCMS implementation tracker

## Stage 1 — folder restructure (done, local commits only)

Pure moves plus reference fixes. No database schema, migration ID, assembly/namespace name, Windows service name,
pipe name or `UserSecretsId` was changed.

### Path mapping

| Before | After |
|---|---|
| `backend/GamingCafeApi/*` | `Backend/` (no wrapper folder) |
| `Tests/BackendTests`, `Tests/IntegrationTests`, `Tests/SecurityTests` | `Backend/Tests/BackendTests`, `…/IntegrationTests`, `…/SecurityTests` |
| `frontend/GamingCafeAdmin/*` | `Frontend/` |
| `client/GamingCafeClientAgent` | `Client/Agent` |
| `client/GamingCafeLockScreen` | `Client/LockScreen` |
| `client/GamingCafeClientShared` | `Client/Shared` |
| `client/GamingCafeAgentSetup` | `Client/Setup` |
| `Tests/ClientTests`, `Tests/ClientInstallRollback.Tests.ps1` | `Client/Tests` |
| `Tests/DatabaseTargetGuard.Tests.ps1`, `Tests/Test-LanCertificate.Tests.ps1` | `Scripts/Tests` |
| `Database/` | `Scripts/Database/` |
| `Deployment/` | `Scripts/Deployment/` |
| `Tools/` | `Scripts/Tools/` |
| `docs/*` | `Documentation/` |
| root `A0x_*`, `GCMS_*`, `TASKS_*` reports | `Documentation/Archive/` |
| root `migration_upgrade.sql`, `Backend/migration_upgrade.sql` | first `Documentation/Archive/`, then `Scripts/Database/Archive/Stray/` (see its README) |
| `Tests/GamingCafe.*.Tests` (unused duplicates) | `Documentation/Archive/LegacyTestProjects/` |

Also: `Release/` is kept empty in git (`.gitkeep` only); `wwwroot/assets` bundles are generated and now ignored;
the stray empty `frontend/package-lock.json` and the node_modules-only `frontend/gamingcafe-admin` were removed.
The `.github` folder holds only a tool runtime folder, so there are no CI workflows to update.

### Verification at the new paths (Release configuration)

| Gate | Result |
|---|---|
| `dotnet build GamingCafe.slnx -c Release` | 0 warnings, 0 errors |
| Backend unit tests | 272 passed |
| Client tests | 159 passed |
| Security tests | 21 passed |
| Integration tests (scratch PostgreSQL, default configuration) | 186 passed, 23 skipped (M03, need a privileged connection), 0 failed |
| Frontend `npm ci`, `tsc --noEmit`, `eslint .` | pass (0 errors, 5 existing `exhaustive-deps` warnings) |
| Frontend `vitest run` | 272 passed |
| Frontend `npm run build` | pass |
| Frontend `node --test tests/service-adapters.test.mjs` | 10 passed |

### Known issues carried forward (not caused by the restructure)

1. ~~M03 schema drift (5 tests)~~ resolved in code, see "M03 drift: decisions" below. The six additive/hardening migrations
   were applied to the local operational `gamingcafe_gcms` database on 2026-12-10 after an exact-history and no-precreated-table
   preflight. The application runtime role remains least-privilege and cannot perform schema writes; the upgrade used the separate
   database-owner identity through its protected local credential store. The database is now at all 24 source migrations.
2. ~~Timing race in `SessionManagerHttpTests`~~ fixed, see "Housekeeping after Stage 1".

## Housekeeping after Stage 1

- Folder case verified: `git ls-files` shows exactly `Backend/ Client/ Documentation/ Frontend/ Release/ Scripts/` (plus root files).
- Legacy tests salvaged into the active projects: `AgentHubSequenceTests` (+1, backend 272 -> 273) and `Phase2To7Tests`
  (+11, client 159 -> 170). `HardwareMonitor_LeavesUnsupportedMeasurementsUnavailable` asserted `GpuName == null`, which is no
  longer true because the monitor reports the real GPU on Windows. It now asserts the contract that still holds: a value is
  either genuinely reported (in range, non-empty) or null, never a placeholder; everything is null off Windows.
- Test-host race fixed at the root: every test class hosts its own API against one database, so each host's
  `SessionTimerBackgroundService` could complete sessions another test had just made "expired". The timer registration now
  honours `BackgroundServices:SessionTimer:Enabled` (default **true**, production unchanged). The integration test assembly turns it
  off for all hosts (`TestHostDefaults`), and the one test that exercises the real timer opts in with `UseSetting`.
- CI added in `.github/workflows/ci.yml` (windows .NET job, ubuntu frontend job, windows PostgreSQL integration job; skipped tests
  are listed as SKIPPED by `Scripts/Tools/Summarize-TestResults.ps1`; M03 runs as its own step, which is blocking now that the drift
  is fixed, and a "Model snapshot guard" step runs `dotnet ef migrations has-pending-model-changes`). The workflow has not run on
  GitHub yet: it was only YAML-validated locally.
- Release builds from a fresh clone: `Build-ProductionRelease.ps1` and `Publish-GamingCafe.ps1` now run `npm ci` before the build,
  the published `wwwroot` is replaced by the fresh `Frontend/dist`, and the release script fails if `index.html` references a bundle
  that is not in the package. `Backend/wwwroot/index.html` is still tracked and references untracked bundles: a plain `dotnet run`
  on a fresh clone serves a broken page unless the dashboard is run through Vite (`npm run dev`) or a release is built.
  Proposal: untrack that file too (decision needed).

## M03 drift: decisions (code and scratch databases only; nothing applied to a real database)

Evidence gathered on 2026-12-10 on scratch copies of the real data. The tables created by the five unapplied migrations exist in no
real database on the server (every database was searched); only scratch databases contain them, so editing those migrations
cannot disturb an applied history.

| # | Finding | Decision | Where |
|---|---|---|---|
| 1 | `gaming_sessions.station_id`: model `Guid?`, database NOT NULL | **Model stays nullable.** `trg_gaming_sessions_resolve_station` (BEFORE INSERT) fills the column from the approved device's active station, and a device-only session start sends null. Making the property required broke every code path and unit test that creates a session without naming a station. The M03 nullability rule now exempts a `ValueGeneratedOnAdd` property on a table that has a BEFORE INSERT trigger. | `GamingCafeDbContext.cs`, `M03SchemaAndIntegrityTests.cs` |
| 2 | Money precision: model/database (12,2) vs the project rule (10,2) | Wallet and final-invoice columns are **(10,2)** in the model and in the two unapplied migrations that create them. A wallet top-up above 99,999,999.99, or one that would push a balance past it, is now rejected (400 / 409) instead of overflowing the column (covered by two `NotificationsAndWalletTests` cases; each was mutation-checked by weakening its guard). `pc_stations.x/y/width/height` stay plain `numeric` (layout coordinates, not money; an existing column is not retyped) and are exempted by name in the test. | `GamingCafeDbContext.cs`, `20261208120000_SessionFinalInvoices`, `20261209140000_UserNotificationsAndCustomerWallets`, `CustomerWalletService` |
| 3 | Missing `idx_session_transactions_status_created` | Added inside the unapplied `20261208120000_SessionFinalInvoices` (`CREATE INDEX IF NOT EXISTS`, dropped in `Down`). | that migration |
| 4 | 10 `uuid *_id` columns without a foreign key | Orphan check on the scratch copy of the real data: 0 orphans everywhere (`session_invoice_finalizations` has 5 rows; the others are empty). **Foreign keys added:** `session_final_invoices.finalized_by_user_id -> users` (RESTRICT, inside the unapplied migration) and, in the new additive `20261210120000_ReferentialIntegrityFollowUp`, `session_invoice_finalizations.actor_user_id -> users` (RESTRICT), `maintenance_audit_events.device_id -> devices` (CASCADE, like every device log table), `tournaments.winner_participant_id -> tournament_participants` (SET NULL), `pos_stock_movements.reference_id -> pos_orders` (RESTRICT; only SALE movements set it). The migration re-checks for orphans itself and stops with a count if it finds one. **Left unconstrained on purpose** (reason per column in `M03SchemaAndIntegrityTests`): `agent_logs.correlation_id`, `agent_logs.event_id`, `audit_logs.target_id`, `maintenance_audit_events.event_id`, `session_invoice_finalizations.correlation_id`, `session_operations.caller_id`, `staff_refresh_tokens.family_id`, `user_notifications.entity_id`. | the two migrations above, `BusinessModulesModelBuilderExtensions.cs` |
| 5 | Stale expected-migration lists | `Migrations_AllApplied_InOrder` now spells out all 24 migrations; `PackagedMigrationTests` gained the new one. | tests |
| 6 | Two more stale M03 expectations that the first failures had hidden | The missing-device insert is refused by the station trigger (check violation) before the foreign key is evaluated, so the test asserts both layers; `ON DELETE RESTRICT` surfaces as SQLSTATE 23001, not 23503. | `M03SchemaAndIntegrityTests.cs` |

Also in this change set:

- **Model snapshot** `Backend/Data/Migrations/GamingCafeDbContextModelSnapshot.cs` (generated for the model at this point; no Designer
  files for the 24 historical migrations, they are not needed to apply or script migrations). `dotnet ef migrations
  has-pending-model-changes` now exits 0 on the current model and 1 after any model change without a migration; `ModelSnapshotTests`
  asserts the same without a database, and CI runs the command.
- **`MigrationIdentityTests`** (no database): migration ids are unique and well formed, the shipped history is an unchanged prefix, a new
  migration must sort after the last shipped one, and only the two historical shared timestamps (`20261203120000`,
  `20261208100000`) are allowed.
- **Notification inbox race** (the `Task11` flake): two overlapping syncs hit `uq_user_notifications_outbox_recipient`; the loser's
  whole batch was dropped, including rows the winner had not seen. The sync now re-reads and fans out what is still missing
  (`NotificationInboxConcurrencyTests` reproduces it deterministically and fails on the old behaviour). The outbox dispatcher's own
  fan-out has the same unguarded window (a lost race rolls back its batch and the rows are re-delivered on the next tick); not changed here.
- **Archive**: 11 unreferenced SQL scripts and the two stray `migration_upgrade.sql` files moved to `Scripts/Database/Archive/` with a manifest
  and the proof method. Tested rollbacks and everything a script or document still names stayed.
- **Least-privilege runtime role (`gcms_app`)**: `Scripts/Database/Scripts/maintenance/grant_application_role.sql` is the single source for
  `Grant-ApplicationRole.ps1` (now a thin wrapper) and for `M03LeastPrivilegeRoleTests`, which proves on a disposable database that the
  role does DML but no DDL/TRUNCATE/CREATE, can use a table a later migration adds without a re-grant, and cannot write
  `__EFMigrationsHistory` (four mutations were each caught). The whole integration suite was also run as the real `gcms_app` login (separate
  throwaway cluster, upgraded copy of the real data): 157 passed, 31 failed, 24 skipped (M03, off by design). None of the 31 is a missing
  grant: 26 tests create a database, one creates a trigger function, one adds a CHECK to a table it does not own, one needs the owner's
  identity, one is refused at `TRUNCATE` before the immutability trigger it targets (a stronger barrier), and one collides with leftover
  customers and fails the same way as the owner. Finding fixed: the old blanket grant also gave the role write access to the migration history.
  `Apply-Migrations.ps1 -GrantApplicationRole` (opt-in; the role name is validated before the database is touched) runs the grant after a
  successful bundle, `Install-Server.ps1` prints the instruction, and `Scripts/Tests/ApplicationRoleGrant.Tests.ps1` (offline, ten mutations
  caught) runs in CI together with the other script tests. Not done: making the audit tables append-only for the role (no runtime code updates
  or deletes them; recommendation only).

## Operational migration repair — 2026-12-10

- Root cause: `DatabaseSchemaStartupGuard` correctly stopped the API because the live database history ended at 18 of 24 source
  migrations. The normal `gcms_app` runtime login was correctly refused DDL permission and was not used for the upgrade.
- Preflight verified the exact six missing migration IDs and confirmed that none of the six new target tables had been created outside
  migration history. The verified database-owner connection then applied `PricingSnapshotAndQuotes`, `SessionEventTypesUnion`,
  `SessionFinalInvoices`, `UserNotificationsAndCustomerWallets`, `HumanSecurityRevision`, and
  `ReferentialIntegrityFollowUp` without resetting, recreating, or manually editing migration history.
- Post-upgrade verification: all 24 migrations are recorded; the six new tables exist; live `GET /api/health` returned `Healthy`
  with database connectivity, `GET /api/health/ready` returned `Ready`, and the backend was left running on local HTTP port 5268.
  Security-gate checks returned 401 for administrator session, device approval, station, session, remote-command, and Agent SignalR
  negotiation routes. The focused backend Agent/device/command/session/auth/schema subset passed 84/84.
- No synthetic device, station, session, approval, or remote-command record was created in the operational database. A credentialed
  end-to-end command workflow remains a controlled acceptance test, not a startup or migration blocker.

## Core bug-fix pass: AF01 (kiosk fail-closed) and AF02 (session ordering), 2026-12-10

Work items come from `Documentation/Functional-Audit/` (AF01 P0, AF02 P1). Everything below is local: committed on `Dev-roo` and not pushed.

### AF01, kiosk fail-closed recovery: code complete, verified locally, physical proof pending

| Defect | Fix | Proof |
|---|---|---|
| A damaged `agent_config.json` or device identity ended or idled the Agent before its IPC server and companion watchdog started, leaving the desktop open | `RunAgentAsync` starts the IPC server and the watchdog first, then waits in a degraded loop (`InitializeConfigurationAndIdentityAsync`) that never rewrites identity, never contacts the Backend, re-reads every 5 s and tells the LockScreen `RECOVERY_STATUS` | `FailClosedStartupTests` (8). `AgentTests.InvalidIdentity…` was rewritten: its old assertions (`ipc.Start` never, companion never) encoded the fail-open behaviour |
| A missing enforcement marker meant "not enforced", with no independent record that protection was ever enabled | `EnforcementEvaluator`: marker, credential and storage trust decide; an HKLM ledger (`SOFTWARE\GamingCafe\ClientAgent`, recorded **before** the marker) keeps a deleted marker enforced; the deliberate disable (`--stage-lockscreen`) clears both | `EnforcementStateTests` (34) |
| A directory or an unreadable file squatting on the marker name counted as "absent" (`File.Exists`) | probe with `File.GetAttributes`; only not-found is absent | `DirectoryOccupyingTheMarkerName_StillEnforces` |
| Recovery dead end when the maintenance directory owner/ACL was invalid | elevated `--repair-maintenance-storage`: secures the tree, quarantines exposed credential material, never touches markers or the audit outbox, never turns protection off | 4 repair tests |
| `Apply-LockScreenHardening.ps1` was not gated and its revert needed a backup; `Apply-GamingPCPolicy.ps1` kept no UAC/service-ACL backup and `Restore-GamingPCPolicy.ps1` claimed "Administrative tools unlocked" | hardening runs only after `--check-recovery-verified`, reverts only the five values it owns (`-Revert -ForceRemove` when the backup is gone); the PC policy records and restores the service SDDL and the UAC values and reports partial failure honestly | `LockScreenHardening.Tests.ps1` (functional, HKCU test hive), `GamingPcPolicyReversibility.Tests.ps1` |
| Setup printed "Kiosk protection is active" because `enforcement.json` existed | elevated read-only `--protection-state` JSON from the Agent's own evaluation; Setup believes only a healthy report, no answer or a hung Agent (killed after 10 s) means "unverified" | `ProtectionStateReportTests` (57) |

Already covered before this pass and re-checked: administrative lock survives restart, a revoked or denied enrolment relocks and blocks
maintenance authentication, a trusted paid session is not interrupted by maintenance authentication (`LockScreenTests`).

Evidence: 10 mutations of the Agent code were each caught by the new tests (marker probe, ledger, three fail-open variants, fatal startup, IPC order,
ledger order, repair deleting the marker, disable keeping the ledger), plus 12 mutations of the installer and ordering code and 5 of the hardening
script. One mutation exposed a test that hung instead of failing; it is now bounded (`AgentServiceBlockerTests`). Full Client suite: 301 passed, 0 failed
(170 before this pass).

Not done in AF01: restrictive Windows policy is still **not applied by the installer** (`Install-ClientSuite.ps1` does not call
`Apply-LockScreenHardening.ps1`); that belongs to the installer integration task. Physical two-PC confirmation is pending.

### AF02, authoritative same-session ordering: reviewed, contract written, one gap fixed, verified on PostgreSQL

The existing design (database revision triggers `13_*`/`14_*`, authoritative snapshot, DPAPI ordering record, event hints) already handled the
required scenarios and has real-SignalR + PostgreSQL integration coverage. Findings and changes:

- **Contract documented**: `Documentation/Production/SessionOrderingContract.md` (authority, counters, snapshot, acceptance rule, scenario table with proof,
  failure behaviour, restore procedure, compatibility rules). No wire change was needed or made.
- **Gap fixed**: a transfer that raced a pause, resume, extension or end surfaced as an unhandled error (HTTP 500). `ArenaActionsService.TransferSessionAsync`
  now maps the optimistic-concurrency failure to `SessionConflictException` (HTTP 409); the transaction rolls back, nothing moves, no hint is sent.
  Proof: two in-memory unit tests and two PostgreSQL tests (`SessionTransferRaceTests`: pause wins, end wins, full rollback, retry judged on the new state);
  both mutations (translation removed, conflict swallowed) are caught by both sets.
- **Divergent dead code removed**: `SessionSyncService` carried an unused, weaker copy of the ordering rule (it accepted PAUSED to ACTIVE at an unchanged
  revision) and other duplicates. Only `AgentWorkerService.IsOrderingCompatible` remains; `SessionOrderingContractTests` (27) pin 22 scenarios plus the
  completion-lock rule and fail if a second copy reappears.
- **Known limit, documented, no code**: restoring a database older than the PCs' ordering records makes every Agent refuse snapshots and stay locked
  (deliberate). The runbook gives the per-PC procedure (stop service, move `session-ordering.bin` aside, start).
- PostgreSQL run (throwaway cluster, scratch database): transfer race 2/2, real-SignalR ordering 1/1, extension vs expiry 1/1, paused-session IPC restart and
  backend outage 1/1, transition and stale-write 1/1, concurrent pause and termination 1/1.

### AF05, React hook-dependency warnings in the Admin frontend: fixed (no suppression), verified locally

Cause: each of the five pages (`AuditLogsPage`, `NotificationsPage`, `ReportsPage`, `SettingsPage`, `UsersPage`) defined its loader inside the component, so the
loader was re-created on every render, and the effect listed the loader's inputs instead of the loader. That is what `react-hooks/exhaustive-deps` was
reporting, and it hid four real defects:

| Defect | Fix | Proof |
|---|---|---|
| Nothing ignored a superseded response. The audit log sends a request per keystroke; a slow answer to an older search could land after the answer to the current one and replace it, so the screen showed rows for filters that were no longer selected (same for the report range, the user list, the inbox and the outbox) | new `src/hooks/useLatestRequest.ts` ("latest request wins": `begin()` returns an `isCurrent()` check; a newer load or leaving the page supersedes). Loaders are `useCallback` with their real inputs, the effects depend on the loader, and a superseded request writes nothing (data, error or the loading flag) | `LoaderOrdering.test.tsx` (12 page tests: out-of-order answers, a superseded failure, the loading flag, the users request being cancelled) and `useLatestRequest.test.tsx` (4) |
| `ReportsPage` never cleared the "operational finance report" error after a later load succeeded, so the red banner stayed next to correct figures | `load` clears it when it starts | `the finance-report error goes away once a later load succeeds` |
| Inbox "Refresh" on page 2 or later sent two requests, one for the page being left (stale closure) and one for page 1, and either could win | Refresh only resets the offset when it is not 0 (the effect then loads page 1) and reloads directly otherwise | `Refresh on a later page goes back to the first page with a single request`, `Refresh on the first page reloads it` |
| One effect reloaded the inbox when an outbox-only input changed, and `SettingsPage` re-read settings, branches and certificate status (overwriting unsaved edits) whenever the role changed | separate effects per loader; settings, branches and certificate status load once, pricing loads when the role is known and again if it changes | `a change of role does not reload the inbox`, `loads pricing when the role becomes administrator, without reloading settings, branches or certificates` |

Evidence: `eslint .` 0 warnings and 0 errors (5 warnings before), `tsc --noEmit` clean, `npm run build` passes, Admin vitest 288 passed (272 before, +16), the node
adapter contract test `tests/service-adapters.test.mjs` 10/10. All 15 mutations of the new code (guards removed, error not cleared, Refresh reverted, effects merged,
hook unmount/stability/supersede broken) are caught by the intended test. One mutation (an unstable `begin`) made the page tests loop forever; the harness now
runs those against the hook test only and kills its own process tree on a timeout.

Admin control wiring (device approve/reject/revoke/re-enroll, station assignment, maintenance, lock/unlock and the other remote commands, session
start/pause/resume/extend/end, transfer): a static cross-check of every URL and verb the Admin frontend can call against the controller routes found **0 mismatches in 186
resolved call sites** (7 call sites forward a variable path and are covered through their callers). This proves the wiring, not behaviour on real PCs; the credentialed
role-by-role run and the physical outcomes stay in the acceptance checklist.

### Completion pass, 2026-12-11: installer verification, dependency advisory, release provenance, integrated regression

The master list is `Documentation/GCMS-FINAL-COMPLETION-TRACKER.md` (every subtask, status, evidence and blocker). Summary of what changed in this pass:

- **Installer (R03.04).** `Install-ClientSuite.ps1` now applies failure actions on every install, clears delayed start, and after the service starts verifies automatic start, crash recovery (restart after 5, 10 and 30 s), the installed Agent and Lock Screen, and the device identity, rolling back on failure. It reports protection only from the Agent's own `--protection-state` JSON and says plainly that it does not verify the overlay on the interactive desktop. `InstallerService.ParseProtectionState` rejected nothing for a trailing newline (`$` instead of `\z`); fixed. Evidence: `Client/Tests/ClientInstallVerification.Tests.ps1` (55 checks, 12 mutations caught), `ProtectionStateReportTests` +1.
- **Dependency advisory (K04.04).** The API resolved transitive `Microsoft.Bcl.Cryptography` 10.0.2 (High, CVE-2026-128145) and `Directory.Build.props` hid NU1901-NU1904. Pinned `Microsoft.Bcl.Cryptography` and `System.Text.Json` 10.0.16 in `Backend/GamingCafe.Api.csproj`, removed the suppression. NuGet scan clean in 9 of 9 projects, `npm audit` 0 in 477. The self-contained release still embeds the .NET 10.0.15 runtime; install the 10.0.16 SDK on the build host before any wider use.
- **Release provenance (R04.05).** `Build-ProductionRelease.ps1` takes `-ReleaseLabel` (default folder `Release\GCMS-<label>-<timestamp>`), the unsigned status heading is now "UNSIGNED INTERNAL TESTING CANDIDATE", and `RELEASE-MANIFEST.json` records the source commit, working-tree fingerprint, tool and component versions, SHA-256, Authenticode status, Admin and database digests and the migration order. `Complete-Pc1Deployment.ps1` looked for the old heading to demand its acknowledgement phrase and would have gone quiet; it now matches both. Evidence: `Scripts/Tests/ReleaseManifest.Tests.ps1` (61 checks, 21 mutations caught).
- **Audit items.** AF06 (Overview games and bookings) is fixed by uncommitted edits to nine `Frontend/AdminDashboard/src` files that were already in the working tree, are not part of these commits and were not made in this pass (author unconfirmed); they are preserved and covered by `live.test.ts` and `OverviewWidgets.test.tsx`. AF04 (two TLS tests needing elevation) did not reproduce: 21 of 21 security tests passed without elevation, and no certificate was left in any store. Not implemented, recorded as gaps: server-side operational alerts (K05.02), a graphical kiosk activation workflow (R03.05).
- **Regression (one run, after all repairs).** Backend unit 285, Client 302, security 21, PostgreSQL integration 215 on a fresh scratch database, Admin vitest 292 (34 files), eslint 0 warnings, tsc clean, node adapter test 10, PowerShell script tests all passing.
- **Release build (written after the build; not covered by its working-tree digest).** `Build-ProductionRelease.ps1 -ReleaseLabel 1.0.1-rc1` produced `Release\GCMS-1.0.1-rc1-20261211-101631` (unsigned internal testing candidate, 941 files, all checksums and manifest digests verified independently), with `Client\Setup\GCMS-Client-Setup.exe` inside it. The first attempt failed after minutes of publishing: `ReleasePreflight.ps1` demanded exactly 18 migrations while the source compiles 24 (AF11). The list is now a function with all 24 and `Scripts/Tests/ReleaseMigrationList.Tests.ps1` (17 checks, 6 of 6 mutations caught) compares it with the `[Migration]` attributes. The package embeds the .NET 10.0.15 runtime; the 10.0.16 SDK is needed on the build host for the patched runtime. Physical acceptance is still PENDING.
- Documentation edited: `TWO_PC_ACCEPTANCE_CHECKLIST.md` (24 items, all PENDING), `TWO_PC_INSTALLATION_GUIDE.md`, `RELEASE_BUILD_REPORT.md`, `AgentLockScreenRecoveryVerification.md`, `AdminLanTlsVerification.md`.

## Next

- Stage 2: Agent / LockScreen / Admin communication.
- Stages 3–4: behaviour-preserving architecture cleanup (one-type-per-file splits, thin controllers, ProblemDetails
  middleware, health endpoints, frontend page splits, `AgentWorkerService` split).
# 2026-12-11: RC3 payload-integrity continuation

The release builder now scans published Client content before embedding and verifies every ZIP entry against the published file's SHA-256. Required components, unexpected/duplicate entries, missing entries and hash mismatches block the build. `Scripts/Tests/ClientPayloadIntegrity.Tests.ps1` passes for a valid fixture and rejects changed and added content. The Client release README points to the single Setup EXE and independently verified server certificate fingerprint.

Unsigned internal candidate: `Release/GCMS-1.0.1-rc3-20261211-141611`; installer `Client/Setup/GCMS-Client-Setup.exe`, 236,360,414 bytes, SHA-256 `4580F88C3BE46F60C5538D3D07A192E3305BBC4F709A6265C2283EE535A08D32`. ZIP-to-published check: 411 entries. Independent release checksums: 942 files, zero mismatches. Runtime 10.0.15; patched 10.0.16, signing, actual EXE payload extraction, certificate manager and physical acceptance are still pending. See the final completion tracker for the full task statuses.

## CERT05 continuation

Server certificate manager and development startup integration, site-specific public certificate and endpoint embedding, and internal signing key selection are implemented in source with focused automated checks. Explicit independent fingerprint verification and administrator authorization remain mandatory for Client trust; existing TLS bindings are not silently rotated. Certificate-store operations, real signatures, Client migration, HTTPS and physical acceptance remain pending. See the final completion tracker for release and test evidence.

