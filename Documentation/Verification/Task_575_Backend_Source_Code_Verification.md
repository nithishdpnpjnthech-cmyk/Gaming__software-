# Task 575 · Backend source code verification

## 1. Task and acceptance criteria

Verify the current Gaming Café Management System backend and completed modules against approved requirements. Record checks and blockers, provide a verification report for the task, and obtain Project Head review and reviewer approval before Done.

## 2. Executive summary

The standalone API builds in Release and 61 xUnit tests passed. The solution build and test commands failed because of unresolved Windows client source conflicts. The existing loopback API answered all 62 OpenAPI operations. The database liveness check passed, but readiness returned 503. Read-only PostgreSQL inspection confirmed missing schema objects required by the current application and a 90-second heartbeat timeout setting against the previously reported 15-second target. The configured LAN HTTPS URL refused the connection, and the Windows Agent service was stopped.

Of 14 module groups, 11 are **PARTIALLY VERIFIED** and 3 are **FAILED**. There are zero **VERIFIED**, **BLOCKED**, **NOT IMPLEMENTED** or **NOT APPLICABLE** module groups. Individual checks are blocked where the necessary environment or approval is unavailable.

## 3. Scope and safety

Reviewed the current working tree and local documentation, inspected the existing Development API and dashboard, queried PostgreSQL in read-only sessions, and executed builds and tests. A process-level in-memory database setting protected existing records during the solution test attempt. The PostgreSQL integration project did not reach execution. No migrations, database writes, TLS configuration changes, Agent commands, Lock Screen enforcement, source edits, staging, branch changes, commits or pushes were performed for Task 575.

## 4. Repository baseline

- Verification date: 2026-12-03, Asia/Kolkata.
- Branch: `Dev-kar`, two commits ahead of the local `origin/Dev-kar` reference.
- HEAD: `6a6d226fcfd49e8e4c7a60fed550c622a0e677d8` · Merge latest main into Dev-kar and resolve backend conflicts.
- `git status` showed staged, unstaged, untracked and ten unmerged paths. Results describe the working tree, including the pre-existing local AgentHub and frontend startup edits.
- `git diff --stat` reported 11 files changed, 617 insertions and 70 deletions. `git diff --check` failed on conflict markers.
- `dotnet --info` reported Windows build 26200, x64, SDK 10.0.404 and MSBuild 18.9.15. `dotnet ef --version` reported 10.0.0.

## 5. Technology and dependency versions

| Component | Observed version or implementation |
|---|---|
| Application hosting | Backend targets net10.0. Installed ASP.NET Core, .NET and Windows Desktop runtimes are 10.0.15. Kestrel and server-side SignalR come from ASP.NET Core. |
| Data | PostgreSQL 17.11, EF Core Design and InMemory 10.0.0, Npgsql EF provider 10.0.0. |
| Client | Windows Worker Service and WPF projects, shared DTOs and contracts, Windows setup wizard. Agent SignalR client 10.0.15. |
| Authentication and hosting security | JwtBearer 10.0.15, BCrypt.Net-Next 4.0.3, PKCS 9.0.21, Windows X.509 certificate store and TLS configuration. |
| API and logs | ASP.NET Core OpenAPI 10.0.15, Serilog.AspNetCore 8.0.3, console sink 5.0.1, file sink 5.0.0. |
| Tests | xUnit 2.9.3, VS runner 3.1.0, Microsoft.NET.Test.Sdk 17.14.0, FluentAssertions and ASP.NET Core test host where referenced. |

NuGet reported no known advisories from its configured sources for the backend direct and transitive dependency graph. This result covers only that graph and the feed response at verification time. The outdated check offered newer versions for all ten direct packages, including BCrypt 4.2.0 and newer Serilog and Microsoft major versions. Target-framework compatibility of the offered upgrades was outside the check. Solution restore emitted NU1900 for the Lock Screen project, so its vulnerability-feed check is incomplete.

## 6. Backend architecture and source inventory

