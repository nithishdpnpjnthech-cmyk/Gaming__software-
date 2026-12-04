# DEV-MAN-01 – Architecture Review

| Field | Value |
|---|---|
| Project | Gaming Café Management System (GCMS) |
| Task owner | Manjunath (per the audit master prompt) |
| Code reviewed | `main` at commit `2b03d6d` plus the two local sign-in fixes listed in `GCMS_Overall_Audit_Summary.md` §3 |
| Review date | 2 December 2026 |
| Status | **Draft complete – awaiting Project Head review** (not Done until approved) |

All facts below were read from the code. File paths are relative to the repository root.


> **Revision 2 – 3 December 2026.** Re-verified against `main` `d85a30d` merged with `feature/pricing-tax-rules` and `feature/dev-man-05-08-agent-network` (integration branch `integration/manjunath-dev-man-all`). The text below the revision box is the original review of `2b03d6d`; where it conflicts with this box, this box is current.
>
> Changes since the original review:
> * **EF Core migrations now exist:** `20261202120000_InitialPostgreSqlSchema` (embeds scripts 01, 03-roles, 04–08) and `20261203120000_PricingSnapshotAndQuotes` (script 09). Both verified with `MigrateAsync` on an empty database.
> * **API surface:** 18 controller classes, 68 paths / 72 operations. New: `/api/billing/invoices/*` (cash confirmation, payment failure, refund), `/api/reports/*` (summary, notifications, CSV export), `/api/pricing/rates|packages`, `/api/sessions/quotes`, `/api/settings/billing/validation`.
> * **Hosted services:** `DeviceTimeoutBackgroundService`, `SessionTimerBackgroundService`, `NotificationOutboxDispatcher` (transactional outbox for dashboard notifications).
> * **Bootstrap:** `FirstAdminProvisioner` (local CLI setup, no HTTP endpoint) for production; development in-memory mode seeds the admin from `InMemoryDevSeeder`.
> * **Pricing:** server-authoritative `PricingEngine` + `PricingCalculator` with persisted tax configuration and immutable session/quote snapshots.
> * Agent ↔ backend contracts verified end to end over HTTP + SignalR (see DEV-MAN-05 report).

---

## 1. Architecture diagram

```mermaid
flowchart LR
  subgraph Staff["Staff PC (browser)"]
    UI["Admin Dashboard<br/>React 18 + TS + Vite<br/>frontend/GamingCafeAdmin"]
  end

  subgraph Server["Café server (Windows)"]
    API["GamingCafe.Api<br/>ASP.NET Core .NET 10<br/>backend/GamingCafeApi"]
    HUB["SignalR AgentHub<br/>/hubs/agent"]
    BG["Hosted services<br/>DeviceTimeout · SessionTimer"]
    DB[("PostgreSQL<br/>26 tables<br/>Database/Scripts")]
    LOG[["Serilog<br/>console + logs/server-.log"]]
  end

  subgraph Gaming["Gaming PC (Windows)"]
    AGENT["GamingCafe.ClientAgent<br/>Windows Service, Session 0"]
    LOCK["GamingCafe.LockScreen<br/>WPF, user session"]
    SETUP["GamingCafe.AgentSetup<br/>WPF installer"]
  end

  SHARED["GamingCafe.Shared<br/>DTOs · SignalR contracts · constants<br/>client/GamingCafeClientShared"]

  UI -- "REST /api/* (JWT bearer)" --> API
  UI -- "SignalR /hubs/agent (JWT in query)" --> HUB
  API --- HUB
  API -- "EF Core 10 / Npgsql" --> DB
  BG --> DB
  API --> LOG
  AGENT -- "REST register · RSA challenge/login" --> API
  AGENT -- "SignalR heartbeat · command ack · logs" --> HUB
  HUB -- "ExecuteCommand / session updates" --> AGENT
  AGENT -- "Named pipe GamingCafe_IPC" --> LOCK
  SETUP -- "installs + configures" --> AGENT
  API -.references.-> SHARED
  AGENT -.references.-> SHARED
  LOCK -.references.-> SHARED
  SETUP -.references.-> SHARED
```

## 2. Repository structure

```text
backend/GamingCafeApi/        ASP.NET Core Web API (net10.0)
client/GamingCafeClientAgent/ Windows Worker Service (net10.0-windows)
client/GamingCafeLockScreen/  WPF lock screen (net10.0-windows)
client/GamingCafeAgentSetup/  WPF setup wizard (net10.0-windows)
client/GamingCafeClientShared/ Shared contracts (net10.0), also used by the API
frontend/GamingCafeAdmin/     React admin console (two entry points)
Database/Scripts, Database/Seeds  Versioned SQL schema, patch, rollback and seed
Deployment/                   Publish, install, firewall and policy scripts + templates
Documentation/                Guides and earlier phase reports
Tests/                        4 test projects in the solution + 4 legacy folders not in it
GamingCafe.slnx / .sln        Solution (5 app projects + 4 test projects)
```

