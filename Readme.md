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
- **Modern Admin Dashboard (`frontend/gamingcafe-admin`)**: React 18 + TypeScript + Vite + Tailwind CSS dashboard with real-time station metrics, session management, approval workflows, remote power management, and audit logging.

---

## Repository Structure

```text
Gaming__software-/
│
├── src/
│   ├── GamingCafe.Api/             # ASP.NET Core Web API (.NET 10)
│   ├── GamingCafe.ClientAgent/     # Windows Worker Background Service
│   ├── GamingCafe.LockScreen/      # WPF Interactive Lock Screen Companion
│   ├── GamingCafe.AgentSetup/      # WPF MVVM Installer
│   └── GamingCafe.Shared/          # Contracts, DTOs, Enums, Constants
│
├── frontend/
│   └── gamingcafe-admin/           # React 18 + Vite + Tailwind CSS Admin Dashboard
│       ├── src/
│       ├── public/
│       ├── package.json
│       ├── package-lock.json
│       └── vite.config.ts
│
├── Database/
│   ├── Scripts/                    # SQL schema & migration scripts
│   └── Seeds/                      # Initial roles, permissions, admin & settings seeds
│
├── Deployment/
│   ├── Firewall/                   # Windows Firewall configuration & connectivity scripts
│   ├── Scripts/                    # Server, Client Suite, and kiosk hardening scripts
│   └── Templates/                  # Safe appsettings & agent_config templates
│
├── Tests/
│   ├── GamingCafe.Api.Tests/       # Controller/Service/Auth unit tests
│   ├── GamingCafe.Agent.Tests/     # Agent, IPC, and LockScreen unit tests
│   ├── GamingCafe.SecurityTests/   # Zero-Trust challenge & hardening tests
│   └── GamingCafe.IntegrationTests/# End-to-end PostgreSQL integration tests
│
├── Documentation/                  # Architecture, Phase reports, API & deployment guides
├── GamingCafe.slnx / GamingCafe.sln
├── Directory.Build.props
├── nuget.config
├── .env.example
├── .gitignore
└── Readme.md
```

---

## Quick Start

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

### 3. Frontend Build
```powershell
cd frontend\gamingcafe-admin
npm install
npm run build
```

### 4. Configuration
Copy `.env.example` (or configure `dotnet user-secrets`) for backend PostgreSQL and JWT settings, and `frontend/gamingcafe-admin/.env.example` for the dashboard API URL. See `Deployment/README.md` for server and client deployment scripts.