| Area | Source |
|---|---|
| Solution and projects | `GamingCafe.sln` and `GamingCafe.slnx`. The checked .sln includes API, shared client contracts, Agent, WPF Lock Screen, setup wizard and four active test projects. Vite dashboard and device simulator are separate. |
| Composition, endpoints and settings | `backend/GamingCafeApi/Program.cs`, `appsettings.json`, `appsettings.Development.json`, `Properties/launchSettings.json`, environment variables, user secrets and the deployment appsettings template. Program configures DI, routing, CORS, rate limits, auth, OpenAPI, packaged dashboard and hub. |
| HTTP surfaces | `Controllers/{AuthControllers,DeviceControllers,SessionsController,BillingController,ReportsController,customerController}.cs`. Auth, users, roles, permissions, enrollment, approval, credentials, commands, logs, health, settings, dashboard, sessions, billing, reporting and customers. |
| Domain and persistence | `Services/{Services,BillingService,customerService,FirstAdminProvisioner}.cs`, `Repositories/Repositories.cs`, `Interfaces/IRepositories.cs`, `Models/Entities.cs`, `Models/DTOs`, `client/GamingCafeClientShared/DTOs`, `Data/GamingCafeDbContext.cs`, `Data/Migrations` and `Database/{Scripts,Seeds}`. |
| Authentication, errors and real time | `Authentication/JwtTokenService.cs`, `Middleware/ExceptionHandlingMiddleware.cs`, `Hosting/LanTls.cs`, `Hubs/{AgentHub,DeviceConnectionTracker}.cs`. |
| Background workers | `BackgroundServices/{DeviceTimeoutBackgroundService,SessionTimerBackgroundService,NotificationOutboxDispatcher,ServerStartup}.cs`. |
| Deployment | `Deployment/Scripts` contains install, publish, start, stop, TLS and Agent endpoint configuration, enrollment repair, migration, backup and restore scripts. `Deployment/Firewall` contains connectivity and firewall scripts. |
| Supporting clients | `frontend/GamingCafeAdmin`, `client/GamingCafeClientAgent`, `client/GamingCafeLockScreen`, `client/GamingCafeAgentSetup`, and `Tools/GamingCafe.DeviceSimulator`. |

## 7–8. Module status and requirements traceability

IDs below identify rows from Task 575 and do not imply approval of a separate baseline. Reviewed references include `Documentation/Project/TWO_PC_LAN_ACCEPTANCE_CHECKLIST.md`, `HEARTBEAT_AND_CONNECTION_TEST_REPORT.md`, `DATABASE_MIGRATION_VERIFICATION.md`, `Documentation/Phase21/Phase21-Master-Document-Compliance-Matrix.md`, `Documentation/Phase21/Phase21-Pending-Decisions.md` and `Documentation/ProductionReadiness/Functional-API-Matrix.md`. Earlier reports were used for context. Signed requirements and an approved role-permission matrix were unavailable.

