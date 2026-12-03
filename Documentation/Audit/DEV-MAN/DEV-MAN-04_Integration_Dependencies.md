# DEV-MAN-04 – Integration Dependency Report

| Field | Value |
|---|---|
| Task owner | Manjunath (per the audit master prompt) |
| Date | 2 December 2026 |
| Status | **Draft complete – awaiting Project Head review** |


> **Revision 2 – 3 December 2026.** Re-verified against `main` `d85a30d` merged with `feature/pricing-tax-rules` and `feature/dev-man-05-08-agent-network` (integration branch `integration/manjunath-dev-man-all`). The text below the revision box is the original review of `2b03d6d`; where it conflicts with this box, this box is current.
>
> Dependency changes since the original review:
> * **Vulnerabilities resolved on `main`:** `dotnet list package --vulnerable --include-transitive` reports no vulnerable packages in any of the 9 projects; `npm audit` reports 0 vulnerabilities (D-1, D-2 closed). The `NoWarn NU1901-NU1904` suppression is still present and should be removed so future advisories are visible.
> * SignalR client in the agent is now 10.0.15.
> * **Database:** EF migrations exist (2); script order for manual setup is now 01 → 02 → 03-roles → 04 → 05 → 06 → 07 → 08 → 09.
> * **Network:** documented port table added to the README (development 5268/7071, LAN 5022 HTTPS); the agent requires HTTPS and a trusted server certificate.
> * **New configuration (no defaults):** `billing.tax_percent`, `billing.tax_method`, optional `billing.tax_zero_rate_approved`, `billing.quote_validity_minutes`.

---

## 1. Dependency diagram

```mermaid
flowchart TB
  subgraph Build["Build machine"]
    SDK[".NET SDK 10.0.x<br/>+ Windows Desktop targeting pack"]
    NODE["Node.js + npm"]
    PS["Windows PowerShell 5.1"]
  end

  subgraph Code["Projects"]
    API["GamingCafe.Api (net10.0)"]
    SH["GamingCafe.Shared (net10.0)"]
    AG["GamingCafe.ClientAgent (net10.0-windows)"]
    LS["GamingCafe.LockScreen (net10.0-windows, WPF)"]
    SET["GamingCafe.AgentSetup (net10.0-windows, WPF)"]
    FE["GamingCafeAdmin (React 18 / Vite 6)"]
    T["Tests: Api · Security · Agent · Integration"]
  end

  subgraph Runtime["Runtime services"]
    PG[("PostgreSQL 17")]
    NET["LAN · TCP 5022 (HTTPS/WSS)"]
    WIN["Windows Service host · Session 0 · named pipe"]
  end

  API --> SH
  AG --> SH
  LS --> SH
  SET --> SH
  SET -. "embeds published exe" .-> AG
  T --> API
  T --> AG
  T --> SH
  FE -- "REST + SignalR" --> API
  API -- "Npgsql" --> PG
  AG -- "HTTPS + SignalR" --> NET --> API
  AG --> WIN
  LS --> WIN
  SDK --> API & AG & LS & SET & T
  NODE --> FE
  PS --> SET
```

## 2. Required software and SDKs

| Software | Version found / required | Used for |
|---|---|---|
| .NET SDK | 10.0.404 found (projects target `net10.0` / `net10.0-windows`) | All C# projects |
| Windows Desktop targeting pack | via .NET SDK on Windows | WPF projects; the full solution builds only on Windows |
| Node.js + npm | npm with Vite 6.4.6 resolved | Admin dashboard |
| PostgreSQL | 17.12 tested (any 14+ with `gen_random_uuid()` should work, not tested) | Database |
| psql client | 17 | Applying SQL scripts |
| Windows PowerShell | 5.1 | Deployment scripts |

## 3. NuGet packages

