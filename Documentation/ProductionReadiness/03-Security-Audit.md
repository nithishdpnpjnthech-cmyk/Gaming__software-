# 03 — Code-Level Security Audit

**Audit Date**: 2026-11-30  
**Methodology**: Direct static code inspection across Authentication, Authorization, Device Identity, SignalR, Named Pipes, Backend/DB, and Windows Hardening.

---

## Summary of Findings

| Severity | Count | Key Themes |
| :--- | :---: | :--- |
| **CRITICAL** | 5 | Forged device auth via public thumbprint HMAC; Device JWT can call admin `SessionsController`; Hardcoded JWT secrets & DB password; Missing HTTPS/WSS in release; Missing Kiosk lock enforcement |
| **HIGH** | 6 | Wide-open CORS with credentials; No brute-force/rate limiting; Device can request extension for another device's session; Session 0 `LockWorkStation()` failure; Default admin credentials pre-filled in UI; `Apply-GamingPCPolicy.ps1` syntax error & missing shell restrictions |
| **MEDIUM** | 5 | JWT stored in `localStorage`; SignalR `access_token` in query string over HTTP; Unbounded Named Pipe `ReadLineAsync` & no PID check; Weak hardware fingerprint; NuGet CVE warnings suppressed |
| **LOW / INFO** | 3 | No JWT refresh token revocation; In-memory challenge cache lost on restart; Empty `Authorization/` and `Validators/` folders |

---

## Detailed Findings

### CRITICAL-01: Device Challenge-Response Uses Public Thumbprint as Symmetric HMAC Key (Authentication Bypass)
- **Affected Files**: `backend/GamingCafeApi/Services/Services.cs` (`AuthService.VerifyChallengeSignature`, lines 223–244) and `client/GamingCafeClientAgent/Security/DeviceIdentity.cs` (`DeviceIdentityManager.SignChallenge`, lines 117–123).
- **Evidence**:
  ```csharp
  // Services.cs:231
  using var hmac = new HMACSHA256(Encoding.UTF8.GetBytes(thumbprint));
  byte[] expectedHash = hmac.ComputeHash(Encoding.UTF8.GetBytes(challenge));
  ```
  Meanwhile `DeviceIdentityManager.GenerateNewIdentity()` exports only the public certificate (`X509ContentType.Cert`) and discards the RSA private key.
- **Exploit Scenario**: Certificate thumbprints are public identifiers transmitted in `DeviceAuthChallengeRequestDto`, `DeviceAuthRequestDto`, and visible in the admin API (`GET /api/devices/{id}`). Any attacker on the LAN who obtains an approved PC's `DeviceId` and `CertificateThumbprint` can request a challenge and compute the exact valid `HMACSHA256(thumbprint)` signature to obtain a valid Device JWT — completely bypassing X.509 proof-of-possession.
- **Remediation**: Persist the X.509 private key (in DPAPI or Windows CNG/Cert Store) on the Client Agent, store the public key (`PublicKeyPem` / `X509Certificate2`) in `device_credentials`, sign challenges with `RSA.SignData(..., HashAlgorithmName.SHA256, RSASignaturePadding.Pkcs1)`, and verify on the server with `RSA.VerifyData(...)`.

### CRITICAL-02: Privilege Escalation — Device JWT Can Operate All `SessionsController` Admin Endpoints
- **Affected File**: `backend/GamingCafeApi/Controllers/SessionsController.cs` (line 14).
- **Evidence**:
  ```csharp
  [ApiController]
  [Route("api/sessions")]
  [Authorize]
  public class SessionsController : ControllerBase
  ```
  `SessionsController` uses `[Authorize]` with no role restriction, whereas `JwtTokenService.GenerateDeviceToken` issues a valid JWT with `ClaimTypes.Role = "Device"`.
- **Exploit Scenario**: A compromised gaming PC extracts its Device JWT (or impersonates a device via CRITICAL-01) and calls `POST /api/sessions/start`, `POST /api/sessions/{id}/discount`, `POST /api/sessions/{id}/cancel` (issuing a refund), or `POST /api/sessions/extension-requests/{id}/review` (approving its own free extension).
- **Remediation**: Restrict `SessionsController` to `[Authorize(Roles = "SUPER_ADMIN,ADMIN,STAFF")]` (and `[Authorize(Roles = "SUPER_ADMIN,ADMIN")]` for mutating/financial actions like `cancel` and `discount`).

### CRITICAL-03: Hardcoded Fallback JWT Secrets & Default Credentials in Config and Login UI
- **Affected Files**:
  - `backend/GamingCafeApi/Program.cs` (line 81): `"GamingCafeEnterpriseLANSecretKey_ReplaceInProductionWithSecureKey32Bytes!"`
  - `backend/GamingCafeApi/Authentication/JwtTokenService.cs` (line 31): `"GamingCafeSuperSecureDefaultKey_AtLeast32BytesLong!"` (also inconsistent with `Program.cs`!)
  - `Release/Server/appsettings.json` & `backend/GamingCafeApi/appsettings.json`: `"Password=postgres"` and placeholder `Jwt:SecretKey`.
  - `Database/Seeds/02_seeds.sql` (line 50): Default `admin` / `Admin@12345`.
  - `frontend/GamingCafeAdmin/src/pages/LoginPage.tsx` (lines 7–8, 92): Pre-fills `admin` / `Admin@12345` in React state and displays it on the login page.
