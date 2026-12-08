# GCMS test report — local baseline and targeted fix

Date: 2026-12-04; branch `Dev-kar`, HEAD `1c1c8c8`. Builds and tests below do not establish physical operation or database migration correctness.

| Check | Actual result |
| --- | --- |
| `dotnet build GamingCafe.slnx --no-restore -m:1` using local .NET 10.0.404 | Passed, 0 errors. Restore was not run. |
| `dotnet test Tests/BackendTests/GamingCafe.Api.Tests.csproj --no-build --no-restore -m:1` | 74 passed, 0 failed. |
| `dotnet test Tests/ClientTests/GamingCafe.Agent.Tests.csproj --no-build --no-restore -m:1` | 39 passed, 0 failed, including LockScreen tests. |
| `dotnet test Tests/SecurityTests/GamingCafe.SecurityTests.csproj --no-build --no-restore -m:1` | 12 passed, 0 failed. |
| `npm.cmd test -- --run` baseline | 42 passed, 0 failed. |
| `node --test tests/service-adapters.test.mjs` | 10 passed, 0 failed. |
| `npm.cmd test -- --run` after fixes | 44 passed, 0 failed, including backup and audit error-state tests. |
| PostgreSQL/API integration and migration tests | NOT TESTED: isolated connection not configured; test guard prohibits accidental use of application secrets. |
| Physical two-PC acceptance | NOT TESTED. |

Production builds report existing large-bundle and dependency annotation warnings. Full installer, packaging, race, authenticated LAN and physical regression coverage remain outstanding.

## Local continuation checks

After live-data containment and route/control changes: solution build passed with 0 warnings and 0 errors; backend 74/74, Agent/LockScreen 39/39, security 12/12, frontend 45/45, and Node adapters 10/10 passed. The frontend TypeScript check and production build passed, and the frontend build and tests were rerun after the floor amount adjustment. Vitest and Vite required execution outside the restricted sandbox because esbuild could not traverse parent directories. PostgreSQL, migrations, installer execution, browser acceptance and two-PC physical tests remain unexecuted. Rollup reports existing annotation and large-chunk warnings; VSTest reports a temporary-artifacts fallback.

## Isolated PostgreSQL continuation

A new disposable PostgreSQL 18 cluster was initialized in the workspace and bound only to `127.0.0.1:55439`; `SHOW data_directory` confirmed it was separate from the existing service. Five migrations were applied to `gcms_integration_test`, and a separate `gcms_branch_stage1_test_local` scratch database was used for migration tests. A synthetic administrator was seeded only in the test database. The complete integration suite passed **45/45**, including packaged fresh-install and upgrade cases, station and lifecycle tests, payment concurrency and authorization. Initial failures exposed stale migration expectations, a missing K01 fixture stage, obsolete HTTP expectations and a station-FK cleanup error; those fixtures were corrected and a separate unknown-device authorization test was added.

Chrome loaded the test application, signed in with the synthetic account, rendered the Members/customer and Staff/users pages, and rendered the floor controls. Customer save and off-screen floor-view actions were not successfully exercised. Real HTTPS, second-PC, LockScreen, hardware and installer acceptance remain pending. The separate cluster is not the operational database and its test data is disposable.

Final rerun after this continuation: solution build passed (0 warnings, 0 errors), backend 74/74, Agent/LockScreen 39/39, security 12/12, isolated PostgreSQL integration 45/45, frontend 45/45 and Node adapters 10/10. TypeScript and production frontend build passed with the previously reported Rollup warnings. The local frontend and backend test servers and isolated PostgreSQL cluster were stopped; the existing PostgreSQL service remained running.

## Layout integration checks

Four frontend regressions were added: server station ordering, revision payload and conflict propagation, editor station update and assignment conflict feedback. The existing PostgreSQL layout integration test exercises unique assignments, cross-layout moves, revision conflicts, authorization and reload from a new server instance. The isolated 45-test integration suite passed again. Browser automation was attempted but the browser-access host was unavailable and both native browser windows were minimized, so the new editor has not been browser-accepted. No physical two-PC testing was performed.

Final regression after these changes: solution build 0 errors and 0 warnings; backend 74/74, Agent/LockScreen 39/39, security 12/12, isolated PostgreSQL 45/45, frontend 49/49, Node adapters 10/10. TypeScript and Vite production build passed with the prior dependency annotation and large-chunk warnings. A first adapter run exposed excess presence-event invalidations; they were restricted to `LayoutChanged`, and the adapter suite passed on rerun.

## Complete functional implementation & regression run (2026-12-04)