## 3. Component responsibilities

### 3.1 Web API – `backend/GamingCafeApi`

| Layer | Files | Responsibility |
|---|---|---|
| Startup / DI | `Program.cs` | Production guards (HTTPS-only Kestrel, TLS 1.2/1.3, PostgreSQL `SSL Mode=VerifyFull`, ≥32-byte JWT key, HTTPS CORS), DB provider selection (Npgsql or InMemory), DI registration, JWT auth, SignalR limits, CORS, rate limiting, static dashboard hosting, OpenAPI (Development only). |
| Controllers (12 classes, 4 files) | `Controllers/AuthControllers.cs` (Auth, Users, Roles, Permissions), `DeviceControllers.cs` (Devices, Approvals, Status, Credentials, Commands, Logs, Settings, Dashboard, Health), `SessionsController.cs`, `customerController.cs` | 50 `/api/*` operations (full list in `DEV-MAN-02` §4). Role-based `[Authorize]` on every controller except login/health/device auth. |
| Services | `Services/Services.cs`, `Services/customerService.cs` | `AuthService` (BCrypt login, device RSA challenge-response), `DeviceService`, `DeviceCommandService`, `DashboardService`, `PricingEngine`, `GamingSessionService`, `CustomerService`. |
| Repositories | `Interfaces/IRepositories.cs`, `Repositories/Repositories.cs` | `IUserRepository`, `IDeviceRepository`, `ICommandRepository`, `ILogRepository`, `ISystemSettingsRepository`, `ISessionRepository` over EF Core. |
| Data | `Data/GamingCafeDbContext.cs`, `Models/Entities.cs` | 26 `DbSet`s mapped to snake_case PostgreSQL tables. `Data/InMemoryDevSeeder.cs` seeds roles, permissions and the admin user when running in-memory (local fix, see summary). |
| Real-time | `Hubs/AgentHub.cs` | Device-authenticated hub: `SendHeartbeat`, `AcknowledgeCommand`, `ForwardLogs`, `RequestSessionExtension`; pushes commands and session state to agents and live updates to staff. |
| Background | `BackgroundServices/DeviceTimeoutBackgroundService.cs`, `SessionTimerBackgroundService.cs` | Marks devices offline after missed heartbeats; drives session timers/expiry. |
| Auth | `Authentication/JwtTokenService.cs` | Issues user and device JWTs (HS256, issuer `GamingCafeServer`, audience `GamingCafeClients`). |
| Cross-cutting | `Middleware/ExceptionHandlingMiddleware.cs`, Serilog | Uniform error responses; console + rolling file logs (30 days). |

### 3.2 Database – `Database/`

* No EF Core migrations. The schema is created by SQL scripts, applied in this verified order: `01_schema.sql` → `Seeds/02_seeds.sql` → `04_business_session_schema.sql` → `05_command_types_patch.sql` (result: 26 tables; evidence `evidence/01_database_setup.txt`).
* `03_session_schema.sql` is an older Phase-12 variant of the session tables (`CREATE TABLE IF NOT EXISTS`); it is not part of the README order and is not needed.
* `04_business_session_schema_rollback.sql` reverts the business tables.

### 3.3 Admin frontend – `frontend/GamingCafeAdmin`

* `index.html` → `AdminDashboard/src` (current staff UI: overview, floor, sessions, members, billing, bookings, games, food, tournaments, reports, staff, settings, notifications).
* `operations.html` → `src/` (earlier operational screens: approvals, devices, commands, logs, customers).
* API access through Axios/fetch with the JWT stored client-side; live updates via `@microsoft/signalr`.
* Only **sessions**, **operations** (devices/commands/customers) and **overview/floor live status** call the backend. Billing, bookings, games, food, tournaments, reports, members tiers/wallet and notifications use browser-local or demo data (see DEV-MAN-03).
* Dev proxy: `vite.config.ts` forwards `/api` and `/hubs` to `http://localhost:5268`.

### 3.4 Client side – `client/`