| Requirement ID | Requirement | Source reference | Test performed | Expected result | Actual result | Status | Evidence |
|---|---|---|---|---|---|---|---|
| 575-01 | Kestrel, DI, startup, TLS, health, port and shutdown behavior | Program.cs:67, :150, :262, :332 and Hosting/LanTls.cs:56 | Build, HTTP, listener, TLS and certificate tests | Listening API, ready health, usable LAN TLS and stable workers | Loopback 200 and eight certificate-script checks passed. LAN TLS refused, readiness 503 and worker errors recur. Production startup, live key access, cross-PC access, port collision and shutdown remain untested. | FAILED | E1, E2, E4 |
| 575-02 | PostgreSQL connectivity, constraints, seed, migration and transaction compatibility | Data/GamingCafeDbContext.cs, Data/Migrations, Database/Scripts | Read-only metadata, readiness, isolated unit tests | Reachable database with required schema and recorded migration | Connected to gaming_cafe_db. Missing outbox and required device columns. Empty migration history. Relational transaction and seed completeness tests remain pending. | FAILED | E2, E3 |
| 575-03 | Login, JWT validity, roles, human/device separation | AuthControllers.cs:31–78, Program.cs:190–225, JwtTokenService.cs | Anonymous and malformed HTTP probes, isolated auth and security tests | Valid identity accepted, malformed or unauthorized callers rejected, approved role policy enforced | 400/401 observed and isolated auth/security tests passed. Live credentialed login, expiry across the real endpoint and 403 role checks pending approved identities and matrix. | PARTIALLY VERIFIED | E2, E4 |
| 575-04 | Enrollment, unique identity, approval, rejection, revoke and audit | DeviceControllers.cs:38–301, Services.cs:281 | Invalid registration body and isolated device tests | Invalid payload rejected, valid enrollment and transitions persisted atomically | 400 observed. In-memory approval, rejection and revocation tests passed. Relational concurrent registration, duplicate HTTP outcome and device authentication pending. | PARTIALLY VERIFIED | E2, E4 |
| 575-05 | Heartbeat persistence, duplicate protection, presence and timeout | AgentHub.cs:299 onward, DeviceTimeoutBackgroundService.cs:42, AgentConfig.cs:14, Database/Seeds/02_seeds.sql:60 | Configuration read, source and presence tests | Previously reported interval 5 s and timeout 15 s, validated heartbeat and transition | Agent default 5 s and SQL seed 15 s. Effective timeout is 90 s. Hub validates identity and sequence, saves telemetry and updates status. No streaming or measured timeout run. Target approval pending. | FAILED | E3, E4 |
| 575-06 | Authenticated SignalR, agent/admin events and reconnection | Program.cs:319, Hubs/AgentHub.cs, DeviceConnectionTracker.cs | Anonymous negotiation and lifecycle unit tests | 401 for anonymous, working authorized WSS and reconnect | 401 and tracker tests passed. Authenticated browser, simulator and actual Windows Agent sessions remain unverified. | PARTIALLY VERIFIED | E2, E4 |
| 575-07 | Commands, acknowledgement, failure, timeout, deduplication and audit | DeviceControllers.cs:375–443, Services.cs:594, AgentHub.cs, Agent CommandExecutor.cs:58–142 | Authorization probes, isolated security tests, source review | Authorized command created, delivered, executed and acknowledged with terminal status | Authorization gate and security tests passed. Lock/unlock and restart/shutdown/sleep/hibernate have Agent handlers. Actual execution, device acknowledgement, retry and expiry timing pending. | PARTIALLY VERIFIED | E2, E4 |
| 575-08 | Session lifecycle, pricing, billing and timer | SessionsController.cs, Services.cs:836 and :993, SessionTimerBackgroundService.cs | Anonymous gate, isolated pricing/lifecycle tests, log review | State transitions, expiry, pricing, history and payment consistency | Isolated lifecycle/pricing passed. Session worker produces recurring errors with live schema drift. Transaction and backend-backed UI workflow pending. | PARTIALLY VERIFIED | E2–E4 |
| 575-09 | Emergency maintenance audit and expiry | AgentHub.cs:200–229, AgentWorkerService.cs:653, 06_maintenance_access.sql, live.ts:69–85 | Schema metadata and source trace | Authorized, validated, idempotent sync and visible expiration | Audit columns and composite PK match the insert and SQL script. Hub limits batches, validates events and uses ON CONFLICT. Heartbeat expiry and dashboard rendering exist in source. Offline replay and event inserts remain untested. | PARTIALLY VERIFIED | E3, E4 |
| 575-10 | Logging, auditing, error handling and secret handling | Program.cs:83–89, ExceptionHandlingMiddleware.cs:30, DeviceControllers.cs:454–507 | Health/readiness response and sanitized log review | Generic errors, appropriate audit channels, no secrets exposed | Readiness returned generic NotReady. Files contain worker error diagnostics. Authenticated audit contents, error paths and complete log redaction remain unverified. | PARTIALLY VERIFIED | E2, E3 |
| 575-11 | Customer management and history | customerController.cs and customerService.cs | API gate, source and database table review | Authorized listing, mutation and session history | Four routes enumerated and anonymous requests rejected. Customer table present. Authenticated data flows pending. | PARTIALLY VERIFIED | E2, E3 |
| 575-12 | Invoices, cash confirmation, payment failures and refunds | BillingController.cs and BillingService.cs | Authorization probes and isolated billing tests | Correct invoice states and idempotent data changes | Billing tests and anonymous gates passed. Live cash, refund and concurrent-write cases pending isolated PostgreSQL. | PARTIALLY VERIFIED | E2, E4 |
| 575-13 | Reporting, dashboard and outbox | ReportsController.cs, DeviceControllers.cs:552, NotificationOutboxDispatcher.cs | Route probes, packaged dashboard fetch, PostgreSQL metadata and worker logs | Reports and notifications read from ready schema | Dashboard HTML returned 200 and API gated access. Outbox table absent and dispatcher errors recur. Authenticated reports, export and notifications remain pending. | PARTIALLY VERIFIED | E2, E3 |
| 575-14 | User administration, first administrator, roles, permissions and settings | AuthControllers.cs:91–210, FirstAdminProvisioner.cs, DeviceControllers.cs:511–548 | Source, isolated provisioner, role records and authorization probes | Controlled provisioning, correct permissions and allowed setting updates | Provisioner tests passed. Role rows and protected routes were observed. Approved permission matrix, real identities and authenticated write checks pending. | PARTIALLY VERIFIED | E2–E4 |

