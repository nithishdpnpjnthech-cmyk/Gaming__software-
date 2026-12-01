# Gaming Cafe Management System (GCMS)

A complete, enterprise-grade Gaming Cafe Management System built with .NET 10, React 18, TypeScript, PostgreSQL, WPF, and Windows Services.

---

## Key Highlights

- **Backend API (`GamingCafe.Api`)**: ASP.NET Core Web API (.NET 10) with Controller → Service → Repository pattern, Entity Framework Core, PostgreSQL Npgsql, Serilog, and SignalR.
- **Database Schema**: Authoritative 17-table infrastructure schema (`01_schema.sql`) plus business session, invoicing, payment, and event schema (`04_business_session_schema.sql`).
- **Zero-Trust Device Identity**: Dual identifier separation (`device_code` vs backend `devices.id`) with local RSA-2048 X.509 certificate challenge-response authentication and DPAPI-protected storage.
- **Client Agent (`GamingCafe.ClientAgent`)**: Windows Worker Service running in Session 0 (`LocalSystem`) with Named Pipe IPC (`GamingCafe_IPC`) and a Session 0 -> interactive user session launcher.
- **Lock Screen Companion (`GamingCafe.LockScreen`)**: Separate .NET 10 WPF desktop companion supporting `LOCKED`, `ACTIVE` (top-right HUD), `PAUSED`, and `EXPIRED` states.
- **Setup Wizard (`GamingCafe.AgentSetup`)**: WPF MVVM single-file installer.
- **Modern Admin Dashboard (`frontend/GamingCafeAdmin`)**: React 18 + TypeScript + Vite + Tailwind CSS dashboard with real-time station metrics, session management, approval workflows, remote power management, and audit logging.

---

## Repository Structure

```text
Gaming__software-/
  backend/GamingCafeApi/       ASP.NET Core Web API
  client/
    GamingCafeClientAgent/     Windows Service
    GamingCafeLockScreen/      WPF Lock Screen
    GamingCafeAgentSetup/      WPF Setup Wizard
    GamingCafeClientShared/    Shared DTOs and contracts
  frontend/GamingCafeAdmin/   React admin console
  Database/                   SQL schema, patches, and seeds
  Deployment/                 Publishing, installation, and firewall scripts
  Documentation/              Architecture and operations guides
  Tests/
    BackendTests/
    ClientTests/
    IntegrationTests/
    SecurityTests/
  GamingCafe.sln
  GamingCafe.slnx
```

---

## Quick Start

Use the .NET 10 SDK, PostgreSQL, and Node.js with npm. The full solution includes WPF projects and builds on Windows with the Windows Desktop targeting pack supplied by the .NET SDK. If this workspace has a local SDK, use `\.\.dotnet\dotnet.exe` in place of `dotnet`.

### 1. Database Setup
```bash
psql -U postgres -d postgres -c "CREATE DATABASE gamingcafe_gcms;"
psql -U postgres -d gamingcafe_gcms -f Database/Scripts/01_schema.sql
psql -U postgres -d gamingcafe_gcms -f Database/Seeds/02_seeds.sql
psql -U postgres -d gamingcafe_gcms -f Database/Scripts/04_business_session_schema.sql
```

### 2. Backend Build & Tests
```powershell
dotnet restore .\GamingCafe.slnx
dotnet build .\GamingCafe.slnx
dotnet test .\GamingCafe.slnx --no-build
```

The teammate dashboard opens at the site root. Backend Operations is available at `/operations.html`. See [Frontend integration](Documentation/Frontend-Integration.md) for routes, API coverage, and browser-only modules.

### 3. Frontend Build
```powershell
cd frontend\GamingCafeAdmin
npm ci
npm run build
```

### 4. Configuration
Use `.env.example` as a reference for the backend PostgreSQL and JWT settings. Set those values in the API process environment or use `dotnet user-secrets`. For the dashboard API URL, copy `frontend/GamingCafeAdmin/.env.example` to `frontend/GamingCafeAdmin/.env.local`. See `Deployment/README.md` for server and client deployment scripts.

Start the API with `dotnet run --project backend/GamingCafeApi` and the dashboard with `npm run dev` from `frontend/GamingCafeAdmin`. Use the dashboard URL printed by Vite and check `http://localhost:5022/api/health` when using the default API port.

### Publish the Windows setup wizard

Run these commands from the repository root. The wizard embeds the published client agent.

```powershell
dotnet publish client/GamingCafeClientAgent -c Release -r win-x64 --self-contained true -p:PublishSingleFile=true -p:IncludeNativeLibrariesForSelfExtract=true -o client/GamingCafeClientAgent/publish
dotnet publish client/GamingCafeAgentSetup -c Release -r win-x64
```