| Project | Responsibility |
|---|---|
| `GamingCafeClientAgent` | Windows Service (`LocalSystem`, Session 0). `Security/DeviceIdentity.cs`: RSA-2048 self-signed certificate stored with DPAPI. `Communication/ApiClient.cs`: REST registration and challenge/login. `Agent/AgentWorkerService.cs`: SignalR connection, heartbeat loop, token refresh. `Commands/CommandExecutor.cs`: LOCK, UNLOCK, RESTART, SHUTDOWN, SLEEP, HIBERNATE, GET_STATUS, session commands. `LockScreen/*`: named-pipe server and interactive-session launcher. `Hardware/HardwareMonitor.cs`: telemetry. |
| `GamingCafeLockScreen` | WPF lock/HUD window with states LOCKED, ACTIVE, PAUSED, EXPIRED, driven over named-pipe IPC. |
| `GamingCafeAgentSetup` | WPF MVVM single-file installer that embeds the published agent. |
| `GamingCafeClientShared` | DTOs, SignalR interfaces (`IAgentHubServer`/client), `SystemConstants` (command types, pipe name). Referenced by the API too. |

## 4. Authentication and authorization

* **Staff:** `POST /api/auth/login` → BCrypt verify → JWT with `role` and `permission` claims. Policies: `RequireAdminRole` (SUPER_ADMIN, ADMIN), `RequireDeviceRole` (Device). Roles seeded: SUPER_ADMIN, ADMIN, STAFF; 15 permissions.
* **Devices:** register (PENDING) → admin approval → `device/challenge` (nonce) → `device/login` with an RSA signature verified against the stored certificate public key (`Services.cs:238-263`) → short-lived device JWT for the hub.
* **SignalR:** the JWT is read from the `access_token` query string only on `/hubs/agent`; request-start logging is filtered to avoid logging that token.
* Auth endpoints use the `AuthPolicy` fixed-window rate limiter (30 requests/minute per IP).

## 5. Configuration and environment variables

| Setting | Where | Notes |
|---|---|---|
| `ConnectionStrings__DefaultConnection` | API env / user-secrets | Required unless `UseInMemoryDatabase=true`. Production requires `SSL Mode=VerifyFull`. |
| `Jwt__SecretKey` | API env / user-secrets | Required with PostgreSQL. In-memory runs fall back to a test-only key. |
| `Jwt__Issuer`, `Jwt__Audience`, `UserTokenExpiryMinutes`, `DeviceTokenExpiryMinutes` | `Deployment/Templates/appsettings.template.json` | Defaults `GamingCafeServer` / `GamingCafeClients`, 480 / 60 min. |
| `UseInMemoryDatabase` | command line / env | Dev only; rejected in Production. |
| `AllowedCorsOrigins` | appsettings | HTTPS required in Production. |
| `Kestrel:Endpoints` | appsettings | Production must define HTTPS endpoints (template uses `{{SERVER_PORT}}`, 5022 in deployment docs). |
| `VITE_API_BASE_URL` | `frontend/GamingCafeAdmin/.env.local` | See `.env.example`. |
| Agent `ServerHost`, `ServerPort` (5022), `UseHttps`, `HeartbeatIntervalSeconds` (5) | `Deployment/Templates/agent_config.template.json` | Written by the setup wizard. |

## 6. Network communication and logging

* Ports: development API `5268` (`launchSettings.json`, Vite proxy); production/LAN API `5022` (agent template, `Configure-Firewall.ps1` examples); Vite dev `5173`; PostgreSQL default `5432` (this audit PC's service uses `5433`).
* SignalR: keep-alive 5 s, client timeout 15 s, max message 64 KB.
* Logs: API Serilog console + `logs/server-.log` (daily, 30 files). Agent Serilog file sinks. Database tables `audit_logs`, `security_events`, `agent_logs`, `device_connection_logs`, `device_command_logs`.

## 7. Architecture findings

| # | Finding | Impact |
|---|---|---|
| A-1 | Clean layering (Controller → Service → Repository) with DI; but `UsersController`, `RolesController`, `PermissionsController` and part of `DashboardController` use `GamingCafeDbContext` directly. | Minor inconsistency. |
| A-2 | `GamingCafe.Shared` lives under `client/` but is a backend dependency. | Cross-tier coupling; consider moving to `shared/`. |
| A-3 | Schema is SQL-script managed with no migration history table. | Upgrades rely on manual, ordered script runs (see checklist step 5). |
| A-4 | Two frontend entry points with overlapping features. | Users must know which UI to use. |
| A-5 | Many dashboard modules have no backend (see DEV-MAN-03). | Data in those modules is not persisted or shared. |
| A-6 | WAKE command is defined but has no sender or handler. | Remote power-on does not work (I-04). |
| A-7 | Older docs (`Documentation/Architecture.md`, Phase 21/22 reports) describe the pre-restructure layout. | Use this document as the current reference. |
