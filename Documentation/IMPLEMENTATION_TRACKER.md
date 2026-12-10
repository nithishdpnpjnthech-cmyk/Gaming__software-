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
| root `A0x_*`, `GCMS_*`, `TASKS_*` reports, `migration_upgrade.sql` | `Documentation/Archive/` |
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

1. **M03 schema drift** (5 tests, need a privileged connection): see "M03 proposals" below. Nothing has been applied.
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
  are listed as SKIPPED by `Scripts/Tools/Summarize-TestResults.ps1`; M03 runs as a separate non-blocking step so the known drift
  stays visible). The workflow has not run on GitHub yet: it was only YAML-validated locally.
- Release builds from a fresh clone: `Build-ProductionRelease.ps1` and `Publish-GamingCafe.ps1` now run `npm ci` before the build,
  the published `wwwroot` is replaced by the fresh `Frontend/dist`, and the release script fails if `index.html` references a bundle
  that is not in the package. `Backend/wwwroot/index.html` is still tracked and references untracked bundles: a plain `dotnet run`
  on a fresh clone serves a broken page unless the dashboard is run through Vite (`npm run dev`) or a release is built.
  Proposal: untrack that file too (decision needed).

## M03 proposals (none applied; each needs the data check shown)

| # | Finding | Proposal | Data check before any change |
|---|---|---|---|
| 1 | `gaming_sessions.station_id`: model `Guid?`, database NOT NULL | **A (preferred, no DB change):** make the model property required to match the database. **B (only if station-less sessions are wanted):** additive migration `ALTER COLUMN station_id DROP NOT NULL`. | `SELECT count(*) FROM gaming_sessions WHERE station_id IS NULL` (live: 0, guaranteed by NOT NULL). For A also confirm every code path that creates a session sets a station. |
| 2 | `CustomerWallet.Balance` flagged: test rule says every money property is (10,2) | Wallet balances are (12,2) in both the model and the database, so there is no drift. Proposal: update the test rule to allow (12,2) for wallet properties. If (10,2) is really wanted, a retype is needed instead. | None for the test change. For a retype: `max(abs(balance)) < 1e8` and `max(scale) <= 2` on `customer_wallets` / `wallet_transactions` (empty on live today; tables arrive with the pending migrations). |
| 3 | Missing index `idx_session_transactions_status_created` on `session_payments(payment_status, created_at DESC)` | Additive migration `CREATE INDEX CONCURRENTLY IF NOT EXISTS ...` (non-transactional migration). | `EXPLAIN` of the payment-status listing on realistic row counts (live has 12 payments, so no measurable benefit today). Index build needs no data check. |
| 4 | 10 `uuid *_id` columns beyond the 3 allowed ones have no foreign key | Real references get a FK added as `NOT VALID` then `VALIDATE CONSTRAINT`: `session_invoice_finalizations.actor_user_id` and `session_final_invoices.finalized_by_user_id` -> `users`, `session_operations.caller_id` -> `users`, `tournaments.winner_participant_id` -> `tournament_participants`, `maintenance_audit_events.device_id` -> `devices`. Documented non-FK identifiers go on the test allow-list instead: `maintenance_audit_events.event_id`, `session_invoice_finalizations.correlation_id`, `staff_refresh_tokens.family_id`, `pos_stock_movements.reference_id` and `user_notifications.entity_id` (polymorphic). | Orphan count per FK, e.g. `SELECT count(*) FROM <table> t WHERE <col> IS NOT NULL AND NOT EXISTS (SELECT 1 FROM <parent> p WHERE p.id = t.<col>)`. Live today: `session_invoice_finalizations.actor_user_id` 5 rows, 0 orphans; `maintenance_audit_events`, `session_operations`, `tournaments` are empty; the others arrive with pending migrations. If any orphan exists: report counts and keys only and stop. |
| 5 | Stale expected-migration list in `Migrations_AllApplied_InOrder` | Update the expected list in the test (test-only). | None. |
| 6 | `pc_stations.x/y/width/height` are `numeric` without precision (not flagged by a test) | Optional additive retype to a declared precision. | `max(scale)` and `max(abs(value))` per column (table empty on live). |

## Next

- Stage 2: Agent / LockScreen / Admin communication.
- Stages 3–4: behaviour-preserving architecture cleanup (one-type-per-file splits, thin controllers, ProblemDetails
  middleware, health endpoints, new migrations for the M03 drift, frontend page splits, `AgentWorkerService` split).
