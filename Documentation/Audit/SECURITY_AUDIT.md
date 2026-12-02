# Security Audit — Gaming Cafe Management System

**Repository:** `Gaming__software-` (HEAD `2b03d6d`)  
**Audit Date:** 2026-12-01  

---

## 1. Security Strengths Observed
1. **Asymmetric Device Authentication (`backend/GamingCafeApi/Services/Services.cs#L238-L263`, `client/GamingCafeClientAgent/Security/DeviceIdentity.cs`):**
   - `DeviceIdentityManager` generates an RSA-2048 X.509 certificate, stores `PrivateKeyBase64` inside DPAPI-encrypted `identity.bin` (`DataProtectionScope.LocalMachine`), enforces NTFS ACLs (`LocalSystem` + `Administrators`), and zeroes sensitive buffers via `CryptographicOperations.ZeroMemory`.
   - `AuthService.VerifyChallengeSignature` validates the X.509 certificate SHA-256 thumbprint (`FixedTimeEquals`), certificate validity window, key size (`>= 2048`), and `RSASignaturePadding.Pkcs1` signature over a 32-byte random single-use challenge.
2. **Production Transport & DB Guardrails (`backend/GamingCafeApi/Program.cs#L31-L79`):**
   - Production environment explicitly requires HTTPS-only Kestrel endpoints (TLS 1.2/1.3) and PostgreSQL `SslMode=VerifyFull`, and forbids `UseInMemoryDatabase`.
3. **Authorization & Allowlisting:** `[Authorize(Roles = ...)]` RBAC on controllers, `[Authorize(Roles = "Device")]` + `GetAuthorizedDeviceAsync` thumbprint/expiry check on `AgentHub.SendHeartbeat`, `AuthPolicy` rate limiting, and strict command allowlist in `CommandExecutor`.

---

## 2. Vulnerabilities & Security Findings

| ID | Severity | Component | Finding & Impact | Recommended Remediation |
| :--- | :--- | :--- | :--- | :--- |
| **SEC-01** | **High** | `client/GamingCafeClientAgent/GamingCafe.ClientAgent.csproj` | References `Microsoft.AspNetCore.SignalR.Client` `10.0.0`, pulling vulnerable `Microsoft.AspNetCore.SignalR.Common` `10.0.0` (`GHSA-334f-vvp4-7g6p`). | Upgrade `Microsoft.AspNetCore.SignalR.Client` to `10.0.15`. |
| **SEC-02** | **High** | `backend/GamingCafeApi` | Transitive NuGet advisories: `Microsoft.OpenApi 2.0.0` (`GHSA-v5pm-xwqc-g5wc`) and `System.Security.Cryptography.Pkcs 9.0.0` (`GHSA-846f-f764-76mx`, `GHSA-2fmv-rv2c-59x7`). | Upgrade `Microsoft.AspNetCore.OpenApi` / `Npgsql` packages when patched .NET 10 builds are available. |
| **SEC-03** | **High** | `frontend/GamingCafeAdmin` | `npm audit` reports 1 High (`zod <4.6.6`, `GHSA-mrhx-c7xc-m3w5`) and 2 Moderate (`react-router` `GHSA-wrjc-x8rr-h8h6`, `GHSA-337j-9hxr-rhxg`) advisories. | Upgrade `zod` to `>=4.6.6` and plan `react-router-dom` v7 upgrade. |
| **SEC-04** | **High** | `frontend/GamingCafeAdmin/shared-ui/src/store.ts` | `operations.html` (`shared-ui`) uses client-side Zustand `signIn(name, role)` persisted in `localStorage` without backend password/JWT authentication. | Remove demo auth before production or wire to `AuthContext` + backend JWT. |
| **SEC-05** | **High** | `backend/GamingCafeApi/logs/server-20261201.log` & `.env` | Server log file is tracked in Git; `.env` exists locally in workspace root. | Untrack `backend/GamingCafeApi/logs/` (`git rm --cached`) and ensure `.env` stays untracked. |
| **SEC-06** | **Medium** | `client/GamingCafeClientAgent/Configuration/AgentConfig.cs` | `BackendDeviceId` is stored in plaintext `agent_config.json` rather than DPAPI-protected `identity.bin` (`DEV-ROO-10`). | Implement `DEV-ROO-10` on scheduled date (2 Dec 2026). |
| **SEC-07** | **Medium** | `client/GamingCafeClientAgent/Agent/AgentWorkerService.cs` | `async void` handler on `_ipcServer.OnExtensionRequested` can terminate the Windows Service on unhandled exceptions. | Replace with `SemaphoreSlim`-guarded `Task` handler + `try/catch`. |
| **SEC-08** | **Medium** | Deployment / LAN | No LAN TLS certificate or trusted root deployment has been verified yet (HTTP-only localhost tested). | Provision LAN TLS cert & test `UseHttps=true` end-to-end. |
