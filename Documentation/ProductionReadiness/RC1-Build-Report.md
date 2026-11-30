# GamingCafe-RC1 — Build & Packaging Report

**Release**: `GamingCafe-RC1` (Windows x64 Testing Release)  
**Release Location**: `C:\Users\Roope\OneDrive\Desktop\Gaming_cafe\Release\RC1`  
**Build Date**: `2026-11-30`  
**Git Commit**: `UNCOMMITTED (no git commits in workspace)`  
**Classification**: **TESTING RELEASE ONLY — NOT FOR CUSTOMER DEPLOYMENT**

---

## 1. Build & Publish Status

| Step | Command | Exit Code | Status | Notes |
| :--- | :--- | :---: | :---: | :--- |
| **Solution Release Build** | `dotnet build GamingCafe.slnx -c Release -m:1` | `1` | **PARTIAL / FAILED** | All 4 `src/` projects (`Shared`, `Api`, `ClientAgent`, `AgentSetup`) and 3 test projects succeeded (`0` errors). **`GamingCafe.Api.Tests` failed** (`CS0117`: `StartSessionRequestDto` missing `CustomerId` at `SessionPricingAndLifecycleTests.cs(511,13)`). Source kept unchanged per policy. |
| **Server Publish (`win-x64`)** | `dotnet publish src/GamingCafe.Api/GamingCafe.Api.csproj -c Release -r win-x64 --self-contained true` | `0` | **PASS** (Runtime `BLOCKED` on PostgreSQL) | Published to `Release/RC1/Server/`. Stripped dev `appsettings.json`, `.http`, and `.pdb`s; added `appsettings.template.json`. |
| **Client Agent Publish (`win-x64`)** | `dotnet publish src/GamingCafe.ClientAgent/GamingCafe.ClientAgent.csproj -c Release -r win-x64 --self-contained true -p:PublishSingleFile=true` | `0` | **PASS** | Published single-file `GamingCafe.ClientAgent.exe` (73.40 MB) to `Release/RC1/Client/Agent/`. |
| **Agent Setup Publish (`win-x64`)** | `dotnet publish src/GamingCafe.AgentSetup/GamingCafe.AgentSetup.csproj -c Release -r win-x64 --self-contained true -p:PublishSingleFile=true` | `0` | **PASS** | Published single-file `GamingCafeAgentSetup-x64.exe` (206.74 MB) to `Release/RC1/Client/Setup/`. |
| **Kiosk Publish** | N/A | N/A | **NOT AVAILABLE** | Independent `GamingCafe.Kiosk` project does not exist; documented in `Release/RC1/Kiosk/NOT-AVAILABLE.md`. |
| **Frontend Production Build** | `npm run build` (`tsc && vite build`) | `0` | **PASS** | Built `index.html`, `index-CWZPtfMn.css` (23.52 kB), `index-dda2ASQW.js` (374.03 kB) in 6.59s to `Release/RC1/AdminDashboard/dist/`. |
| **RC1 Integrity Verification** | `Release\RC1\Scripts\Verify-Release.ps1` | `0` | **PASS** | Confirmed all binaries, templates, DB scripts, zero `.pdb` files, and zero packaged secrets. |

---

## 2. Published Artifact Sizes

| Component | Path | Size |
| :--- | :--- | :---: |
| **Server** (self-contained runtime + `GamingCafe.Api.exe`) | `Release/RC1/Server/` | **114.86 MB** |
| **Client** (`GamingCafe.ClientAgent.exe` 73.40 MB + `GamingCafeAgentSetup-x64.exe` 206.74 MB) | `Release/RC1/Client/` | **280.14 MB** |
| **AdminDashboard** (`dist/`) | `Release/RC1/AdminDashboard/` | **0.38 MB** |
| **Database** (SQL scripts & seeds) | `Release/RC1/Database/` | **0.03 MB** |
| **Scripts** (7 PowerShell scripts) | `Release/RC1/Scripts/` | **0.01 MB** |
| **Documentation** (10 guides + `RELEASE-NOTES.md`) | `Release/RC1/Documentation/` | **0.01 MB** |
| **Kiosk** (`NOT-AVAILABLE.md`) | `Release/RC1/Kiosk/` | **0.00 MB** |

