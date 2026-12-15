# Gaming Cafe Management System (GCMS)

A gaming cafe management system built with .NET 10, React 18, TypeScript, PostgreSQL, WPF, and Windows Services. Production readiness is not yet established; see `Documentation/Audit/DEVELOPMENT_ROADMAP.md` for outstanding implementation and verification.

Session pricing requires an active hourly rate and an owner-confirmed `billing.tax_percent` system setting. A super administrator can set a value between 0 and 100 in Settings; prices are treated as tax-inclusive. Missing or invalid configuration blocks quotes. Confirm the applicable tax rule before deployment; no rate is assumed. Extension approval creates an unpaid invoice. Cash must be explicitly confirmed in Billing after it is received.

The Agent stores its backend device ID and server authority in its DPAPI-protected identity. Existing configuration IDs are migrated on startup. A changed server authority or conflicting ID is rejected and requires an administrator-managed identity migration or re-enrollment; do not delete `identity.bin` as a routine configuration reset. LAN certificate and physical workstation acceptance are still required before deployment.

The heartbeat contract now requires the current SignalR connection ID and a positive sequence number, and returns a structured acknowledgement. Deploy the updated API and Agent together: earlier Agents and simulators without this protocol will have heartbeats rejected. Sequences are scoped to a SignalR connection and reset safely on a new connection. The Agent keeps a DPAPI-protected command journal under ProgramData; if execution is interrupted, the outcome is reported as unknown rather than automatically rerunning the command. Keep this journal during upgrades and investigate interrupted commands before taking action.

---

## Key Highlights

- **Backend API (`GamingCafe.Api`)**: ASP.NET Core Web API (.NET 10) with Controller → Service → Repository pattern, Entity Framework Core, PostgreSQL Npgsql, Serilog, and SignalR.
- **Database Schema**: Authoritative 17-table infrastructure schema (`01_schema.sql`) plus business session, invoicing, payment, and event schema (`04_business_session_schema.sql`).
- **Zero-Trust Device Identity**: Dual identifier separation (`device_code` vs backend `devices.id`) with local RSA-2048 X.509 certificate challenge-response authentication and DPAPI-protected storage.
- **Client Agent (`GamingCafe.ClientAgent`)**: Windows Worker Service running in Session 0 (`LocalSystem`) with Named Pipe IPC (`GamingCafe_IPC`) and a Session 0 -> interactive user session launcher.
- **Lock Screen Companion (`GamingCafe.LockScreen`)**: Separate .NET 10 WPF desktop companion supporting `LOCKED`, `ACTIVE` (top-right HUD), `PAUSED`, and `EXPIRED` states.
- **Setup Wizard (`GamingCafe.AgentSetup`)**: WPF MVVM single-file installer.
- **Modern Admin Dashboard (`Frontend`)**: React 18 + TypeScript + Vite + Tailwind CSS dashboard with real-time station metrics, session management, approval workflows, remote power management, and audit logging.

---

## Repository Structure

```text
Gaming__software-/
  Backend/                    ASP.NET Core Web API (project files directly in this folder)
    Tests/                    BackendTests, IntegrationTests, SecurityTests
  Frontend/                   React admin console (Vite + TypeScript)
  Client/
    Agent/                    Windows Service (GamingCafeClientAgent)
    LockScreen/               WPF Lock Screen
    Setup/                    WPF Setup Wizard
    Shared/                   Shared DTOs and contracts
    Tests/                    Agent / LockScreen / installer tests
  Release/                    Release output (empty in git; filled by the build scripts)
  Documentation/              Architecture and operations guides (old reports in Archive/)
  Scripts/
    Database/                 SQL schema, patches, and seeds
    Deployment/               Publishing, installation, and firewall scripts
    Tools/                    Developer and operations tools
    Tests/                    PowerShell script tests
  GamingCafe.slnx             Solution
```

---

## Quick Start

Use the .NET 10 SDK, PostgreSQL, and Node.js with npm. The full solution includes WPF projects and builds on Windows with the Windows Desktop targeting pack supplied by the .NET SDK. If this workspace has a local SDK, use `\.\.dotnet\dotnet.exe` in place of `dotnet`.

