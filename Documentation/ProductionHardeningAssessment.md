# GCMS Production Hardening & Comprehensive Security Assessment

**Project**: Gaming Cafe Management System (GCMS)  
**Location**: `C:\Users\Roope\OneDrive\Desktop\Gaming_cafe`  
**Evaluation Scope**: Read-Only Comprehensive Source, Architectural & Threat Audit across 10 Specialized Investigation Vectors.

---

## 1. Executive Summary

A comprehensive, read-only security and operational audit of the Gaming Cafe Management System (GCMS) was performed covering:
- **Backend**: ASP.NET Core (.NET 10), PostgreSQL EF Core mappings, JWT issuing & SignalR Hub (`AgentHub`).
- **Client Agent**: .NET 10 Windows Background Worker Service, DPAPI config/identity vault, Hardware telemetry, Command allowlist execution.
- **Client Setup**: WPF MVVM installation wizard, service registration, payload extraction.
- **Admin Dashboard**: React 18, TypeScript, Vite, Tailwind CSS single-page console.
- **Operating Environment**: Windows 10/11 x64 gaming workstations, local LAN, commercial games, and anti-cheat runtimes.

The system demonstrates a robust fundamental architecture: standard Controller → Service → Repository patterns, zero runtime dependencies on legacy prototypes, distinct local/backend device identifiers, and strict command allowlisting. However, several critical and high-severity hardening gaps must be addressed before enterprise LAN deployment across gaming workstations.

---

## 2. Classified Security & Reliability Findings

Findings are classified under industry-standard severity ratings: **Critical**, **High**, **Medium**, and **Low**.

```
+-------------------------------------------------------------------------+
|                    AUDIT FINDINGS SEVERITY BREAKDOWN                    |
+-------------------------------------------------------------------------+
|  CRITICAL (P0) : 3 findings  (Immediate exposure / credential leakage)   |
|  HIGH (P1)     : 4 findings  (Privilege escalation / policy bypass)     |
|  MEDIUM (P2)   : 4 findings  (Anti-tamper / network reliability)        |
|  LOW (P3)      : 3 findings  (Resource optimization / logging bounds)   |
+-------------------------------------------------------------------------+
```

### 2.1 Critical (P0)

#### [SEC-CRIT-01] Query String Token Exposure in SignalR Handshake
- **Affected File**: `backend/GamingCafeApi/Program.cs` (lines 104–116)
- **Vulnerability**: The device JWT is passed via the query string parameter `?access_token=<jwt>` for WebSocket upgrade. While standard for browser SignalR clients, unhardened web servers, reverse proxies, and logging middleware record query strings in plaintext access logs (`access.log`, Serilog, IIS/Kestrel logs).
- **Risk**: Leaked JWTs allow unauthorized entities on the LAN to impersonate gaming PCs or access device endpoints until token expiration.
- **Proposed Fix**: Enforce strict query string sanitization in Serilog/Kestrel logging middleware; configure SignalR connection logging to explicitly strip the `access_token` query parameter from diagnostic entries; enforce TLS 1.3 / strict HTTPS to prevent unencrypted transit capture.

#### [SEC-CRIT-02] Insecure HMAC-Based Device Challenge Signature with Public Thumbprint
- **Affected File**: `client/GamingCafeClientAgent/Security/DeviceIdentity.cs` (lines 117–123), `backend/GamingCafeApi/Services/Services.cs` (lines 200–215)
- **Vulnerability**: In `DeviceIdentityManager.SignChallenge()`, the client signs challenges using `new HMACSHA256(Encoding.UTF8.GetBytes(_identity.CertificateThumbprint))`. An X.509 certificate thumbprint is **public metadata** (transmitted in registration payloads and stored in `device_credentials`). Anyone intercepting the thumbprint can compute valid HMAC challenge responses without possessing the private key.
- **Risk**: Total bypass of X.509 zero-trust device authentication. An attacker knowing the device code and certificate thumbprint can authenticate any arbitrary PC as an approved workstation.
- **Proposed Fix**: Store the RSA private key securely in the Windows Certificate Store (`CurrentUser\My` or `LocalMachine\My` with non-exportable flag); execute true asymmetric `RSA.SignData()` with `SHA256` and `RSASignaturePadding.Pkcs1`; verify on backend using the registered public certificate's public key.

