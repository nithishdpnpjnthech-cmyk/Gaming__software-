# 09 — Test Coverage & Verification Report

**Audit Date**: 2026-11-30  
**Scope**: All test projects under `Tests/`, frontend tests, database tests, and physical-PC verification status.

---

## 1. Executed Tests (Verified in Current Session)

All 4 .NET test projects were built and executed without skipping or relaxing assertions:

| Project | Total | Passed | Failed | Skipped | Test Environment |
| :--- | :---: | :---: | :---: | :---: | :--- |
| `Tests/GamingCafe.Api.Tests` | 21 | **21** | 0 | 0 | EF Core InMemoryDatabase (12 real tests + 1 empty `UnitTest1.Test1()` + 8 session/device/JWT tests = 21) |
| `Tests/GamingCafe.Agent.Tests` | 6 | **6** | 0 | 0 | In-process unit tests (5 `AgentTests` + 1 empty `UnitTest1.Test1()`) |
| `Tests/GamingCafe.SecurityTests` | 12 | **12** | 0 | 0 | In-process unit tests (7 `SecurityEnforcementTests` + 4 `HardeningAndAntiTamperSecurityTests` + 1 empty `UnitTest1.Test1()`) |
| `Tests/GamingCafe.IntegrationTests` | 2 | **2** | 0 | 0 | EF Core InMemoryDatabase (1 `IntegrationWorkflowTests` + 1 empty `UnitTest1.Test1()`) |
| **Total** | **41** | **41** | **0** | **0** | **100% In-Memory / Simulated** |

---

## 2. Test Quality & False-Confidence Assessment

1. **InMemoryDatabase Masked Critical PostgreSQL Failures**: Because every backend and integration test uses `UseInMemoryDatabase(...)`, the test suite **completely missed**:
   - `INSERT INTO session_transactions` failing on PostgreSQL because `04_business_session_schema.sql` defines `session_transactions` as a `VIEW`.
   - `INSERT INTO device_commands` with `'UNLOCK'` violating `01_schema.sql` `device_commands_command_type_check`.
   - PostgreSQL triggers (`trg_session_payments_immutability`), partial unique indexes (`uq_single_active_session_per_device`), `inet`/`macaddr`/`jsonb` type conversions, and composite FKs.
2. **No HTTP / Controller Integration Tests**: `IntegrationWorkflowTests.cs` instantiates C# service classes directly, **not** `WebApplicationFactory<Program>`. Therefore, `[Authorize]` attributes, routing, CORS, JSON serialization, and `SessionsController`'s missing role guard were never tested.
3. **Placeholder `UnitTest1.cs` Files**: Every test project contains an empty `[Fact] public void Test1() { }` inflating test counts by 4.
4. **BCL-Only Tests in `HardeningAndAntiTamperSecurityTests.cs`**: Tests `ProtectedData.Protect`, `RandomNumberGenerator.GetBytes`, and `Random.Shared.Next` directly rather than exercising actual Agent/API classes.

---

## 3. Missing & Pending Test Categories

| Test Category | Current Status | Risk | Priority Scenarios Needed |
| :--- | :---: | :---: | :--- |
| **Real PostgreSQL Integration Tests** | **MISSING** | `CRITICAL` | Test `01_schema.sql` + `04_business_session_schema.sql` + EF Core CRUD, trigger immutability, partial unique index (`23505`), and rollback. |
| **HTTP / AuthZ Controller Tests (`WebApplicationFactory`)** | **MISSING** | `CRITICAL` | Verify `Device` JWT receives `403 Forbidden` on `SessionsController`, `STAFF` cannot approve devices/change settings. |
| **SignalR End-to-End Tests** | **MISSING** | `HIGH` | Verify `ReceiveCommand`, `SessionStarted`, `SessionPaused`, `SessionExpired` reach connected SignalR clients. |
| **Named Pipe IPC Tests** | **MISSING** | `HIGH` | Verify `LockScreenIpcServer` multi-client / reconnect, message size cap, and client-server roundtrip. |
| **Frontend Unit / E2E Tests** | **MISSING** | `MEDIUM` | Vitest + React Testing Library / Playwright for login, start session, extension approval, role visibility. |
| **Load & Soak Tests** | **MISSING** | `MEDIUM` | 10 / 25 / 50 / 100 concurrent simulated SignalR agents over 24h. |
| **Physical-PC Acceptance Tests (19 Scenarios)** | **NOT TESTED** | `CRITICAL` | All 19 scenarios (`PHY-01` through `PHY-19`) in `Phase21-Physical-PC-Test-Execution-Record.md` remain **NOT TESTED** on physical hardware (EAC, BattlEye, Vanguard, Session 0 lock screen, LAN cable pull). |