| Project | Package | Version |
|---|---|---|
| Api | Microsoft.AspNetCore.Authentication.JwtBearer | 10.0.0 |
| Api | Microsoft.AspNetCore.OpenApi | 10.0.0 (pulls **Microsoft.OpenApi 2.0.0 – High advisory**) |
| Api | Npgsql.EntityFrameworkCore.PostgreSQL | 10.0.0 |
| Api | Microsoft.EntityFrameworkCore.Design / InMemory | 10.0.0 |
| Api | BCrypt.Net-Next | 4.0.3 |
| Api | Serilog.AspNetCore 8.0.3, Serilog.Sinks.File 5.0.0, Serilog.Sinks.Console 5.0.1 | |
| Api (transitive) | System.Security.Cryptography.Pkcs | 9.0.0 (**High advisory**) |
| ClientAgent | Microsoft.Extensions.Hosting / Hosting.WindowsServices | **10.0.15** |
| ClientAgent | Microsoft.Extensions.Http | 10.0.0 |
| ClientAgent | Microsoft.AspNetCore.SignalR.Client | 10.0.0 (pulls **SignalR.Common 10.0.0 – High advisory**) |
| ClientAgent | System.Security.Cryptography.ProtectedData | 10.0.0 |
| ClientAgent | Serilog.Extensions.Hosting 8.0.0 + sinks 5.x | |
| Tests | xunit 2.9.3, xunit.runner.visualstudio 3.1.0, Microsoft.NET.Test.Sdk 17.14.0, FluentAssertions 7.0.0, Moq 4.20.72, Mvc.Testing 10.0.0, EFCore.InMemory 10.0.0, coverlet.collector 6.0.4 | |

Evidence: `evidence/08_nuget_vulnerable_packages.txt`.

## 4. npm packages (`frontend/GamingCafeAdmin/package.json`)

* **Runtime (19):** react 18.3, react-dom 18.3, react-router-dom 6.28, @microsoft/signalr 8.0, axios 1.7, @tanstack/react-query 5, zustand 5, recharts 2, zod 3, react-hook-form 7, @hookform/resolvers 3, @radix-ui (dialog, popover, tabs), framer-motion 11, react-day-picker 9, lucide-react, clsx, tailwind-merge.
* **Dev (8):** vite 6, @vitejs/plugin-react 4, typescript 5.7, tailwindcss 3.4, postcss, autoprefixer, @types/react, @types/react-dom.
* **npm audit:** 3 vulnerabilities – `react-router` (high), `react-router-dom` (moderate), `zod` (high). Fixes require major upgrades (react-router-dom 7, zod 4).
* `npm ci` holds back the `esbuild` postinstall script under npm's allow-scripts policy; the build still succeeds.

## 5. Project-to-project dependencies

| From | To | Kind |
|---|---|---|
| GamingCafe.Api | GamingCafe.Shared | ProjectReference (DTOs, SignalR contracts, constants) |
| GamingCafe.ClientAgent | GamingCafe.Shared | ProjectReference |
| GamingCafe.LockScreen | GamingCafe.Shared | ProjectReference |
| GamingCafe.AgentSetup | GamingCafe.Shared | ProjectReference |
| GamingCafe.AgentSetup | GamingCafe.ClientAgent | **Build-time payload**: needs the published single-file agent at `client/GamingCafeClientAgent/publish` or `-p:AgentPayloadPath=...` |
| Test projects | Api, ClientAgent, Shared | ProjectReference |
| Admin dashboard (`dist`) | GamingCafe.Api | Served from `Server/wwwroot` in a release package |

A change to `GamingCafe.Shared` affects the server and every gaming PC at once. Agents and server must be released together.

## 6. Database dependencies

* PostgreSQL with `pgcrypto`/`gen_random_uuid()` and network types `inet`, `macaddr`, `cidr` (used by `device_network_interfaces`, `device_status`).
* Script order: `01_schema.sql` → `02_seeds.sql` → `04_business_session_schema.sql` → `05_command_types_patch.sql`. Verified on an empty database.
* No EF migrations; EF model must stay in sync with the SQL by hand.
* Seed contains the default `admin` / `Admin@12345` account – must be changed after first login in any real installation.

## 7. API dependencies

