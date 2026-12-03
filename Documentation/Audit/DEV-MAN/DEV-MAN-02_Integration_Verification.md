# DEV-MAN-02 – Integration Verification

| Field | Value |
|---|---|
| Task owner | Manjunath (per the audit master prompt) |
| Verification date | 2 December 2026 |
| Environment | Windows 11 Pro, .NET SDK 10.0.404, Node.js + npm (Vite 6.4.6), PostgreSQL 17.12 |
| Database used | A **disposable local PostgreSQL 17 cluster** (port 5440, created only for this audit, outside the repository). The café's own PostgreSQL service (port 5433) was not touched; its password was not available. |
| Status | **Draft complete – awaiting Project Head review.** Items needing physical gaming PCs remain unverified. |

Raw command output is in `Documentation/Audit/DEV-MAN/evidence/`. Nothing below is marked verified without output in that folder.


> **Revision 2 – 3 December 2026.** Re-verified against `main` `d85a30d` merged with `feature/pricing-tax-rules` and `feature/dev-man-05-08-agent-network` (integration branch `integration/manjunath-dev-man-all`). The text below the revision box is the original review of `2b03d6d`; where it conflicts with this box, this box is current.
>
> Current results (all executed, Release build, PostgreSQL 17):
> * Automated tests **132 / 132** (Agent 25, API 79, Security 12, Integration 16), including a wire-level backend ↔ agent test (HTTP + SignalR) and pricing/billing PostgreSQL tests.
> * Device registration, client agent authentication, heartbeat submission and command acknowledgement are now **verified in-process** with the real agent components (not yet on a physical LAN PC).
> * Frontend build and frontend unit tests (4 / 4) pass. Release packaging (`Publish-GamingCafe.ps1`) passes.
> * Live API run: sign-in, dashboard live updates and 27 / 27 pricing/billing checks pass.
> * Still unverified: Windows Service install/start/recovery (needs elevation), TLS to a real server certificate, LAN and physical PC tests. Swagger UI still not provided (OpenAPI JSON only).

---

## 1. Results

| # | Integration | Result | Evidence |
|---|---|---|---|
| 1 | Backend build | ✅ Verified | `dotnet build GamingCafe.slnx` → 0 errors, 0 warnings (`07_clean_head_build_test.txt`). NuGet advisory warnings are suppressed, see §3. |
| 2 | Automated tests (all 4 projects) | ✅ Verified – **51 / 51 passed** with PostgreSQL | `02_dotnet_test_postgresql.txt`: Agent 11/11, Security 12/12, Api 21/21, Integration 7/7. |
| 3 | Backend → PostgreSQL | ✅ Verified | Schema scripts applied with `ON_ERROR_STOP=1`, 26 tables (`01_database_setup.txt`). `/api/health` → `"databaseConnected":true` (`03_api_probes_postgresql.txt`). |
| 4 | Database persistence | ✅ Verified | `POST /api/customers` → 201, row read back with `psql` from the `customers` table (`03_api_probes_postgresql.txt`). Integration test `PostgreSql_NetworkTypes_SessionLifecycle_InvoicePayment_And_TransactionRollback` passed. |
| 5 | API health | ✅ Verified | `GET /api/health` → 200 `Healthy`. |
| 6 | Swagger | ❌ Not available | `GET /swagger` → 404. Only `GET /openapi/v1.json` → 200, Development only. No Swagger UI package is referenced. |
| 7 | Authentication (staff) | ✅ Verified | Seeded `admin` login → 200 + JWT; wrong password → 401; `/api/auth/me` with token → 200. |
| 8 | Authorization | ✅ Verified | No token → 401 on `/api/devices`. Admin → 200 on users, roles, devices, dashboard, customers. Integration tests `Customers_AdminCanCreateSearchAndDeactivate_StaffCanOnlyRead` and `DeviceJwt_IsBlockedFromAdminSessionsController_With403Forbidden` passed. |
| 9 | Sign-in without PostgreSQL (in-memory dev mode) | ✅ Verified **with local fixes only** | `04_inmemory_signin.txt`: login + 5 protected calls → 200. On unmodified `2b03d6d` this fails (no users; then 401 `IDX10517` signature mismatch). See summary §3. |
| 10 | Frontend → backend | ✅ Verified (dev) | Browser sign-in, dashboard data calls 200, "Live updates: Connected" (earlier in this audit, in-memory API). |
| 11 | Frontend build | ✅ Verified | `npm ci` + `tsc && vite build` succeed (`05_frontend_install_audit_build.txt`). |
| 12 | Device registration | 🟡 Partly verified | Empty body → 400 validation. Registration/approval unit tests pass. No real agent registered. |
| 13 | Client Agent authentication | 🟡 Partly verified | Empty challenge → 401. RSA proof-of-possession covered by security tests; agent binary publishes (`06_release_packaging.txt`). No end-to-end run from a gaming PC. |
| 14 | Heartbeat submission | ❌ Not verified at runtime | `AgentHub.SendHeartbeat` exists and agent unit tests pass; needs a running agent on a LAN PC. |
| 15 | PC online/offline monitoring | ❌ Not verified at runtime | `DeviceTimeoutBackgroundService` starts (API log). No device to time out. |
| 16 | Remote commands | 🟡 Partly verified | Dispatch/ack API covered by tests. Not executed on a real PC. **WAKE cannot work** (no Wake-on-LAN sender, no agent handler). |
| 17 | Error handling | ✅ Verified (sample) | Pause on missing session → 404; empty discount → 400; customer with wrong body → 400 validation. |
| 18 | Logs | ✅ Present | Serilog console + `logs/server-.log` observed; API run log captured during probing. |
| 19 | Release packaging | ✅ Verified | `Deployment/Scripts/Publish-GamingCafe.ps1` exit 0; output folders Admin, Agent, Database, Firewall, LockScreen, Scripts, Server, Setup, Templates (`06_release_packaging.txt`). |