---

## 3. Automated Test Suite Results (`Release` Configuration)

| Test Project | Executed | Passed | Failed | Skipped | Exit Code | Notes |
| :--- | :---: | :---: | :---: | :---: | :---: | :--- |
| `Tests/GamingCafe.Agent.Tests` | Yes | 6 | 0 | 0 | `0` | In-process unit tests |
| `Tests/GamingCafe.SecurityTests` | Yes | 12 | 0 | 0 | `0` | In-process / BCL tests |
| `Tests/GamingCafe.IntegrationTests` | Yes | 2 | 0 | 0 | `0` | InMemoryDatabase only |
| `Tests/GamingCafe.Api.Tests` | No | — | — | — | `1` (Build) | Build failed (`CS0117` missing `CustomerId` on `StartSessionRequestDto`) |

*Physical-PC LAN Tests*: **NOT TESTED** (pending installation on physical hardware).

---

## 4. Required Prerequisites
- **Server**: Windows 10/11 64-bit or Server 2022, PostgreSQL 16/17/18, Administrator PowerShell (`.NET 10` runtime is self-contained).
- **Clients**: Windows 10/11 64-bit, Administrator PowerShell.
- **Dashboard Host**: Static HTTP server on the **Server PC** (`localhost` required in RC1 due to hardcoded `API_BASE`).

---

## 5. Known Runtime Blockers & Security Limitations (Must Be Acknowledged Before Testing)

1. **BLOCKED (PostgreSQL EF Core)**: `GamingCafeDbContext` fails on PostgreSQL with `InvalidOperationException` (`DeviceHeartbeat.SourceIp` `string` mapped to `inet`), and `GamingSessionService` attempts `INSERT` into `session_transactions` (`VIEW`).
2. **BLOCKED (`UNLOCK` Constraint & SignalR Push)**: `01_schema.sql` rejects `'UNLOCK'` in `device_commands`; `DeviceCommandService` and `GamingSessionService` do not push commands/session events over SignalR.
3. **NOT AVAILABLE (Kiosk)**: `GamingCafe.Kiosk` does not exist; `LockWorkStation()` fails from Session 0.
4. **DEFECTIVE (Frontend)**: `SessionsPage.tsx` `Start Session` button is disabled (`device.isOnline` missing from `GET /api/devices`); `SecurityPoliciesPage.tsx` is a placeholder; `API_BASE` is hardcoded to `http://localhost:5022`.
5. **CRITICAL SECURITY LIMITATIONS**: Device auth uses `HMACSHA256(public_thumbprint)` instead of asymmetric RSA signatures; `SessionsController` lacks role restrictions (`Device` JWT can call admin session endpoints); HTTP-only transport (`http://0.0.0.0:5022`); wide-open CORS; no rate limiting; pre-filled default credentials on `LoginPage.tsx`.

---

## 6. Testing Installation Instructions

1. Inspect `Release\RC1\Documentation\08-Known-Issues-And-Limitations.md`.
2. Run `.\Release\RC1\Scripts\Verify-Release.ps1`.
3. Manually initialize PostgreSQL using `01_schema.sql`, `02_seeds.sql`, and (if authorized) `04_business_session_schema.sql`.
4. Run elevated `.\Release\RC1\Scripts\Install-Server.ps1` -> `.\Release\RC1\Scripts\Start-Server.ps1`.
5. On test gaming PCs, run elevated `.\Release\RC1\Scripts\Install-Client.ps1 -ServerHost <SERVER_LAN_IP>` and verify with `.\Release\RC1\Scripts\Test-Connectivity.ps1`.
