# Gaming Cafe Management System (GCMS) – Windows Client Agent

## 1. Agent Architecture & Lifecycle

`GamingCafe.ClientAgent` is engineered as a zero-maintenance Windows Background Service using `.NET 10 Worker Service` and `Microsoft.Extensions.Hosting.WindowsServices`.

### Key Responsibilities:
1. **Background operation** runs the Client Suite service automatically under `NT AUTHORITY\SYSTEM`.
2. **Deterministic Hardware Fingerprint**: Queries motherboard UUID, CPU processor ID, and BIOS serial number to prevent cloning or MAC spoofing.
3. **Telemetry Streaming**: Samples CPU, Memory, Disk, GPU load, GPU model, and currently logged-in interactive Windows session every 5 seconds.
4. **Resilient SignalR Connection**: Maintains persistent WebSocket connectivity with exponential backoff and jittered reconnects.
5. **Secure Command Execution**: Executes allowlisted commands and immediately dispatches command acknowledgment logs.

---

## 2. Directory Layout & Storage

The Agent keeps its runtime state in `C:\ProgramData\GamingCafe` (access restricted to SYSTEM and Administrators):
```
C:\ProgramData\GamingCafe\
├── identity.bin             <- DPAPI (LocalMachine) protected device identity and RSA key
├── agent_config.json        <- Server host/port written by the Setup Wizard
├── logs\
│   └── agent-YYYYMMDD.log   <- Daily Serilog rolling file log (14 days)
└── maintenance\             <- Maintenance audit outbox
```

---

## 3. Hardware Telemetry Provider

The `HardwareMonitor` subsystem extracts real-time station metrics:
- **CPU**: Polled via high-precision performance counters or WMI CPU load queries.
- **RAM**: Memory usage calculated from `GlobalMemoryStatusEx`.
- **Disk**: Drive `C:\` usage percent from `DriveInfo`.
- **GPU**: Direct DirectX / WMI query identifying GPU name (e.g. "NVIDIA GeForce RTX 4080") and 3D engine utilization.
- **Active Windows User**: Extracted from `WTSEnumerateSessions` / `Environment.UserName` to track customer logins.

---

## 4. Windows Service Registration

The Client Suite installer registers `GamingCafeClientAgent` for automatic startup and installs the interactive lock screen companion. To register the service manually, run in an elevated console (a non-zero exit makes the Service Control Manager restart it):

```powershell
sc.exe create "GamingCafeClientAgent" binPath= "\"C:\Program Files\GamingCafe\Agent\GamingCafe.ClientAgent.exe\"" start= auto DisplayName= "Gaming Cafe Client Agent"
sc.exe failure "GamingCafeClientAgent" reset= 86400 actions= restart/5000/restart/10000/restart/30000
sc.exe failureflag "GamingCafeClientAgent" 1
sc.exe start "GamingCafeClientAgent"
```

## Emergency maintenance access

Deploy the published Client Suite with `Scripts/Deployment/Scripts/Install-ClientSuite.ps1`. The installer deploys WPF, starts the automatic `GamingCafeClientAgent` LocalSystem service, and secures `%ProgramData%\GamingCafe` with persistent enforcement staged off. Follow the [staged installation and Windows administrator recovery procedure](Production/AgentLockScreenRecoveryVerification.md) before enabling enforcement. On an existing PostgreSQL database, apply `Scripts/Database/Scripts/06_maintenance_access.sql` before upgrading the backend. Keep the existing TLS endpoint and device identity.

On each station, open an elevated PowerShell console and run:

```powershell
& "$env:ProgramFiles\GamingCafe\Agent\GamingCafe.ClientAgent.exe" --provision-maintenance
```

Enter and confirm a unique password of 16–128 characters at the prompts. Store it in your organization’s credential vault. Run the same command to rotate it. The next authentication uses the replacement credential. End an existing maintenance session explicitly if the rotation must also revoke current desktop access.

The service reads `MaintenanceTimeoutMinutes` from `%ProgramData%\GamingCafe\agent_config.json` at startup. It defaults to 30 minutes and accepts values from 1 through 240. Restart the Agent Service after editing the setting. A restart ends any maintenance session.

At the locked station, press **Right Ctrl + Right Alt + F12**. The dialog reports whether an authenticated Admin dashboard is connected to the backend. The password check runs locally even when that connection is unavailable. After authentication, use the compact **Re-lock** control to end maintenance early. The service also re-locks when the lease expires, the local companion disconnects, or a lock command arrives. Customer unlock commands issued during maintenance are declined. Send a fresh authorized unlock after re-locking. Device approval and maintenance authentication are independent.

The service queues audit events in `%ProgramData%\GamingCafe\maintenance\outbox` until the backend acknowledges them. PostgreSQL retains the synchronized records in `maintenance_audit_events`. The admin dashboard shows maintenance in the station grid and floor view after receiving the next heartbeat. Dashboard presence is tracked by the backend process accepting the SignalR connection. A station moved to another network reconnects when it can reach and validate the configured HTTPS endpoint.

### VMware acceptance checklist

Use an Admin/backend VM and a disposable Windows 10 or 11 Agent VM on a private virtual network. Install the Client Suite and use a standard Windows account at the Agent console. Keep a separate Windows administrator account for provisioning and recovery. Take a snapshot before testing credential corruption. Repeat tests on both Windows versions before release.

1. Complete the linked staged installation and recovery gates. After approval and explicit activation, boot the Agent VM with the backend available. Confirm automatic service startup and a lock screen after Windows sign-in. Approve the device and verify it stays locked until an authorized customer unlock. Verify registration, heartbeat, SignalR, pause/resume, and session end.
2. Boot with the backend stopped. Repeat with the Admin dashboard closed and with the Agent VM’s virtual adapter disconnected. Verify the station remains locked. Press the shortcut, verify the connection label and show/hide controls, and cancel. Confirm the lock remains displayed.
3. Enter an incorrect password and confirm the generic error. Repeat after each delay and verify that the fifth consecutive failure imposes a five-minute wait. Restart the Agent Service during the wait and verify that the wait persists.
4. After the wait expires, enter the correct password with the virtual network adapter disconnected. Confirm the desktop appears with the same Windows account privileges and that the Agent Service stays running. Check that device approval, customer sessions, and billing remain unchanged by maintenance authentication.
5. Move the Agent VM to the office test network. Restore DNS and routing to the configured HTTPS endpoint. Confirm automatic reconnection, maintenance status on the dashboard, and audit records uploaded from the outbox. Verify that retrying the same device/event IDs leaves one record per event. Try a remote customer unlock while maintenance is active and confirm it fails. Send a remote lock and confirm the station re-locks.
6. Repeat maintenance and test manual re-lock, the configured timeout, and reboot while unlocked. For a quick timeout test, set the timeout to one minute and restart the service first. Confirm that each path returns to the lock screen and records an end event. After an abrupt interruption, the recovered record uses journal recovery time and estimates duration up to the original lease deadline.
7. From the administrator account on the disposable VM, temporarily replace `%ProgramData%\GamingCafe\maintenance\credential.bin` with a corrupt file, then test with the file absent. Confirm both cases reject authentication. Reprovision using the elevated command and verify that only the replacement password works.
8. On physical, policy-managed stations, verify the customer desktop restrictions, all monitor layouts in use, Defender and firewall behavior, and representative Vanguard, Easy Anti-Cheat, and BattlEye games.

The WPF screen controls access through the Gaming Café application. Windows authentication, UAC, and account privileges apply throughout. Use the existing Windows account and kiosk policy for desktop containment and validate it on the target station image.