## 9. API verification

See [Task 575 API evidence](Task_575_API_Evidence.md) for 62 method/path operations with source, action purpose, role, OpenAPI inputs and actual HTTP status. Of those operations, 1 liveness endpoint was verified, 60 were partially verified and 1 readiness endpoint failed. The negotiation route, OpenAPI document itself, dashboard static files and fallback are outside the OpenAPI operation count.

Safe runtime responses observed were 200 for health/OpenAPI/dashboard, 400 for malformed JSON or invalid required poll parameters, 401 for anonymous or malformed bearer authentication, 404 for an unknown API route, and 503 for readiness. The 201, authenticated 403, business 404/409 and exception-to-500 outcomes were not exercised. Positive writes and credentialed access require an isolated test database and approved identities. Positive domain paths in passing xUnit tests use their isolated fixtures.

## 10. PostgreSQL verification

- Read-only catalog queries confirmed PostgreSQL 17.11 and `current_database() = gaming_cafe_db`. There were 28 public tables, 27 primary-key constraints, 31 foreign-key constraints, 13 unique constraints, 212 check constraints and 69 indexes.
- Compared 27 EF `ToTable` entries against the public catalog. `notification_outbox` was the only missing mapped table. The `devices` table also lacks all five readiness-probed fields: `is_maintenance`, `maintenance_reason`, `desired_kiosk_state`, `observed_kiosk_state` and `kiosk_state_updated_at_utc`. The EF migration-history table exists and has zero rows. `GetReadiness` checks for pending migrations before checking the schema.
- `maintenance_audit_events` has `device_id`, `event_id`, `event_type`, `occurred_at` and `payload` and primary key `(device_id, event_id)`. This matches the SQL migration and the hub insert's conflict target. Full type, FK, index and migration-upgrade verification remains pending against an isolated copy.
- `system_settings` reports a 90-second heartbeat timeout. Role records displayed Admin, Staff and Super Admin. The role attributes in source use `ADMIN`, `STAFF` and `SUPER_ADMIN`.
- Transaction scopes, failure handling and the outbox are reviewable in source. Rollback, concurrent writes, migrations and complete seed verification were not run against the local database.

## 11. Authentication and authorization

JwtBearer config validates signing key, issuer and audience and applies 30 seconds of clock skew. The JWT service issues separate human and device tokens with expirations. Device-side authentication uses a challenge and approved active certificate credential; the Agent hub also checks claims and stored credential state. The inspected login and authentication responses returned generic error contracts on malformed inputs. Positive live login was omitted because login paths can write audit records. Role-based behavior beyond the anonymous gate was assessed through source and isolated tests. Approval of the role-permission matrix remains open.

## 12. SignalR and live integration