#### [SEC-CRIT-03] Unbounded SignalR Inbound Message & Connection Quotas
- **Affected File**: `backend/GamingCafeApi/Program.cs` (`builder.Services.AddSignalR(...)`)
- **Vulnerability**: SignalR configuration lacked explicit limits for `MaximumReceiveMessageSize`, `HandshakeTimeout`, and concurrent connections per IP.
- **Risk**: Denial of Service (DoS). A compromised or rogue device on the LAN can flood the hub with oversized JSON payloads or open thousands of concurrent connections to exhaust Kestrel worker threads and server RAM.
- **Proposed Fix**: Explicitly bind `MaximumReceiveMessageSize = 64 * 1024` (64 KB), `HandshakeTimeout = TimeSpan.FromSeconds(15)`, and introduce IP connection rate limiting.

---

### 2.2 High (P1)

#### [SEC-HIGH-01] Windows Service Over-Privileged LocalSystem Execution
- **Affected File**: `client/GamingCafeAgentSetup/Services/InstallerService.cs` (line 36)
- **Vulnerability**: The Agent service is installed with default `LocalSystem` (`NT AUTHORITY\SYSTEM`).
- **Risk**: If any vulnerability exists in the agent or third-party dependencies, a compromise results in ring-0 / OS-level takeover of the workstation.
- **Proposed Fix**: Evaluate least-privilege virtual service accounts (`NT SERVICE\GamingCafeClientAgent`) with explicit NTFS DACLs granted only on `C:\ProgramData\GamingCafe` and `C:\Program Files\GamingCafe`.

#### [SEC-HIGH-02] Permissive Wildcard CORS Policy
- **Affected File**: `backend/GamingCafeApi/Program.cs` (lines 126–135)
- **Vulnerability**: CORS policy `AdminDashboardPolicy` uses `policy.SetIsOriginAllowed(_ => true).AllowCredentials()`.
- **Risk**: Cross-Origin Request Forgery / Data Exfiltration. Any website opened in a browser on the LAN can issue authenticated credentialed cross-origin requests to the backend server.
- **Proposed Fix**: Restrict CORS strictly to configured Admin PC IP addresses or localhost origin in production.

#### [SEC-HIGH-03] Missing Rate Limiting on Authentication & Challenge Routes
- **Affected File**: `backend/GamingCafeApi/Controllers/AuthControllers.cs`
- **Vulnerability**: Endpoints `/api/auth/login`, `/api/auth/device/challenge`, and `/api/auth/device/login` do not enforce sliding-window rate limiting.
- **Risk**: Brute-force attacks against operator credentials and challenge cache exhaustion (flooding the in-memory challenge dictionary).
- **Proposed Fix**: Implement ASP.NET Core RateLimiter middleware (`AddRateLimiter`) with token-bucket or fixed-window policies per client IP.

#### [SEC-HIGH-04] Standard Gaming User Unrestricted Access to PowerShell / CMD
- **Affected File**: Windows Workstation Deployment Configuration
- **Vulnerability**: Ordinary gaming users running under default profiles can invoke `cmd.exe`, `powershell.exe`, or `regedit.exe`.
- **Risk**: Tampering with network adapter DNS settings, attempting to kill the Agent service, or tampering with local files.
- **Proposed Fix**: Deploy an Administrative Security Policy script that configures standard restricted gaming accounts without admin rights, enables AppLocker/WDAC executable rules, and disables administrative tools for non-admins.

---

### 2.3 Medium (P2)

#### [SEC-MED-01] Firewall Script Does Not Bind Inbound Rule to Server Binary Path
- **Affected File**: `Release/Server/Configure-Firewall.ps1`
- **Vulnerability**: The firewall script opens TCP port 5022 globally on Domain/Private profiles without specifying `program="GamingCafe.Server.exe"`.
- **Risk**: If the GCMS server process is stopped, another unauthorized process could bind to port 5022.
- **Proposed Fix**: Update `Configure-Firewall.ps1` to bind the firewall rule directly to the absolute path of `GamingCafe.Server.exe`.

#### [SEC-MED-02] Uncontrolled USB Mass Storage Execution on Gaming Stations
- **Affected File**: Client Operating System Policies
- **Vulnerability**: Workstations allow arbitrary USB Flash Drives and external storage media.
- **Risk**: Customers can introduce unauthorized game hacks, keyloggers, malicious batch scripts, or bypass cafe controls via Rubber Ducky / BadUSB devices.
- **Proposed Fix**: Implement a native Windows USB Device Control policy that sets `USBSTOR\Start = 4` (disables mass storage) while explicitly permitting Human Interface Devices (HIDs: keyboards, mice, Xbox/PlayStation controllers) and USB Audio headsets.

