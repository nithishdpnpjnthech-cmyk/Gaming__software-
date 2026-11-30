# Phase 22: Installation & VMware Windows 11 Testing Guide

## 1. Release Package Layout (`Release/Latest/Client/`)

- `Release/Latest/Client/Agent/` — Self-contained `win-x64` single-file `GamingCafe.ClientAgent.exe` + `appsettings.json` (no `.pdb` files).
- `Release/Latest/Client/LockScreen/` — Self-contained `win-x64` single-file `GamingCafe.LockScreen.exe` + required WPF native runtime DLLs (no `.pdb` files).
- `Release/Latest/Client/Scripts/`:
  - `Install-ClientSuite.ps1`
  - `Uninstall-ClientSuite.ps1`
  - `Apply-LockScreenHardening.ps1`

> Note: `Release/RC1/` is preserved untouched.

---

## 2. Installation on a Gaming PC (Windows 10/11 x64)

1. Copy `Release/Latest/Client/` to the target Windows PC (e.g., `C:\Temp\GamingCafe-Client\`).
2. Open an **Administrator PowerShell** prompt and run:
   ```powershell
   Set-ExecutionPolicy -Scope Process -ExecutionPolicy Bypass -Force
   .\Scripts\Install-ClientSuite.ps1 -ServerHost "<SERVER_LAN_IP>" -ServerPort 5022
   ```
   Optional flags:
   - `-UseHttps` — Use HTTPS/WSS when TLS is configured on the server.
   - `-ForceOverwriteConfig` — Overwrite existing `%ProgramData%\GamingCafe\agent_config.json`.
   - `-ApplyHardening` — Also apply standard-user Windows Kiosk registry policies via `Apply-LockScreenHardening.ps1`.
3. Verify the service is running:
   ```powershell
   Get-Service GamingCafeClientAgent
   ```
   Within 5 seconds, `GamingCafe.LockScreen.exe` will automatically launch in the active interactive user's session.

### Uninstallation
```powershell
.\Scripts\Uninstall-ClientSuite.ps1 -RevertHardening
```
(Add `-KeepConfig` to preserve `%ProgramData%\GamingCafe\agent_config.json`.)

---

## 3. VMware Windows 11 Manual Test Procedure (Pending Execution)

Because Session 0 -> Session 1 desktop launching and WPF topmost kiosk rendering require an interactive Windows desktop session, execute the following checklist in a **VMware Windows 11** VM connected to `GamingCafe.Api` over LAN:

| Test ID | Scenario | Expected Result | Status |
| :--- | :--- | :--- | :--- |
| **VM-01** | Install via `Install-ClientSuite.ps1` under Admin PowerShell | Service `GamingCafeClientAgent` starts; `%ProgramFiles%\GamingCafe\Agent` and `LockScreen` populated; outbound firewall rule created. | **NOT TESTED** |
| **VM-02** | Standard User sign-in & Session 0 -> Session 1 Watchdog | Within 5s of user login, `GamingCafe.LockScreen.exe` launches in Session 1 (NOT Session 0) in `LOCKED` fullscreen state; duplicate launch blocked by Mutex. | **NOT TESTED** |
| **VM-03** | Admin Dashboard -> Start Session (`UNLOCK`) | LockScreen transitions to compact top-right `ACTIVE` HUD; desktop/games are accessible; countdown ticks accurately. | **NOT TESTED** |
| **VM-04** | Click `+30m` Request Extension on HUD | `EXTENSION_REQUEST` is sent over `GamingCafe_IPC` to `ClientAgent` and forwarded to backend/logs. | **NOT TESTED** |
| **VM-05** | Admin Dashboard -> Pause (`PAUSE`) & Resume (`RESUME`) | `PAUSE` switches to fullscreen `PAUSED` overlay and freezes timer; `RESUME` restores `ACTIVE` HUD. | **NOT TESTED** |
| **VM-06** | Session Expiry (`EXPIRED`) | Countdown reaching `00:00:00` or server `LOCK`/`EXPIRED` transitions immediately to fullscreen `EXPIRED`/`LOCKED` overlay. | **NOT TESTED** |
| **VM-07** | Pipe Disconnect / Process Kill Recovery | Killing `GamingCafe.LockScreen.exe` (as Admin) results in watchdog relaunch within 5s and immediate state replay from `_lastStateMessage`. | **NOT TESTED** |
| **VM-08** | Hardening & Admin Recovery | With `Apply-LockScreenHardening.ps1` applied, Standard User cannot open Task Manager; `Ctrl+Shift+Alt+F12` succeeds only for Windows Administrators. | **NOT TESTED** |
