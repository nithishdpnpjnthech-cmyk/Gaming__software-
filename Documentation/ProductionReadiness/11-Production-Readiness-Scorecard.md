# 11 — Production Readiness Scorecard

**Audit Date**: 2026-11-30  
**Target Standard**: Gaming Cafe Management System Revised Full-Scope Master Document v1.1  
**Rating Scale**: `READY` | `NEEDS IMPROVEMENT` | `NOT READY` | `NOT VERIFIED`

---

## 1. Domain Scorecard

| Domain | Rating | Evidence & Technical Reasoning |
| :--- | :---: | :--- |
| **Architecture** | `NEEDS IMPROVEMENT` | Clean 4-project layering (`Shared`, `Api`, `ClientAgent`, `AgentSetup`) with zero circular dependencies, SignalR hub, and PostgreSQL schema. However, Kiosk UI is misplaced inside `AgentSetup` and `Release/Server` has dual executables. |
| **Code Quality** | `NEEDS IMPROVEMENT` | Code is readable and structured, **but** contains empty `catch { }` blocks swallowing critical DB errors, stubbed telemetry (`HardwareMonitor`), hardcoded secrets/URLs, unused scaffolding folders, and `CustomerOverlayWindow` dead code. |
| **Security** | `NOT READY` | **5 CRITICAL findings**: (1) Device auth uses `HMACSHA256(public_thumbprint)` instead of asymmetric private-key signature; (2) `Device` JWT can call all admin `SessionsController` endpoints; (3) Hardcoded JWT secrets & DB password in config + pre-filled login UI; (4) Plaintext HTTP/WS in release; (5) Wide-open CORS + no rate limiting. |
| **Database Integrity** | `NOT READY` | Original 17 tables are intact and `04_business_session_schema.sql` constraints/triggers are well-designed, **but** `GamingCafeDbContext` maps `SessionTransaction` as a table while `04` creates it as a `VIEW` (guaranteed PostgreSQL crash), `01_schema.sql` rejects `'UNLOCK'` commands, and `Install-Server.ps1` omits `04_business_session_schema.sql`. |
| **Backend Reliability** | `NOT READY` | `DeviceCommandService` never pushes `"ReceiveCommand"` via SignalR; `GamingSessionService` never emits `SessionStarted`/`Paused`/`Resumed`/`Ended` via SignalR; no DB transactions around multi-step billing; double-refund bug on `CancelSessionAsync`; N+1 queries and 2s write amplification. |
| **Client Agent Reliability** | `NEEDS IMPROVEMENT` | Windows Service hosting, Serilog rotation, and `sc.exe failure` recovery exist, **but** `LockWorkStation()` fails in Session 0, `Unlock` is a no-op, there is no command replay cache, no HTTP fallback command poll, and `HardwareMonitor` reports fake GPU / process-only CPU. |
| **Kiosk Security** | `NOT READY` | **No interactive Kiosk LockScreen application exists.** `CustomerOverlayWindow.xaml` is unlaunched, lacks `NamedPipeClientStream`, has no watchdog, no offline grace period, and `Apply-GamingPCPolicy.ps1` fails with a syntax error before setting ACLs and doesn't block `cmd`/`powershell`/`taskmgr`. |
| **Frontend** | `NOT READY` | Dashboard, Devices, Approvals, Users, Roles, Logs work, **but** `SessionsPage` `Start Session` is disabled by `device.isOnline` bug, `SecurityPoliciesPage` is a 100% fake placeholder with a 404 endpoint, `LoginPage` pre-fills `Admin@12345`, `API_BASE` is hardcoded to `http://localhost:5022`, and Pricing/Packages/Customers/Invoices/Reports pages are missing. |
| **Testing** | `NOT READY` | 41/41 in-memory tests pass, **but** zero real PostgreSQL tests, zero `WebApplicationFactory` controller auth tests, zero SignalR E2E tests, zero frontend tests, zero load tests, and **0 of 19 Physical PC acceptance scenarios tested**. |
| **Deployment** | `NOT READY` | `Release/Server` has stale duplicate binaries + Roslyn `BuildHost` artifacts + plaintext `appsettings.json`; server has no Windows Service installer; no TLS certificate setup; `InstallerService` cannot upgrade a running agent without stopping the service first. |
| **Monitoring** | `NEEDS IMPROVEMENT` | Serilog daily file logging and `GET /api/health` exist, **but** server logs lack retention limits, `HealthController.ActiveConnections` is hardcoded to `1`, and Agent CPU/GPU/user metrics are inaccurate stubs. |
| **Backup & Disaster Recovery** | `NOT READY` | `Scripts/Database/Backup/` is empty. Zero `pg_dump` backup scripts, zero restore scripts, and zero tested recovery procedures exist. |
| **Documentation** | `NEEDS IMPROVEMENT` | Extensive architectural & Phase 21 documentation exists, **but** several prior reports (e.g., `Phase21-Physical-PC-Test-Execution-Record.md`, `Phase21-Implementation-Report.md`) overstate implemented features (claiming Kiosk lock screen, Task Manager blocking, and Watchdog exist when they do not). |

---

## 2. Overall Production-Readiness Conclusion

**VERDICT: `Not Ready`**

While the foundational architecture, 17-table infrastructure schema, Phase 21 invoice/payment design, and React UI shell provide a solid engineering starting point, **the system cannot be deployed to a live gaming cafe in its current state**. Blocking defects prevent core end-to-end functionality (PostgreSQL session creation crashes on `session_transactions` view, `UNLOCK` fails `CHECK` constraint, SignalR commands are never pushed, Kiosk lock screen does not exist, and `SessionsPage` Start button is disabled) alongside critical authentication and authorization vulnerabilities.
