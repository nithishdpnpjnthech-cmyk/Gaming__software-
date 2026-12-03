# Blockers and Bugs Register

## 1. Repository & Build Blockers
- **BLK-REPO-01 (Medium):** Duplicate/leftover directories (`src/`, `Tests/GamingCafe.*`, `Tools/GamingCafe.DeviceSimulator/`, `.local/`, `frontend/package-lock.json`) coexist on disk alongside tracked `backend/`, `client/`, `Tests/*Tests/`.
- **BLK-REPO-02 (High):** `backend/GamingCafeApi/logs/server-20261201.log` is **tracked in Git** despite `*.log` in `.gitignore` (already staged/committed earlier).

## 2. Backend Blockers
- **BLK-BE-01 (High):** No HTTP endpoints exist for **Billing/Invoices/Payments/Refunds** (`session_invoices`, `session_payments` exist in DB/Services only).
- **BLK-BE-02 (Medium):** No **Device Maintenance Mode** column or API (`DevicesController` cannot mark PCs under maintenance or block sessions on maintenance PCs).
- **BLK-BE-03 (Medium):** `AgentHub.SendHeartbeat` has no monotonic sequence validation or `HeartbeatAckDto` return payload (`backend/GamingCafeApi/Hubs/AgentHub.cs`).
- **BLK-BE-04 (Low):** `Food & Beverage`, `Bookings`, `Games Library`, `Tournaments`, `Reports`, and `Notifications` have zero backend controllers or DB tables.

## 3. Frontend Blockers
- **BLK-FE-01 (High):** `frontend/GamingCafeAdmin/shared-ui/` (`operations.html`) uses mocked `demo.ts` and client-side Zustand `signIn(name, role)` without backend JWT or API calls.
- **BLK-FE-02 (Medium):** `vite.config.ts` proxies `/api` and `/hubs` to `http://localhost:5268`, whereas `backend/GamingCafeApi/appsettings.json` listens on `5022`.
- **BLK-FE-03 (Medium):** `SessionsPage.tsx` polls every 4s instead of listening to SignalR `ExtensionRequestReceived`, and hardcodes `60 INR/hr` in client-side price preview.
- **BLK-FE-04 (Medium):** Zero automated frontend unit or E2E tests exist (`package.json` has no test script).

## 4. Client Agent & Lock Screen Blockers
- **BLK-CA-01 (High):** `client/GamingCafeClientAgent/Agent/AgentWorkerService.cs` uses an `async void` handler on `_ipcServer.OnExtensionRequested` (unhandled exception can crash the Windows Service).
- **BLK-CA-02 (Medium):** `client/GamingCafeClientAgent/Communication/ApiClient.cs` swallows all HTTP errors and exceptions (`return null`) without logging status codes.
- **BLK-CA-03 (Medium):** `_activeSessionId` is stored only in memory in `AgentWorkerService.cs` (lost on service restart mid-session), and `BackendDeviceId` is stored in plaintext `agent_config.json`.
- **BLK-CA-04 (Low):** `client/GamingCafeClientAgent/Hardware/HardwareMonitor.cs` reports hardcoded `GpuName = "Gaming GPU Display Adapter"`, `GpuUsagePercent = 0.0`, `ActiveWindowsUser = Environment.UserName` (`SYSTEM` in Session 0), and process-only CPU.
- **BLK-LS-01 (Critical / R2 Blocker):** `GamingCafe.LockScreen` and `InteractiveSessionLauncher` (Session 0 -> Session 1 WTS launch) have **zero physical/VMware Windows 11 or anti-cheat compatibility test evidence**.

## 5. Security & Dependency Blockers
- **BLK-SEC-01 (High):** `client/GamingCafeClientAgent/GamingCafe.ClientAgent.csproj` references `Microsoft.AspNetCore.SignalR.Client` `10.0.0`, pulling vulnerable `Microsoft.AspNetCore.SignalR.Common` `10.0.0` (`GHSA-334f-vvp4-7g6p`).
- **BLK-SEC-02 (High):** `backend/GamingCafeApi` pulls transitive vulnerable `Microsoft.OpenApi 2.0.0` (`GHSA-v5pm-xwqc-g5wc`) and `System.Security.Cryptography.Pkcs 9.0.0` (`GHSA-846f-f764-76mx`, `GHSA-2fmv-rv2c-59x7`).
- **BLK-SEC-03 (High):** `frontend/GamingCafeAdmin` `npm audit` reports 1 High (`zod <4.6.6`, `GHSA-mrhx-c7xc-m3w5`) and 2 Moderate (`react-router`) advisories.
- **BLK-DEP-01 (Critical / R4 Blocker):** Production LAN HTTPS/TLS certificates and PostgreSQL `SslMode=VerifyFull` (`Program.cs` lines 31–43, 68–79) have not been provisioned or tested on a real LAN.
