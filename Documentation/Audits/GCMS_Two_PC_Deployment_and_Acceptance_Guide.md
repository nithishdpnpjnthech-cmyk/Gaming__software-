# Two-PC acceptance — pending

Use the existing `Documentation/Project/TWO_PC_INSTALLATION_GUIDE.md` only after reviewing it for the actual release package and environment. Do not reinstall, deploy, regenerate certificates, re-enroll a device, or run power operations without explicit authorization.

On an isolated authorized environment, record the build version and sanitized timestamps. Verify server health and readiness over HTTPS with the actual LAN DNS name and a trusted certificate matching its SAN. Confirm PC 2's existing identity and approved status, authenticated connection, heartbeat, offline and reconnect behavior. Do not capture credentials or private keys.

With no customer session or unsaved work, separately record start, unlock, countdown, pause, resume, extension, customer request/review, billing, end, and lock. Record command ID, target, API state, Agent acknowledgement and actual physical result for each supported remote command. Restart, shutdown, sleep, hibernate, wake, revocation and a test payment require explicit approval and an isolated test device/data. Confirm identity and session recovery after any approved restart.

Mark each case PASS, FAIL or NOT TESTED with evidence. A dispatched event, process launch, heartbeat loss or wake packet is not proof of physical completion. Do not use production customer or payment records for tests.

PostgreSQL migration and integration tests require a separately provisioned disposable loopback database. The test guard requires `ConnectionStrings__DefaultConnection` and `GAMINGCAFE_TEST_TARGET_DATABASE`; branch/station migration tests also require `GCMS_BRANCH_STAGE1_TEST_CONNECTION` and enforce a scratch database name. Review `Tests/IntegrationTests/IntegrationTestDatabaseGuard.cs` and the individual tests before configuring those variables. Never point them at the operational database. A safe, validated database setup has not been performed in this environment.

For an already provisioned disposable loopback PostgreSQL instance, create two dedicated empty databases, e.g. `gcms_integration_test` and `gcms_branch_stage1_test_local`, using a dedicated test account with permission to create and drop schemas. These tests modify their target databases. In a PowerShell session, substitute the isolated instance's port, username and password below; do not use operational credentials or a production database:

```powershell
$env:ConnectionStrings__DefaultConnection = 'Host=127.0.0.1;Port=<test-port>;Database=gcms_integration_test;Username=<test-user>;Password=<test-password>'
$env:GAMINGCAFE_TEST_TARGET_DATABASE = 'gcms_integration_test'
$env:GCMS_BRANCH_STAGE1_TEST_CONNECTION = 'Host=127.0.0.1;Port=<test-port>;Database=gcms_branch_stage1_test_local;Username=<test-user>;Password=<test-password>'
dotnet test Tests/IntegrationTests/GamingCafe.IntegrationTests.csproj --no-build --no-restore -m:1
```

Run from the repository root only after checking the disposable targets. The migration tests create and remove scratch schemas and exercise upgrades; the general integration tests require their test schema to be initialized according to the test fixture. The commands and environment above have not been executed here.

## Isolated run performed locally

The subsequent run used a separately initialized cluster at `C:\Users\Roope\OneDrive\Desktop\Gamingcafe1\.gcms-isolated-pg`, loopback port `55439`, and the two database names shown above. `SHOW data_directory` verified the target before database creation. The isolated default database was migrated through K01 and seeded with a synthetic administrator; the integration suite passed 45/45. This local test cluster used loopback trust for disposable test data only and must never be used for production. Physical LAN connectivity, certificate trust, Windows service recovery and end-to-end LockScreen behavior remain to be tested using the steps above.

For layout acceptance, on an authorized test installation sign in as an administrator, create a server layout, create a station, assign an approved test PC, change its coordinates and reload the page. Repeat the read from a second admin browser and after logout/login. Verify the displayed ordering and test a stale-revision conflict from two editors. These steps remain pending; current floor rendering groups positions into rows and does not preserve exact spatial spacing. Review installer and rollback documentation before any separately authorized installation or deployment.

The current server floor renders coordinates and dimensions at a fixed scale rather than the earlier row projection. Add checks for drag-to-draft followed by save, drag resize handles, numeric resize, non-overlap rejection, refusal to delete an assigned station, and non-destructive local-layout import. Verify visual positions after refresh and on the second admin computer.

## Manual browser & two-PC checks for newly integrated modules (2026-12-04)

Because interactive browser automation was unavailable during this local run, execute the following manual browser & physical checks on an authorized two-PC environment before go-live:

1. **Cash Drawer (`/cash-drawer`)**: Open a shift with float, record an addition/withdrawal, confirm cash on a session invoice, close shift, verify expected cash vs. actual cash discrepancy, and confirm closed shifts reject further movements.
2. **Expenses (`/expenses`)**: Create an expense category, record an expense, filter by date range, reverse an expense with a reason, and confirm audit log entries.
3. **Offers (`/settings/offers`)**: Create percentage and fixed offers, toggle active state, apply an active offer to an unpaid `ISSUED` invoice, and confirm total never goes negative.
4. **Food & POS (`/food`)**: Create category/product with stock, place a POS order, verify stock decrement and `SALE` movement, cancel the order, and verify stock restoration and `REVERSAL` movement.
5. **Bookings (`/bookings`)**: Create a booking, verify overlapping time slots on the same station are rejected (`409`), confirm the booking, and convert it to an active gaming session.
6. **Games Library (`/games`) & Tournaments (`/tournaments`)**: Create/edit a game mapped to approved PCs, filter by search/category, create a tournament, register participants up to limit, and record final winner/results.
7. **Gaming Arena Actions (`/floor`)**: Transfer an active session from PC 1 to online/available PC 2 (verify PC 1 locks and PC 2 unlocks), send a player message to PC 2 (verify `DELIVERED` when online and `FAILED` when offline), and verify offline PCs cannot be manually marked available.

None of these browser or physical acceptance steps has been completed in this continuation.

## Release-candidate verification continuation

Do not install package `GamingCafe-Production-20261204-110110`: its server installation script has unresolved conflict markers and its client installation script requires a missing LockScreen DLL. The package includes `Server/GamingCafe.Api.exe`, `Server/GamingCafe.Migrations.exe`, `Server/wwwroot`, `Server/Scripts`, `Client/Agent/GamingCafe.ClientAgent.exe`, `Client/LockScreen/GamingCafe.LockScreen.exe`, `Client/Setup/GamingCafeAgentSetup-x64.exe`, and `Client/Scripts`. The bundled SHA256 manifest has 504 listed entries, all matching, with no unlisted files; its own SHA256 is `D78A0C8D789825197B7F9CD9F9A88AFC646733F844B1009E77A704BF1538B0D7`. Checksums do not establish functional correctness. After a corrected release, follow the package installation guide only after reviewing certificate reuse, explicit database backup and identity preservation; require only PC 1 server/admin and PC 2 client for initial testing. Transfer requires two clients. Do not deploy, regenerate certificates, or reinstall an existing client without explicit authorization.