- **Exploit Scenario**: Anyone with repo access can forge arbitrary `SUPER_ADMIN` JWTs if the fallback or default `appsettings.json` key is active, and anyone opening the Admin URL can log in immediately with pre-filled credentials.
- **Remediation**: Fail fast on startup if `Jwt:SecretKey` is missing or matches known placeholders; remove hardcoded secrets from `Release/Server/appsettings.json` (generate during install only); remove pre-filled credentials from `LoginPage.tsx`; force password change on first login.

### CRITICAL-04: Plaintext HTTP/WS Transport in Production Configuration (No TLS/WSS)
- **Affected Files**: `Release/Server/appsettings.json` (`"Url": "http://0.0.0.0:5022"`), `client/GamingCafeClientAgent/Configuration/AgentConfig.cs` (`UseHttps = false`), `client/GamingCafeAgentSetup/ViewModels/MainViewModel.cs` (`UseHttps = false`), `frontend/GamingCafeAdmin/src/services/api.ts` (`http://localhost:5022`), `backend/GamingCafeApi/Program.cs` (`RequireHttpsMetadata = false`).
- **Exploit Scenario**: All admin passwords (`POST /api/auth/login`), Admin JWTs, Device JWTs, and SignalR `access_token` query strings travel in cleartext over the gaming cafe LAN, allowing passive sniffing or ARP spoofing / MITM command injection by any player on the network.
- **Remediation**: Enforce Kestrel HTTPS/WSS (e.g., port 8443/5023 with internal LAN CA cert), set `UseHttps = true` by default, trust the cafe Root CA on client PCs, and redirect/disable plaintext HTTP.

### CRITICAL-05: Missing Kiosk Lock Enforcement & Session 0 `LockWorkStation()` Failure
- **Affected Files**: `client/GamingCafeClientAgent/Commands/CommandExecutor.cs` (lines 60–64, 98–102), `client/GamingCafeAgentSetup/Views/CustomerOverlayWindow.xaml.cs`.
- **Evidence**: `CommandExecutor` runs inside the `GamingCafeClientAgent` Windows Service (Session 0) and calls Win32 `LockWorkStation()`, which fails when invoked from non-interactive Session 0. `CommandTypes.Unlock` is a no-op log message. Meanwhile, `CustomerOverlayWindow` is orphaned inside `AgentSetup`, has no Named Pipe client, and is never launched.
- **Exploit Scenario**: Gaming PCs cannot actually be locked or unlocked by GCMS; customers retain full unrestricted Windows desktop access even without an active paid session.
- **Remediation**: Build a dedicated interactive user-session Kiosk LockScreen application (`GamingCafe.Kiosk.exe`) launched in the user's desktop session, connected to `GamingCafe_IPC`, backed by a service watchdog and standard-user shell/Task Manager restrictions.

---

## High, Medium & Low Findings

### HIGH-01: Wide-Open CORS Policy Combined with `AllowCredentials()`
- **File**: `backend/GamingCafeApi/Program.cs` (`line 133`): `policy.SetIsOriginAllowed(_ => true).AllowAnyHeader().AllowAnyMethod().AllowCredentials();`
- **Impact**: Any malicious website visited in an admin's browser can issue authenticated cross-origin requests if cookie/credential auth is present or probe internal LAN APIs.
- **Remediation**: Restrict `WithOrigins(...)` to configured Admin Dashboard URLs.

### HIGH-02: Absence of Rate Limiting / Brute-Force Protection
- **File**: `backend/GamingCafeApi/Program.cs`, `Controllers/AuthControllers.cs`.
- **Impact**: Unlimited password guessing on `POST /api/auth/login`, device flooding on `POST /api/devices/register`, and challenge spamming on `POST /api/auth/device/challenge`.
- **Remediation**: Add ASP.NET Core `AddRateLimiter` fixed/sliding window policies on `/api/auth/*` and `/api/devices/register`, plus account lockout after N failed attempts.

### HIGH-03: Cross-Device Session Extension Request via SignalR
- **File**: `backend/GamingCafeApi/Hubs/AgentHub.cs` (`RequestSessionExtension`, lines 257–275).
- **Impact**: `AgentHub` verifies `deviceId` from the JWT, then calls `sessionService.RequestExtensionAsync(request.SessionId, ...)` without checking that `session.DeviceId == deviceId`. A rogue device can spam extension requests on other stations' sessions.
- **Remediation**: Verify `session.DeviceId == deviceId` inside `RequestSessionExtension` / `RequestExtensionAsync`.

