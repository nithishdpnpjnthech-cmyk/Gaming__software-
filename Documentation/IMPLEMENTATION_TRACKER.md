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

1. ~~M03 schema drift (5 tests)~~ resolved in code, see "M03 drift: decisions" below. **Nothing has been applied to any real
   database**: `gamingcafe_gcms` is still at 18 applied migrations and now has 6 pending (the earlier 5 plus
   `20261210120000_ReferentialIntegrityFollowUp`).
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

## Next

- Stage 2: Agent / LockScreen / Admin communication.
- Stages 3–4: behaviour-preserving architecture cleanup (one-type-per-file splits, thin controllers, ProblemDetails
  middleware, health endpoints, frontend page splits, `AgentWorkerService` split).