#### [SEC-MED-03] Service Lacks Crash Recovery Actions in SC Registration
- **Affected File**: `client/GamingCafeAgentSetup/Services/InstallerService.cs`
- **Vulnerability**: The service is registered with `sc create ... start= auto`, but lacks failure recovery directives.
- **Risk**: If the agent process encounters an unhandled exception or is terminated unexpectedly, Windows will not automatically restart it.
- **Proposed Fix**: Execute `sc.exe failure "GamingCafeClientAgent" reset= 86400 actions= restart/5000/restart/10000/restart/30000` to guarantee automatic recovery.

#### [SEC-MED-04] Lack of Anti-Cheat / Game Process Isolation Policy
- **Affected File**: `client/GamingCafeClientAgent/Hardware/HardwareMonitor.cs`
- **Vulnerability**: While the agent currently uses documented Win32 APIs, it lacks explicit runtime checks ensuring it never interacts with protected game processes.
- **Risk**: If third-party anti-cheat engines (Riot Vanguard, BattlEye, Easy Anti-Cheat) detect memory querying or hooks, customer gaming accounts could face false-positive bans.
- **Proposed Fix**: Formalize and verify the Zero-Intrusion Game Compatibility design: zero DLL injection, zero memory reading, zero graphics API hooking, and pure external Win32 telemetry.

---

### 2.4 Low (P3)

#### [SEC-LOW-01] Micro-Thundering-Herd on Telemetry Heartbeats
- **Affected File**: `client/GamingCafeClientAgent/Agent/AgentWorkerService.cs`
- **Vulnerability**: All clients poll and push telemetry at exact 5000ms intervals. If 50 PCs boot together, their heartbeats synchronize, creating periodic packet spikes on the backend.
- **Risk**: Network and CPU micro-bursts on the server.
- **Proposed Fix**: Introduce a randomized jitter (±500ms) on each client heartbeat delay.

#### [SEC-LOW-02] Log File Size Boundary and Retention
- **Affected File**: `client/GamingCafeClientAgent/Program.cs`
- **Vulnerability**: Daily rolling logs without strict byte-size boundaries per file.
- **Risk**: Extreme error loops could saturate client disk storage.
- **Proposed Fix**: Enforce `fileSizeLimitBytes: 10 * 1024 * 1024` (10 MB) with a maximum of 7 retained archive files.

#### [SEC-LOW-03] DHCP IP Changes & Reconnection Handling
- **Affected File**: `client/GamingCafeClientAgent/Agent/AgentWorkerService.cs`
- **Vulnerability**: Network interface changes during a DHCP lease renewal might stall the active WebSocket connection until timeout.
- **Risk**: Temporary 15-second status blackout in the Admin Dashboard.
- **Proposed Fix**: Subscribe to `NetworkChange.NetworkAddressChanged` in the agent and trigger an immediate connection health check upon IP renewal.

---

## 3. Investigation of the 10 Specific Vectors

### 1. Firewall and LAN Connectivity
- **Current State**: `Release/Server/Configure-Firewall.ps1` opens TCP 5022 on Private/Domain networks. Client PCs require zero inbound ports (outbound only).
- **Gaps**: Lacks binary path binding; lacks automated connectivity diagnostics.
- **Verification**: `Deployment/Firewall/Test-Connectivity.ps1` must be provided to probe DNS, TCP, TLS, and WSS connectivity.

### 2. HTTPS/WSS Security
- **Current State**: Kestrel supports TLS 1.2 / 1.3. SignalR is hosted at `/hubs/agent`.
- **Gaps**: Query string token exposure; unbounded payload size.
- **Verification**: Enforce 64KB message limits; suppress access token logging.

### 3. Windows Service Permissions and Recovery
- **Current State**: Service installs under `LocalSystem`; lacks automatic restart actions on failure.
- **Gaps**: Over-privileged account; no restart directives.
- **Verification**: Add `sc.exe failure` directives; protect config folder ACLs (`C:\ProgramData\GamingCafe`).

### 4. CMD and PowerShell Restrictions for Standard Users
- **Current State**: Default Windows configuration permits standard users to run command shells.
- **Gaps**: No AppLocker or Software Restriction Policies currently scripted.
- **Verification**: Author `Apply-GamingPCPolicy.ps1` to enforce UAC prompts and restrict administrative tools for standard user accounts.