### HIGH-04: `Apply-GamingPCPolicy.ps1` Runtime Bug & Missing Shell Restrictions
- **File**: `Deployment/Scripts/Apply-GamingPCPolicy.ps1` (lines 23, 44–55).
- **Evidence**: Line 23 uses invalid PowerShell syntax `Path.Combine($env:ProgramData, "GamingCafe")` (throws `CommandNotFoundException`, skipping `%ProgramData%\GamingCafe` ACL hardening!). Lines 44–55 claim to restrict administrative utilities for standard users, but only set UAC `ConsentPromptBehaviorAdmin = 2` — `cmd.exe`, `powershell.exe`, `taskmgr.exe`, and `regedit.exe` remain accessible to standard users.
- **Remediation**: Fix `Join-Path $env:ProgramData "GamingCafe"` and implement explicit AppLocker / SRP / GPO `DisableTaskMgr`, `DisableRegistryTools`, and `DisallowRun` policies for standard gaming user accounts.

### HIGH-05: Duplicate `CancelSessionAsync` Refunds & Missing Atomic DB Transactions
- **File**: `backend/GamingCafeApi/Services/Services.cs` (`CancelSessionAsync`, lines 1371–1467).
- **Impact**: No guard against cancelling an already-`CANCELLED` session, allowing duplicate full refunds. Multi-step writes lack `BeginTransactionAsync()`.
- **Remediation**: Guard `if (session.SessionStatus == SessionStatuses.Cancelled) throw ...` and wrap all financial state transitions in `IDbContextTransaction`.

### HIGH-06: Stale & Unprotected `Release/Server/appsettings.json` + Dual Executables
- **File**: `Release/Server/appsettings.json`, `Release/Server/Install-Server.ps1`.
- **Impact**: Because `Release/Server/appsettings.json` is already present in the Release folder, `Install-Server.ps1` line 21 (`if (-not (Test-Path $configPath))`) **skips generating a secure JWT secret and keeps the hardcoded placeholder secret and `Password=postgres`!**
- **Remediation**: Remove `appsettings.json` from `Release/Server/` so `Install-Server.ps1` always generates from `appsettings.template.json`.

### MEDIUM-01: JWT Stored in Browser `localStorage`
- **File**: `frontend/GamingCafeAdmin/src/contexts/AuthContext.tsx`, `services/api.ts`.
- **Impact**: Susceptible to theft via any XSS vulnerability.
- **Remediation**: Prefer `HttpOnly; Secure; SameSite=Strict` cookies or short-lived memory tokens with refresh rotation.

### MEDIUM-02: Unbounded Named Pipe Read & Missing Client Identity Verification
- **File**: `client/GamingCafeClientAgent/LockScreen/LockScreenIpcServer.cs` (lines 111–145).
- **Impact**: Any interactive user process can connect to `GamingCafe_IPC` and send an arbitrarily long string without `\n` to `ReadLineAsync()`, causing unbounded memory allocation, or send spoofed `EXTENSION_REQUEST` frames.
- **Remediation**: Enforce max line length (e.g., 4 KB), validate client process path/PID via `GetNamedPipeClientProcessId`, and use `PipeTransmissionMode.Message` or bounded `StreamReader`.

### MEDIUM-03: Weak Device Hardware Fingerprint
- **File**: `client/GamingCafeClientAgent/Security/DeviceIdentity.cs` (line 76).
- **Evidence**: `rawHardware = $"{machineName}_{Environment.OSVersion}_{Environment.ProcessorCount}"`
- **Impact**: Two identical gaming cafe PCs with the same OS build, core count, and cloned hostname produce identical `DeviceCode` (`PC-XXXXXXXX`) and hardware hash.
- **Remediation**: Incorporate Motherboard UUID (`Win32_ComputerSystemProduct`), BIOS serial, or MachineGuid (`HKLM\SOFTWARE\Microsoft\Cryptography\MachineGuid`).

### MEDIUM-04: NuGet Vulnerability Warnings Suppressed Globally
- **File**: `Directory.Build.props` (lines 7–8): `<NoWarn>$(NoWarn);NU1901;NU1902;NU1903;NU1904</NoWarn>`.
- **Remediation**: Remove suppression and audit/upgrade vulnerable transitive dependencies.

### MEDIUM-05: Missing Command Replay Cache on Client Agent
- **File**: `client/GamingCafeClientAgent/Commands/CommandExecutor.cs`.
- **Impact**: Only checks `ExpiresAtUtc`; a replayed `DeviceCommandDto` within the 5-minute window will execute again.
- **Remediation**: Maintain a bounded LRU/timed set of executed `CommandId`s.

### LOW / INFORMATIONAL
- **LOW-01**: In-memory `_challenges` `ConcurrentDictionary` in `AuthService` is lost on API restart (minor: device simply requests a new challenge).
- **LOW-02**: No refresh token flow (`refresh_tokens` table is not even in `01_schema.sql`, though mentioned in Master Scope).
- **INFO-01**: `DeviceTimeoutBackgroundService` and `SessionTimerBackgroundService` swallow exceptions cleanly but have no alerting/metrics sink.