- Existing Development API bound to loopback on port 5268. The packaged dashboard path and Vite on port 5173 each returned 200. Vite's API proxy returned 200 for health.
- The host reported IPv4 addresses 192.168.29.56, 192.168.57.1 and 192.168.248.1. The historical LAN URL `https://PJN2026017:5022/api/health` refused the connection. Live TLS trust, actual server private-key access, WSS and a second-machine connection remain blocked.
- Anonymous SignalR negotiation returned 401. No authenticated browser or simulated Agent was connected during this check. The local `GamingCafeAgent` service was stopped and health reported zero active tracked device connections. No physical/VM Agent connection, heartbeat or command succeeded in this verification.
- `AdminDashboard/src/services/cafe.ts:4–29` seeds local browser state without a token and overlays live API data with one. Local/demo state and packaged HTML availability are insufficient evidence of authenticated persistence.

## 13. Builds and automated tests

| Command or project | Result |
|---|---|
| `dotnet restore GamingCafe.sln` | First attempt failed on NuGet network access (NU1301). Retry with network access restored all nine projects, with NU1900 for Lock Screen vulnerability metadata. |
| `dotnet build backend/GamingCafeApi/GamingCafe.Api.csproj -c Release --no-restore` | Passed, zero warnings and zero errors. |
| `dotnet build GamingCafe.sln -c Release --no-restore -clp:ErrorsOnly` | Failed. Agent and Lock Screen conflict markers caused CS8300 and related parser errors. Errors-only output limits the solution warning inventory. |
| `dotnet test GamingCafe.sln -c Release --no-restore -clp:ErrorsOnly` | Overall exit 1. Test SDK emitted a VSTEST_ARTIFACTS_DIRECTORY fallback notice. Two runnable assemblies executed. |
| `Tests/BackendTests` | 49 discovered and executed, 49 passed, 0 failed, 0 skipped. |
| `Tests/SecurityTests` | 12 discovered and executed, 12 passed, 0 failed, 0 skipped. |
| `Tests/ClientTests`, `Tests/IntegrationTests` | Could not compile through conflicted Agent and Lock Screen sources and also contain their own conflict markers. Discovery and execution unavailable. |
| `Tests/GamingCafe.Agent.Tests`, `Tests/GamingCafe.Api.Tests`, `Tests/GamingCafe.IntegrationTests`, `Tests/GamingCafe.SecurityTests` | Individually attempted Release builds. All failed with missing legacy `src` project references (MSB9008) and unresolved namespaces (CS0234). Discovery and execution unavailable. |
| `Tests/Test-LanCertificate.Tests.ps1` | 8 assertions passed using synthetic inputs, covering hostname/IP, SAN, EKU, key flag, expiry and malformed SAN. |
| `git diff --check` | Failed on existing conflict markers. |

Total xUnit: **61 discovered in runnable projects, 61 executed, 61 passed, 0 failed, 0 skipped**. Six projects could not be discovered. Eight script assertions are counted separately. The historical 66 passing solution tests could not be reproduced on this checkout.

## 14. Confirmed defects

| ID | Module | Severity | Source and reproduction | Expected → Actual | Impact and recommended remediation | Owner | Status |
|---|---|---|---|---|---|---|---|
| 575-D01 | Database/readiness | High | `DeviceControllers.cs:620`, `GamingCafeDbContext.cs:834`. Request readiness and compare catalog to mapped schema. | Ready with complete schema → 503, no migration history entries, missing outbox and device fields. | Worker queries fail. Rehearse schema upgrade in a disposable database, then obtain approval for existing database changes. | Backend and Database | Open |
| 575-D02 | Current solution build | High | `AgentWorkerService.cs:52`, `LockScreenIpcServer.cs:143`, `DeviceIdentity.cs:31`, `CommandExecutor.cs:114`, `LockScreenIpcClient.cs:22`, `AgentTests.cs:12`, `PostgreSqlIntegrationTests.cs`, `Install-Server.ps1:11`. Run Release build and diff check. | Clean build and merge state → CS8300 and leftover markers. | Blocks client deployment and integration verification. Resolve conflicts with owners and rerun. | Agent and DevOps | Open |
| 575-D03 | Legacy test projects | Medium | `Tests/GamingCafe.*/*.csproj`. Build each project independently. | References resolve → MSB9008 and CS0234 for outdated paths. | Four suites unavailable. Repoint references or formally retire duplicate projects. | Backend, Agent and QA | Open |
| 575-D04 | Background operations | High | `NotificationOutboxDispatcher.cs:36`, `SessionTimerBackgroundService.cs:82`, `DeviceTimeoutBackgroundService.cs:108`. Inspect local logs alongside readiness and catalog output. | Stable worker loops → repeated SQLSTATE 42P01 and 42703 diagnostics with loop errors. | Notification, session and presence workers cannot be attested. Correct schema drift and repeat an observation window. | Backend and Database | Open |

