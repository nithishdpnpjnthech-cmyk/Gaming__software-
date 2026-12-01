# 12 — Prioritized Remediation Plan

**Audit Date**: 2026-11-30  
**Goal**: Ordered engineering roadmap to move GCMS from `Not Ready` -> `Controlled Pilot (10 PCs)` -> `Production Ready`.

---

## Phase A — P0 Blockers (Must Fix Before Any Live / Pilot Testing)

### A1. Fix Critical Security Vulnerabilities
1. **Fix `SessionsController` Privilege Escalation**: Add `[Authorize(Roles = "SUPER_ADMIN,ADMIN,STAFF")]` (and `SUPER_ADMIN,ADMIN` on `cancel`/`discount`/`review`) to `backend/GamingCafeApi/Controllers/SessionsController.cs`.
2. **Replace Broken Device Thumbprint HMAC with True Asymmetric X.509 Signatures**: Persist RSA private key in DPAPI / Windows CNG (`DeviceIdentityManager.cs`), store public key in `device_credentials`, sign challenge with `RSA.SignData`, verify with `RSA.VerifyData` in `AuthService.VerifyChallengeSignature`.
3. **Remove Hardcoded Secrets & Default Credentials**:
   - Fail startup if `Jwt:SecretKey` is missing or matches dev placeholders.
   - Delete `Release/Server/appsettings.json` so `Install-Server.ps1` generates a fresh secret from `appsettings.template.json`.
   - Remove pre-filled `admin / Admin@12345` from `frontend/GamingCafeAdmin/src/pages/LoginPage.tsx`.
4. **Enforce HTTPS/WSS & Restrict CORS + Add Rate Limiting**:
   - Configure Kestrel HTTPS endpoint (e.g., 8443) with internal LAN CA certificate; set `UseHttps = true` in Agent/Setup; restrict CORS `WithOrigins(...)`; add `AddRateLimiter` on `/api/auth/*` and `/api/devices/register`.
5. **Validate Device Ownership in `AgentHub.RequestSessionExtension`**: Verify `session.DeviceId == authenticatedDeviceId`.

### A2. Fix PostgreSQL Runtime Crashes & Database Alignment
1. **Resolve `session_transactions` View vs Insert Crash**: Remove `_sessionRepo.AddTransactionAsync(...)` calls from `GamingSessionService` (since `session_payments` is now the authoritative table and `session_transactions` is a SQL `VIEW`), and map `SessionTransaction` with `.ToView("session_transactions").HasNoKey()` in `GamingCafeDbContext.cs` for read-only legacy queries.
2. **Fix `device_commands` `'UNLOCK'` Constraint**: Either map session unlock via SignalR `SessionStarted` notification (removing `UNLOCK` inserts into `device_commands`) OR migrate `01_schema.sql` / an alter script if authorized. (Using SignalR `SessionStarted`/`SessionResumed` avoids touching `01_schema.sql`!).
3. **Wrap Multi-Step Billing in DB Transactions & Fix Double-Refund**: Wrap `StartSessionAsync`, `ExtendSessionAsync`, `CancelSessionAsync`, `ReviewExtensionRequestAsync` in `BeginTransactionAsync()`; add `if (session.SessionStatus == SessionStatuses.Cancelled) throw ...` in `CancelSessionAsync`; validate `ApplyDiscountAsync` bounds.
4. **Update `Install-Server.ps1`**: Execute `04_business_session_schema.sql` automatically after `01_schema.sql` and `02_seeds.sql` (do NOT run legacy `03_session_schema.sql`).

### A3. Fix Broken SignalR Command & Session Push Pipeline
1. Inject `IHubContext<AgentHub>` into `DeviceCommandService` and push `"ReceiveCommand"` to `Clients.Group($"device_{deviceId}")`.
2. Inject `IHubContext<AgentHub>` into `GamingSessionService` and `SessionTimerBackgroundService` to emit `SessionCreated`, `SessionStarted`, `SessionPaused`, `SessionResumed`, `SessionExpired`, and `SessionEnded`.
3. Push pending commands and active session state in `AgentHub.OnConnectedAsync` when a device reconnects.

### A4. Build & Integrate the Interactive Kiosk Lock Screen (`GamingCafe.Kiosk`)
1. Extract `CustomerOverlayWindow` out of `GamingCafe.AgentSetup` into a dedicated lightweight WPF app `src/GamingCafe.Kiosk`.
2. Implement `NamedPipeClientStream` connecting to `GamingCafe_IPC`, enforcing fullscreen topmost lock state on `LOCK` / `SessionExpired` / `SessionEnded`, and unlocking/showing slim timer HUD on `UNLOCK` / `SessionStarted`.
3. Add a watchdog in `ClientAgent` (or scheduled task/launcher) to respawn `GamingCafe.Kiosk.exe` in the interactive user session if terminated.
4. Fix `Apply-GamingPCPolicy.ps1` line 23 (`Join-Path $env:ProgramData "GamingCafe"`) and add `DisableTaskMgr`, `DisableRegistryTools`, and standard-user shell/CMD/PowerShell AppLocker/SRP restrictions.

---

## Phase B — P1 High-Priority Fixes (Required for Controlled Pilot -> Production)

1. **Fix `SessionsPage.tsx` & Remove Fake UI**:
   - Compute `isOnline` from `device.status?.lastSeenAt` (or return `isOnline` from `GET /api/devices`) so `Start Session` works.
   - Add Cancel/Refund button, Invoice view, and 1-second local countdown tick.
   - Fix `SecurityPoliciesPage.tsx` (remove hardcoded fake compliance text and broken `/logs/security` call, or replace with real policy telemetry).
   - Fix `DashboardLayout.tsx` (show actual `user.roles` and actual SignalR state; filter nav links by permission).
   - Replace hardcoded `API_BASE = 'http://localhost:5022'` with environment/relative configuration.
2. **Clean Up `Release/` & Deployment Tooling**:
   - Remove duplicate `GamingCafe.Server.exe` / `GamingCafe.Api.exe` mismatch, purge `BuildHost-*` and `.pdb` files, clean old Vite bundles in `Release/AdminDashboard/assets/`, add Windows Service installation for the Backend API (`sc.exe create GamingCafeServer`), and update `InstallerService.cs` to stop the existing Agent service before overwriting binaries.
3. **Add Automated Database Backup & Retention**:
   - Implement scheduled `pg_dump` backup script in `Database/Backup/` with encryption and retention, plus a tested restore script.
   - Add retention/pruning for `device_heartbeats` and server Serilog `retainedFileCountLimit`.
4. **Fix Performance N+1 Loops & Telemetry Stubs**:
   - Eliminate 2-second DB writes in `SyncSessionTimersAsync` (only write on state transition / expiry).
   - Batch NIC & timeout queries; replace `HardwareMonitor.cs` process-only CPU and fake GPU strings with real system telemetry.

---

## Phase C — P2 Verification & Completeness (Before Full Commercial Rollout)

1. **Real PostgreSQL & `WebApplicationFactory` Integration Test Suite**: Run CI tests against an ephemeral PostgreSQL instance validating `01_schema.sql`, `04_business_session_schema.sql`, triggers, and HTTP `[Authorize]` policies; delete unused `UnitTest1.cs` and `Class1.cs`.
2. **Add Missing Admin Pages**: Pricing Rates & Packages CRUD, Customer Management, Invoices/Receipts, and Daily Revenue/GST Reports.
3. **Execute All 19 Physical-PC Tests (`PHY-01` to `PHY-19`)**: Verify on real Windows 10/11 gaming rigs with EAC, BattlEye, and Riot Vanguard, plus 10–100 PC load testing.
