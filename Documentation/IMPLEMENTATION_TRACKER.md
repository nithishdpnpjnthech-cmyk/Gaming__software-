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

1. **M03 schema drift** — with `GCMS_M03_ADMIN_CONNECTION` set, 5 of the 23 M03 tests fail: stale migration list in
   `Migrations_AllApplied_InOrder`; `gaming_sessions.station_id` nullability; `CustomerWallet.Balance` precision;
   missing index `idx_session_transactions_status_created`; unconstrained foreign-key columns. Needs new migrations (Stage 4).
2. **Timing race in `SessionManagerHttpTests.SessionManager_EnforcesRoleRestrictions…`** — passes alone (3/3) and in most
   full runs, but failed in 2 loaded full runs. Every test class hosts its own `SessionTimerBackgroundService` against the
   same database, so another host can complete the test's expired session before the test calls `end` (409). Fix by
   isolating test hosts (Stage 3/4 test work).

## Next

- Stage 2: Agent / LockScreen / Admin communication.
- Stages 3–4: behaviour-preserving architecture cleanup (one-type-per-file splits, thin controllers, ProblemDetails
  middleware, health endpoints, new migrations for the M03 drift, frontend page splits, `AgentWorkerService` split).