The 90-second timeout is a confirmed configuration difference. Whether it is a defect against approved requirements depends on the owner confirming the 15-second target. The prior startup recorded a Windows data-protection key access error. Its impact under the actual service identity, full secret redaction, and certificate deployment remain unverified.

## 15–16. Pending functionality and blockers

- Project Head or product owner must supply the approved baseline for timeout, roles, cash handling and planned payment capabilities. Cash billing is implemented in source and unit tests. An external payment gateway was not established in the reviewed routes, and its requirement status remains undetermined.
- Database and QA need a disposable PostgreSQL database with the target schema to exercise enrollment concurrency, rollback, duplicate audit events, authenticated writes and integration flows. Live database migration needs approval.
- Agent and DevOps need a clean build, the intended server certificate and identity, a reachable LAN HTTPS deployment, and a physical or VMware Agent for WSS, telemetry, command and offline maintenance acceptance. LAN TLS tests should retain normal trust validation.
- QA needs approved disposable human/device identities for live authorization, browser and Agent integration checks. Graceful shutdown, port contention, successful live login, certificate private-key access and authenticated API outcome coverage remain open.

## 17. Evidence references

- **E1** · Baseline and technology commands in sections 4–5 plus standalone API Release build.
- **E2** · [API route observations](Task_575_API_Evidence.md). Loopback liveness returned `Healthy`, `databaseConnected=true`, `activeConnections=0`. Readiness returned HTTP 503 with `{"status":"NotReady"}`. LAN port 5022 refused TCP. Anonymous SignalR negotiation returned 401.
- **E3** · Read-only PostgreSQL observations in section 10. Sanitized diagnostics from the latest 1,500 lines inspected in `backend/GamingCafeApi/logs/server-20261203.log`: 34 matches for missing `desired_kiosk_state`, 18 for missing `notification_outbox`, and recurring timeout, session timer and outbox loop errors. Counts describe the inspected tail and are not a per-process total.
- **E4** · Build, xUnit, certificate script and diff-check results in section 13.

## 18. Acceptance criteria compliance

| Acceptance criterion | Evidence | Status |
|---|---|---|
| Existing backend source code reviewed | Sections 4–8 and endpoint inventory | VERIFIED |
| Completed modules verified against approved requirements | Requirements traceability matrix | PARTIALLY VERIFIED |
| Results and blockers documented | Sections 7–17 | VERIFIED |
| Code/PR or verification report attached | Report and API evidence files supplied locally | PARTIALLY VERIFIED · external task attachment not confirmed |
| Relevant checks completed | Section 13 and remaining isolated/live cases | PARTIALLY VERIFIED |
| Project Head review completed | No review record supplied | BLOCKED |
| Reviewer approval obtained before Done | No approval record supplied | BLOCKED |

## 19. Project Head review

Review pending. Record reviewer name, date, decision, evidence link, accepted exceptions and disposition of D01–D04 when an actual review is available. The review should confirm the requirements baseline and whether the timeout override is intentional.

## 20. Final task status

**Not Done.** Verification report and local evidence are available. Schema compatibility, merge conflicts, isolated and LAN acceptance checks, external attachment confirmation and reviewer approval remain open.