After completing Phase A–E (layout resize handle + safe local import, live mock-data removal, 7 server-backed business modules with EF Core migration `20261203202951_BusinessModulesAndArenaActions`, Gaming Arena transfer/messaging/availability/booking actions, and Client Agent `PlayerMessage` IPC forwarding):

- `dotnet test .\GamingCafe.slnx -m:1` (with isolated PostgreSQL 18 at `127.0.0.1:55439`, `gcms_integration_test` / `gcms_branch_stage1_test_local`):
  - `GamingCafe.Api.Tests`: **79/79 passed** (includes `BusinessModulesTests`)
  - `GamingCafe.Agent.Tests`: **39/39 passed**
  - `GamingCafe.IntegrationTests`: **45/45 passed** (includes `PackagedMigrationTests` verifying all 6 migrations)
  - `GamingCafe.SecurityTests`: **12/12 passed**
- Frontend & security checks (`frontend/GamingCafeAdmin`):
  - `npm test -- --run` (Vitest): **56/56 passed** across 16 test files (includes `BusinessModules.test.tsx` and updated `ServerLayoutEditor.test.tsx`)
  - `node --test tests/service-adapters.test.mjs`: **10/10 passed**
  - `npm run build` (`tsc && vite build`): **Passed** (0 errors; existing Rollup chunk-size/annotation notices)
  - `npm audit`: **0 vulnerabilities**
  - `dotnet list .\GamingCafe.slnx package --vulnerable --include-transitive`: **0 vulnerabilities** across all 9 `.NET` projects
- Total automated tests passing: **241/241**.
- **Not verified:** Interactive Chrome browser acceptance (browser-access host unavailable) and physical two-PC LAN hardware acceptance (`LAN-01`–`LAN-09`).

## Release-candidate verification continuation

On the newly present working tree: .NET solution build passed (0 warnings/errors); backend 79/79, Agent/LockScreen 39/39, security 12/12, isolated PostgreSQL integration 45/45, frontend 56/56 and Node 10/10 passed. A separate fresh isolated database applied all six migrations. Authenticated GETs for eight business/layout endpoints returned 200 or an empty 204; a games create/search was verified in PostgreSQL. A cash POS/shift API scenario failed financial reconciliation (10.00 sale, expected cash 0.00). The new business service unit tests use EF InMemory; concurrency and PostgreSQL integration coverage for those modules remain insufficient. `npm audit --omit=dev` and NuGet vulnerability check reported no known vulnerabilities from their queried sources. Browser, physical PCs, real LAN TLS, upgrade preservation and rollback remain unverified.

## Approved isolated schema rehearsal

Backup archive listing and an actual isolated restore succeeded; the 26 source tables matched by whole-row hash before migration and matched in their original fields after migration. Six migrations applied to the clone. Backend startup on an unmigrated restored clone failed with pending-migration guidance; health and readiness returned 200 on the migrated clone. Synthetic admin authentication and read-only API calls for devices, customers, sessions, invoices, layouts and the seven business modules succeeded against isolated databases. Existing admin credentials, physical agent and active-session timer behavior were not tested. Tests: solution build 0 errors/warnings; backend 79, Agent/LockScreen 39, security 12, PostgreSQL integration 46, frontend 56, Node 10 passed. One initial integration attempt failed because reopened Npgsql connections omitted passwords; rerun with isolated PGPASSWORD passed 46/46. The new schema regression covers pending migrations, startup rejection, healthy schema and a missing station column despite migration history.

### Isolated migration role and background processing follow-up (2026-12-04)

A second isolated restoration reproduced the operational `postgres` creator's observed public-schema default grants for `gcms_app`. All six migrations succeeded as the isolated creator. The isolated application role had SELECT, INSERT, UPDATE and DELETE on each of 51 tables, USAGE and SELECT on each of seven sequences, and schema USAGE without CREATE. The backend running under that limited role returned HTTP 200 for health, readiness, devices, customers, sessions, invoices, layouts, expense categories, offers, POS products, bookings, games and tournaments; current cash drawer returned 204. No PostgreSQL 42703 appeared in captured logs. An EF multiple-collection query performance warning was observed.

In a separate synthetic test database, a synthetic overdue active session became COMPLETED with one SESSION_EXPIRED event, and a synthetic stale device produced one TIMEOUT event. This does not establish physical device delivery or LockScreen behavior. The operational database was not migrated. Its grant defaults must be rechecked before an approved upgrade, and cluster roles/ACLs need a protected privileged backup and recovery rehearsal. Temporary backend processes and the isolated cluster were stopped.
