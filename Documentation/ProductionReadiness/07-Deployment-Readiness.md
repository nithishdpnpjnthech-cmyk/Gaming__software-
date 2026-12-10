# 07 — Production Deployment Readiness Audit

**Audit Date**: 2026-11-30  
**Scope**: `Release/Server/`, `Release/Client/`, `Release/AdminDashboard/`, `Scripts/Deployment/`.

---

## 1. Server Deployment (`Release/Server/`)

| Requirement | Status | Evidence & Finding |
| :--- | :---: | :--- |
| **Self-Contained Binary** | `DEFECTIVE` | Contains **two** 117 MB executables: `GamingCafe.Api.exe` (referenced by `web.config`) and `GamingCafe.Server.exe` (referenced by `Start-Server.ps1` and `Configure-Firewall.ps1`). Both predate Phase 21 edits. |
| **Release Hygiene** | `NOT READY` | `Release/Server/` contains stray Roslyn build directories (`BuildHost-net472/`, `BuildHost-netcore/`) and `.pdb` symbol files. |
| **Production Configuration** | `DEFECTIVE` | `Release/Server/appsettings.json` is pre-populated with `Password=postgres` and placeholder `Jwt:SecretKey`. Because `appsettings.json` exists, `Install-Server.ps1` skips secret generation! |
| **Windows Service Installation** | `NOT IMPLEMENTED` | `Install-Server.ps1` does **not** install the API as a Windows Service (`sc.exe create`). `Start-Server.ps1` launches `GamingCafe.Server.exe` as an interactive user process that dies on logoff/reboot. |
| **TLS / HTTPS / WSS Setup** | `NOT IMPLEMENTED` | `Release/Server/appsettings.json` binds only `http://0.0.0.0:5022`. `Scripts/Deployment/Certificates/` is empty; no automated cert provisioning script exists. |
| **Firewall Rules** | `PARTIAL` | `Configure-Firewall.ps1` scopes inbound TCP 5022 to `Domain,Private` (and `LocalSubnet` in `Scripts/Deployment/Firewall/Configure-Firewall.ps1`). Still defaults to plaintext port 5022. |
| **Log Rotation** | `IMPLEMENTED` | `Program.cs` configures Serilog `RollingInterval.Day` to `logs/server-.log` (note: no `retainedFileCountLimit` configured on server, unlike Agent's 14-day limit). |
| **Health Endpoint** | `IMPLEMENTED` | `GET /api/health` checks PostgreSQL connectivity (`CanConnectAsync`). |

---

## 2. Database Deployment (`Scripts/Database/` & `Release/Server/Database/`)

| Requirement | Status | Evidence & Finding |
| :--- | :---: | :--- |
| **Production Migration Procedure** | `DEFECTIVE` | `Install-Server.ps1` only runs `01_schema.sql` and `02_seeds.sql` — it **omits `04_business_session_schema.sql`**. No automated migration runner or version tracking table (`__EFMigrationsHistory` or `schema_migrations`) exists. |
| **Backup Scripts** | `NOT IMPLEMENTED` | `Scripts/Database/Backup/` is **empty**. No `pg_dump` scheduled task or backup rotation script exists. |
| **Restore Procedure & Testing** | `NOT IMPLEMENTED` | No restore script or documented/tested recovery runbook exists. |
| **Database Permissions** | `NOT IMPLEMENTED` | Connects as superuser `postgres` (`Username=postgres`) instead of a least-privilege application role. |

---

## 3. Client Agent & Kiosk Deployment (`Release/Client/` & `Scripts/Deployment/Scripts/`)

| Requirement | Status | Evidence & Finding |
| :--- | :---: | :--- |
| **Installer Binary** | `PARTIAL` | `Release/Client/GamingCafeAgentSetup-x64.exe` (216.7 MB) exists and embeds `GamingCafe.ClientAgent.exe`. Needs rebuild after Phase 21 & security fixes. |
| **Service & Recovery Setup** | `IMPLEMENTED` | `InstallerService.cs` configures `GamingCafeClientAgent` (`start= auto`), `sc.exe failure` restart actions, and outbound firewall rule. |
| **Workstation Hardening Scripts** | `DEFECTIVE` | `Scripts/Deployment/Scripts/Apply-GamingPCPolicy.ps1` fails on line 23 (`Path.Combine` syntax error) and does not block `cmd.exe`/`powershell.exe`/`taskmgr.exe`. `Set-UsbPeripheralPolicy.ps1` (`USBSTOR Start=4`) is valid. |
| **Kiosk Deployment** | `NOT IMPLEMENTED` | No kiosk executable or auto-launch registration exists. |
| **Upgrade / Rollback Procedure** | `NOT IMPLEMENTED` | `InstallerService.InstallAndStartServiceAsync` overwrites `ServiceExePath` without stopping the running service first (`FileMode.Create` will fail with file-in-use lock while service is running!). |

---

## 4. Frontend Deployment (`Release/AdminDashboard/`)

| Requirement | Status | Evidence & Finding |
| :--- | :---: | :--- |
| **Production Build** | `DEFECTIVE` | `Release/AdminDashboard/assets/` contains 3 stale versions of bundled JS/CSS. Built with hardcoded `http://localhost:5022`. |
| **Hosting Instructions** | `PARTIAL` | `Release/AdminDashboard/README.md` exists, but static files are not served by Kestrel (`UseStaticFiles()` is not enabled in `Program.cs`) and require a separate web server or reverse proxy. |