### 1. Database Setup
```bash
psql -U postgres -d postgres -c "CREATE DATABASE gamingcafe_gcms;"
psql -U postgres -d gamingcafe_gcms -f Scripts/Database/Scripts/01_schema.sql
psql -U postgres -d gamingcafe_gcms -f Scripts/Database/Seeds/02_seeds.sql
psql -U postgres -d gamingcafe_gcms -f Scripts/Database/Scripts/04_business_session_schema.sql
psql -U postgres -d gamingcafe_gcms -f Scripts/Database/Scripts/05_command_types_patch.sql
psql -U postgres -d gamingcafe_gcms -f Scripts/Database/Scripts/06_remove_tax_default.sql
psql -U postgres -d gamingcafe_gcms -f Scripts/Database/Scripts/07_invoice_tax_snapshot.sql
psql -U postgres -d gamingcafe_gcms -f Scripts/Database/Scripts/08_notification_outbox_and_maintenance.sql
```

Apply scripts `06` through `08` before running the updated API against an existing database. Run them as the table owner or a database administrator. Scripts `06` and `07` preserve existing invoice data, and earlier invoices have no recorded tax-rate snapshot. Script `08` adds the notification outbox and device maintenance and kiosk state fields. The cash workflow supports explicit confirmation of the full remaining amount only. Refunds and payment failures are not complete.

### 2. Backend Build & Tests
```powershell
dotnet restore .\GamingCafe.slnx
dotnet build .\GamingCafe.slnx
dotnet test .\GamingCafe.slnx --no-build
```

The Gaming Floor dashboard at the site root is the single staff entry; all operational pages are in its sidebar. Old `/operations.html#/…` links redirect into it. See [Frontend integration](Documentation/Frontend-Integration.md) for routes, API coverage, and browser-only modules.

### 3. Frontend Build
```powershell
cd Frontend
npm ci
npm run build
```

### 4. Configuration
Use `.env.example` as a reference for the backend PostgreSQL and JWT settings. Set those values in the API process environment or use `dotnet user-secrets`. For the dashboard API URL, copy `Frontend/.env.example` to `Frontend/.env.local`. See `Scripts/Deployment/README.md` for server and client deployment scripts.

Start the API with `dotnet run --project Backend` and the dashboard with `npm run dev` from `Frontend`. In development the API listens on `http://localhost:5268` (check `http://localhost:5268/api/health`); the Vite dev server on `http://localhost:5173` proxies `/api` and `/hubs` to it.

#### Network ports and URLs

| Environment | API / SignalR | Configured in |
|---|---|---|
| Development (`dotnet run`, `http` profile) | `http://localhost:5268`, hub `/hubs/agent` | `Backend/Properties/launchSettings.json`, Vite proxy (`VITE_DEV_PROXY_TARGET`) |
| Development with HTTPS (`dotnet run --launch-profile https`) | `https://localhost:7071` | `launchSettings.json` |
| Production / café LAN | `https://<server LAN IP>:5022` (HTTPS only) | `Install-Server.ps1 -ServerPort`, `Scripts/Deployment/Templates/appsettings.template.json`, firewall rule from `Configure-Firewall.ps1 -Port 5022` |
| Client Agent | `https://<ServerHost>:<ServerPort>` and `/hubs/agent` | `C:ProgramDataGamingCafeagent_config.json` (written by the setup wizard; default port 5022) |

The Client Agent only connects over HTTPS and validates the server certificate, so it cannot use the development HTTP port 5268. To test an agent against a development API, run the API with the `https` profile on a machine whose certificate the agent PC trusts, and set `ServerPort` to 7071. The agent must run as the `GamingCafeClientAgent` Windows Service (LocalSystem) or from an elevated prompt, because its identity store in `C:ProgramDataGamingCafe` is restricted to SYSTEM and Administrators.

### Publish the Windows setup wizard

Run these commands from the repository root. The wizard embeds the published client agent.

```powershell
dotnet publish Client/Agent -c Release -r win-x64 --self-contained true -p:PublishSingleFile=true -p:IncludeNativeLibrariesForSelfExtract=true -o Client/Agent/publish
dotnet publish Client/Setup -c Release -r win-x64
```