## 2. Commands used

```powershell
# Disposable PostgreSQL (audit-only, trust auth, local only)
& "C:\Program Files\PostgreSQL\17\bin\initdb.exe" -D <temp>\pgdata -U gcms_audit -A trust -E UTF8 --no-locale
& "C:\Program Files\PostgreSQL\17\bin\pg_ctl.exe" -D <temp>\pgdata -o "-p 5440 -c listen_addresses=localhost" start
psql -h localhost -p 5440 -U gcms_audit -d postgres -c "CREATE DATABASE gamingcafe_gcms;"
psql ... -v ON_ERROR_STOP=1 -f Database/Scripts/01_schema.sql
psql ... -v ON_ERROR_STOP=1 -f Database/Seeds/02_seeds.sql
psql ... -v ON_ERROR_STOP=1 -f Database/Scripts/04_business_session_schema.sql
psql ... -v ON_ERROR_STOP=1 -f Database/Scripts/05_command_types_patch.sql

# Tests against PostgreSQL
$env:ConnectionStrings__DefaultConnection = "Host=localhost;Port=5440;Database=gamingcafe_gcms;Username=gcms_audit"
$env:Jwt__SecretKey = "<any local 32+ byte test key>"
dotnet test GamingCafe.slnx

# API against PostgreSQL
$env:ASPNETCORE_ENVIRONMENT = "Development"
dotnet run --project backend/GamingCafeApi --no-launch-profile -- --urls http://localhost:5270
```

## 3. Problems found during verification

| ID | Problem | Owner area |
|---|---|---|
| I-01 | JWT signing/validation key mismatch when `Jwt:SecretKey` is unset (in-memory mode). **Fixed locally** (`Program.cs`). | Backend startup |
| I-02 | In-memory mode had no users, so nobody could sign in. **Fixed locally** (`Data/InMemoryDevSeeder.cs`). | Backend startup |
| I-04 | WAKE accepted by API but not implemented end-to-end. | Agent / backend command team |
| I-07 | `Directory.Build.props` hides NU1901–NU1904. `dotnet list package --vulnerable` shows **High** advisories: `Microsoft.OpenApi 2.0.0` (API, tests), `System.Security.Cryptography.Pkcs 9.0.0` (API), `Microsoft.AspNetCore.SignalR.Common 10.0.0` (agent, tests) (`08_nuget_vulnerable_packages.txt`). npm: `react-router`/`react-router-dom` (high/moderate) and `zod` (high); fixes need major upgrades. | Package owners |
| I-10 | No Swagger UI. | Backend |
| V-1 | `GamingCafe.AgentSetup` publish fails unless the agent is first published to `client/GamingCafeClientAgent/publish` or `-p:AgentPayloadPath` is given. This is by design and handled by `Publish-GamingCafe.ps1`; the README shows the correct order. | Build docs |

## 4. API surface exercised / available (from `/openapi/v1.json`)

Auth (`login`, `device/challenge`, `device/login`, `me`) · Users (list, create, status) · Roles · Permissions · Customers (list/search, create, update, sessions) · Devices (register, list, get, display-name) · Approvals (pending, approve, reject, revoke) · Status poll · Credentials · Commands (dispatch, list, ack) · Logs (agent, audit, security) · Settings (list, update) · Dashboard (summary, session-payments) · Health · Sessions (start, list, active, get, device active, pause, resume, extend, end, cancel, discount, rates, events, packages, calculate-price, extension requests create/pending/review). **50 operations in total.**

## 5. Still unverified (requires physical environment)

1. Agent install via setup wizard on a gaming PC.
2. Agent registration → approval → RSA login → SignalR connection.
3. Heartbeat every 5 s and offline detection after timeout.
4. LOCK/UNLOCK/RESTART/SHUTDOWN/SLEEP on a real PC; lock-screen IPC in the user session.
5. LAN firewall rules (`Configure-Firewall.ps1`, `Test-Connectivity.ps1`).
6. HTTPS production configuration with a real certificate.