* Dashboard → API: `/api/*` REST with `Authorization: Bearer`, SignalR `/hubs/agent?access_token=...`.
* Agent → API: `/api/devices/register`, `/api/auth/device/challenge`, `/api/auth/device/login`, then hub methods.
* API → Agent: hub client calls (commands, session state).

## 8. Client Agent dependencies

* Windows 10/11 x64, runs as `LocalSystem` Windows Service.
* DPAPI (machine scope) for the RSA private key; local certificate store.
* Named pipe `GamingCafe_IPC` between service and lock screen; interactive-session launcher for the WPF app.
* `agent_config.json` from `Deployment/Templates/agent_config.template.json`.
* Group-policy scripts (`Apply-GamingPCPolicy.ps1`, `Apply-LockScreenHardening.ps1`, `Set-UsbPeripheralPolicy.ps1`) change local security policy and require administrator approval on each PC.

## 9. Network and firewall dependencies

| Path | Port / protocol | Notes |
|---|---|---|
| Gaming PC → server | TCP 5022, HTTPS + WSS | `Configure-Firewall.ps1 -Port 5022 -RemoteAddress LocalSubnet` |
| Staff browser → server | TCP 5022 (production) | Dashboard served by the API |
| Server → PostgreSQL | TCP 5432 (default; this PC's service uses 5433) | Local or LAN |
| Developer | API 5268 (`launchSettings.json`), Vite 5173 | Development only |
| Server → gaming PC (WAKE) | UDP 7/9 broadcast | **Not implemented** |

## 10. Configuration and secrets

| Secret / setting | Required when | Configured in this repo? |
|---|---|---|
| `ConnectionStrings__DefaultConnection` | always with PostgreSQL | No (template only) |
| `Jwt__SecretKey` (≥ 32 bytes) | always with PostgreSQL | No (template only) |
| HTTPS certificate for Kestrel | Production | No |
| `AllowedCorsOrigins` (HTTPS) | Production with separate dashboard origin | No |
| `VITE_API_BASE_URL` | when dashboard is not served by the API | `.env.example` |
| Agent `ServerHost` / `ServerPort` | every gaming PC | template |

## 11. Build and deployment dependencies

* Build: `dotnet restore/build/test GamingCafe.slnx`; `npm ci && npm run build`.
* Release: `Deployment/Scripts/Publish-GamingCafe.ps1` (publishes Server, Agent, LockScreen, Setup, Admin, copies Scripts/Templates/Firewall/Database). Verified, exit 0.
* Install: `Install-Server.ps1`, `Install-ClientSuite.ps1`; start/stop: `Start-Server.ps1`, `Stop-Server.ps1`; removal: `Uninstall-ClientSuite.ps1`, `Remove-Firewall.ps1`, `Restore-GamingPCPolicy.ps1`.

## 12. Version conflicts and missing configuration

| # | Finding | Severity |
|---|---|---|
| D-1 | High NuGet advisories hidden by `NoWarn NU1901-NU1904` in `Directory.Build.props`: Microsoft.OpenApi 2.0.0, System.Security.Cryptography.Pkcs 9.0.0, Microsoft.AspNetCore.SignalR.Common 10.0.0. | High |
| D-2 | npm: react-router / react-router-dom and zod advisories (major upgrades needed). | High |
| D-3 | Mixed patch levels in the agent: Extensions.Hosting 10.0.15 vs Extensions.Http / SignalR.Client 10.0.0. | Low |
| D-4 | Serilog.AspNetCore 8.0.3 on .NET 10 (works; newer major available). | Low |
| D-5 | Ports: README says the API health check is on 5022, but `dotnet run` uses 5268 in development. Both are correct for their environment, but the README does not say which applies. | Medium |
| D-6 | No connection string, JWT key or certificate configured for any environment; README database commands assume port 5432 and user `postgres`. | Medium (expected, but blocks verification) |
| D-7 | Four legacy test folders (`Tests/GamingCafe.*Tests`) have their own `.csproj` but are not in the solution. | Low |