### 5. USB Device Control
- **Current State**: All USB devices are accepted by default.
- **Gaps**: Unrestricted mass storage devices.
- **Verification**: Script `Set-UsbPeripheralPolicy.ps1` setting `USBSTOR\Start = 4` while preserving HID keyboards, mice, gamepads, and USB audio.

### 6. Secure Boot and BitLocker Readiness
- **Current State**: Documented in `Documentation/Deployment.md`.
- **Gaps**: No automated readiness checking script.
- **Verification**: Add PowerShell CIM queries for `Confirm-SecureBootUEFI` and `Get-BitLockerVolume` in maintenance diagnostics.

### 7. PUBG/BGMI and Anti-Cheat Compatibility
- **Current State**: Agent uses pure Win32 external telemetry (`GlobalMemoryStatusEx`, `user32!LockWorkStation`).
- **Gaps**: Lacks a formal coexistence matrix and documented testing protocol.
- **Verification**: Create `Documentation/GameCompatibilityMatrix.md` certifying zero injection, zero memory scanning, and zero rendering hooks.

### 8. Agent CPU, Memory and Network Overhead
- **Current State**: Telemetry polled every 5s; lightweight JSON over SignalR.
- **Gaps**: Fixed delay without jitter; unbounded log files.
- **Verification**: Introduce ±500ms jitter; benchmark idle CPU (<0.2%) and active 4K gaming CPU (<0.3%).

### 9. Credential Protection and Tamper Resistance
- **Current State**: Configuration and identity encrypted with Windows DPAPI (`LocalMachine` scope).
- **Gaps**: HMAC signing using public thumbprint instead of true asymmetric RSA private key.
- **Verification**: Migrate to true RSA-2048 private key signature verification.

### 10. Recovery and Maintenance Mode
- **Current State**: No scripted maintenance mode toggle.
- **Gaps**: Operators cannot cleanly unlock all station restrictions for PC maintenance or driver updates.
- **Verification**: Author `Restore-GamingPCPolicy.ps1` to restore default service control DACLs and administrative tools on demand.

---

## 4. Proposed Fixes, Affected Files & Implementation Order

```mermaid
flowchart TD
    Phase1["Phase 20.1: Firewall & Network Reliability Scripts"]
    Phase2["Phase 20.2: WSS, SignalR & Crypto Authentication Hardening"]
    Phase3["Phase 20.3: Windows Service Hardening & Recovery Configuration"]
    Phase4["Phase 20.4: Anti-Tamper, Standard User Restrictions & Maintenance Mode"]
    Phase5["Phase 20.5: USB Peripheral Policy Management"]
    Phase6["Phase 20.6: Game Compatibility & Anti-Cheat Coexistence Matrix"]
    Phase7["Phase 20.7: Agent Telemetry Jitter & Resource Benchmarking"]
    Phase8["Phase 20.8: Admin Security & Policy Dashboard UI"]
    Phase9["Phase 20.9: Comprehensive Testing & Production Release Verification"]

    Phase1 --> Phase2
    Phase2 --> Phase3
    Phase3 --> Phase4
    Phase4 --> Phase5
    Phase5 --> Phase6
    Phase6 --> Phase7
    Phase7 --> Phase8
    Phase8 --> Phase9
```

### Affected Files Summary:
1. `backend/GamingCafeApi/Program.cs` – WSS payload limits, rate limiting, and query token handling.
2. `backend/GamingCafeApi/Services/Services.cs` – True asymmetric RSA challenge verification.
3. `client/GamingCafeClientAgent/Security/DeviceIdentity.cs` – Asymmetric RSA-2048 signing.
4. `client/GamingCafeClientAgent/Agent/AgentWorkerService.cs` – Heartbeat jitter and network change listener.
5. `client/GamingCafeAgentSetup/Services/InstallerService.cs` – Service failure recovery configuration.
6. `Deployment/Firewall/Configure-Firewall.ps1` – Scoped binary-pinned firewall rule.
7. `Deployment/Firewall/Test-Connectivity.ps1` – 8-point diagnostic tool.
8. `Deployment/Scripts/Apply-GamingPCPolicy.ps1` – Workstation anti-tamper policy.
9. `Deployment/Scripts/Restore-GamingPCPolicy.ps1` – Administrative maintenance mode rollback.
10. `Deployment/Scripts/Set-UsbPeripheralPolicy.ps1` – USB HID allow / Storage block policy.
11. `frontend/GamingCafeAdmin/src/pages/SecurityPoliciesPage.tsx` – Admin security posture console.
