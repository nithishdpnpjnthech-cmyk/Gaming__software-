# Gaming Cafe Management System (GCMS) – Security Architecture

## 1. Zero-Trust Hardware & Identity Model

GCMS adopts a zero-trust model where network proximity alone grants zero privileges. Every client PC must mathematically prove its identity on every session.

```
+-----------------------------------------------------------------------------------+
|                           Device Enrollment & Challenge Flow                      |
+-----------------------------------------------------------------------------------+

Client Agent (Gaming PC)                             Backend API Server
      |                                                      |
      | 1. Generates RSA-2048 X.509 Cert                     |
      |    Stores private key in Windows Cert Store          |
      |                                                      |
      | 2. POST /api/devices/register ---------------------> |
      |    (Public cert metadata, HW hash, code)             |
      |                                                      | Creates PENDING record
      |                                                      | Operator manually approves
      |                                                      |
      | 3. POST /api/auth/challenge -----------------------> |
      |    (Thumbprint, DeviceCode)                          |
      |                                                      | Generates 32-byte Nonce
      | <----------------------- Returns Nonce --------------+ (Cached with 5m TTL)
      |                                                      |
      | 4. Signs Nonce with Private Key                      |
      |    (SHA256withRSA)                                   |
      |                                                      |
      | 5. POST /api/auth/device-authenticate -------------> |
      |    (Nonce, Signature, Thumbprint)                    |
      |                                                      | Verifies signature against
      |                                                      | registered public certificate
      | <----------------------- Issues Device JWT ----------+
      |                                                      |
      | 6. Opens WSS /hubs/agent (Bearer JWT) -------------> | (Connection Logged)
```

---

## 2. Windows DPAPI Local Secret Protection
Configuration parameters on the client workstation (including backend URLs, Device Code, and registered Backend Device UUID) are encrypted at rest using **Windows Data Protection API (DPAPI)** with `DataProtectionScope.LocalMachine`.
- Even if an attacker inspects `C:\ProgramData\GamingCafe\identity.bin`, the payload cannot be decrypted without local machine DPAPI privileges. The folder itself is restricted to SYSTEM and Administrators.
- No plain-text passwords, tokens, or private keys exist on disk.

---

## 3. Strict Command Allowlist & Injection Defense
Arbitrary command execution is strictly forbidden. The `CommandExecutor` on the client only recognizes pre-compiled actions:
1. `LOCK`: Launches secure desktop lock workstation (`user32.dll!LockWorkStation`).
2. `UNLOCK`: Restores access or unlocks screen.
3. `RESTART`: Initiates Windows reboot (`shutdown.exe /r /t 5 /f`).
4. `SHUTDOWN`: Initiates Windows power down (`shutdown.exe /s /t 5 /f`).
5. `SLEEP`: Enters low-power standby (`PowrProf.dll!SetSuspendState(0, 1, 0)`).
6. `HIBERNATE`: Enters system hibernation (`PowrProf.dll!SetSuspendState(1, 1, 0)`).
7. `GET_STATUS`: Immediately flushes hardware metrics.

Any unrecognized or unmapped command string is rejected and logged as a `COMMAND_VALIDATION_FAILED` security event.

---

## 4. Role-Based Access Control (RBAC)
User permissions are verified using ASP.NET Core authorization policies:
- `SUPER_ADMIN`: Unrestricted system access, user creation, system settings.
- `ADMIN`: Device approvals, command dispatch, revoking credentials, audit viewing.
- `STAFF`: Read-only monitoring, basic station locking.
