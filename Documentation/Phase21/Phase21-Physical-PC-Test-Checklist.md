# GCMS PHASE 21 — PHYSICAL PC ACCEPTANCE TEST CHECKLIST

**Project:** Gaming Cafe Management System (GCMS)  
**Workspace:** `C:\Users\Roope\OneDrive\Desktop\Gaming_cafe`  
**Reference Document:** Gaming Cafe Management System Revised Full-Scope Master Document v1.1 (Sections 15.2, 21.3, 26)  
**Audit Date:** November 30, 2026  
**Status:** Ready for Physical On-Site Execution  

---

## 1. Scope & Execution Rules

> [!IMPORTANT]  
> This checklist covers **physical on-site hardware testing** on actual Windows gaming PCs connected to the café router. It is strictly distinguished from automated in-memory unit/integration tests. Automated test results cannot substitute for physical verification of graphics overlays, network disconnects, Windows Session isolation, and anti-cheat compatibility.

### Pre-Requisites for Physical Execution:
1. One designated Admin PC running PostgreSQL 17/18, ASP.NET Core Backend (`GamingCafe.Api.exe`), and Vite Admin Dashboard.
2. At least two physical gaming PCs running Windows 10/11 64-bit with dedicated GPUs (NVIDIA/AMD).
3. Local café router/switch configured with stable IP addressing (e.g. `192.168.1.10` for server).
4. `Configure-Firewall.ps1` executed on server and client machines.
5. Standard non-admin Windows gaming user account configured on each gaming PC.

---

## 2. Acceptance Test Matrix

### Test Suite 1: Single PC Pilot & Clean Enrollment

| Test ID | Test Scenario | Step-by-Step Procedure | Expected Result | Physical Verification Evidence |
| :---: | :--- | :--- | :--- | :---: |
| **PHY-01** | Client Agent Installation | Run `GamingCafeAgentSetup-x64.exe` on Gaming PC 01 as Administrator. Configure Server URL (`https://192.168.1.10:5055`). | Setup completes cleanly. Windows Service `GamingCafeClientAgent` installed and starts in Session 0. | [ ] PASS  [ ] FAIL |
| **PHY-02** | Device Enrollment & Approval | Open Admin Dashboard (`https://192.168.1.10:5055`). Navigate to Pending Approvals. Approve PC 01. | PC transitions from `PENDING` to `APPROVED`. X.509 certificate and Device JWT issued and stored in DPAPI. | [ ] PASS  [ ] FAIL |
| **PHY-03** | Baseline Kiosk Lock State | Log into gaming PC 01 as standard gaming user. | Topmost LockScreen Kiosk window displays: station locked, PC name shown, Task Manager disabled. | [ ] PASS  [ ] FAIL |
| **PHY-04** | Session Unlock Command | On Admin Dashboard, select PC 01, choose "1 Hour Quick Play" (₹60), click "Start Session". | Station immediately unlocks. Kiosk window hides/minimizes. Desktop is accessible. Time starts ticking. | [ ] PASS  [ ] FAIL |

---

### Test Suite 2: Multi-PC Concurrent Operations

| Test ID | Test Scenario | Step-by-Step Procedure | Expected Result | Physical Verification Evidence |
| :---: | :--- | :--- | :--- | :---: |
| **PHY-05** | Concurrent Session Starts | Simultaneously start sessions on PC 01 and PC 02 from two separate browser tabs. | Both PCs unlock within 3 seconds. Independent countdown timers display accurately on both PCs and Admin UI. | [ ] PASS  [ ] FAIL |
| **PHY-06** | Duplicate Session Prevention | Attempt to start a second session on PC 01 while session is currently active. | Admin UI blocks action with error: "PC already has an active session". Database partial unique index protects state. | [ ] PASS  [ ] FAIL |
| **PHY-07** | Extension Request Workflow | From PC 01 LockScreen companion (or Admin UI), request 30-minute extension. Admin approves. | Session duration increases by 30 mins. Additional payment recorded in ledger. PC remains unlocked. | [ ] PASS  [ ] FAIL |

---

### Test Suite 3: Network Interruption & Outage Resilience

| Test ID | Test Scenario | Step-by-Step Procedure | Expected Result | Physical Verification Evidence |
| :---: | :--- | :--- | :--- | :---: |
| **PHY-08** | Physical Ethernet Cable Pull | Disconnect LAN cable from PC 01 during an active paid session with 25 minutes remaining. | **Active session continues uninterrupted.** PC does NOT lock. Admin UI marks PC `Offline` after 30s. | [ ] PASS  [ ] FAIL |
| **PHY-09** | Reconnection Synchronization | Reconnect LAN cable to PC 01 after 2 minutes of disconnection. | Agent automatically reconnects. Admin UI updates status to `Online`. Timers re-synchronize seamlessly. | [ ] PASS  [ ] FAIL |
| **PHY-10** | Backend Server Restart | Kill and restart `GamingCafe.Api.exe` on Admin PC while two sessions are active. | Backend restarts. `SessionTimerBackgroundService` reloads active sessions from database. Zero session data lost. | [ ] PASS  [ ] FAIL |

---

### Test Suite 4: Process Failure & Watchdog Recovery

| Test ID | Test Scenario | Step-by-Step Procedure | Expected Result | Physical Verification Evidence |
| :---: | :--- | :--- | :--- | :---: |
| **PHY-11** | Interactive Kiosk Process Termination | While station is locked, terminate `CustomerOverlayWindow` via administrative command prompt. | Session 0 Service watchdog detects process termination and immediately respawns the LockScreen overlay. | [ ] PASS  [ ] FAIL |
| **PHY-12** | Client Agent Service Crash | Stop `GamingCafeClientAgent` Windows Service via `sc stop`. | PC remains in last safe state. On service restart (`sc start`), agent recovers local identity from DPAPI and reconnects. | [ ] PASS  [ ] FAIL |
| **PHY-13** | Windows Operating System Reboot | Restart gaming PC 01 via Windows Start menu while session is locked. | After reboot and user logon, Windows service starts automatically, connects to backend, and displays lock screen. | [ ] PASS  [ ] FAIL |

---

### Test Suite 5: Anti-Cheat & Fullscreen Game Compatibility

| Test ID | Test Scenario | Step-by-Step Procedure | Expected Result | Physical Verification Evidence |
| :---: | :--- | :--- | :--- | :---: |
| **PHY-14** | Easy Anti-Cheat (EAC) Compatibility | Launch an EAC-protected title (e.g. Apex Legends / Fortnite) during an active session. Play for 20 minutes. | Game launches, runs at full FPS, and zero anti-cheat integrity warnings or bans triggered. | [ ] PASS  [ ] FAIL |
| **PHY-15** | BattlEye Compatibility | Launch a BattlEye-protected title (e.g. PUBG: Battlegrounds / Rainbow Six Siege). Play for 20 minutes. | Zero driver conflicts. Client Agent background service causes 0.0% GPU overhead and < 0.2% CPU overhead. | [ ] PASS  [ ] FAIL |
| **PHY-16** | Riot Vanguard Compatibility | Launch a Vanguard-protected title (e.g. Valorant) on Windows 11 with Secure Boot enabled. | Game runs smoothly. Vanguard does not flag Named Pipe IPC or background worker service. | [ ] PASS  [ ] FAIL |
| **PHY-17** | Fullscreen Game Session Expiry | Let session expire (reach 0:00 remaining) while a game is running in Exclusive Fullscreen mode. | Warning audio / overlay prompts player. Game focus safely relinquished; station locks cleanly without crashing GPU. | [ ] PASS  [ ] FAIL |

---

### Test Suite 6: Emergency Break-Glass & Local Recovery

| Test ID | Test Scenario | Step-by-Step Procedure | Expected Result | Physical Verification Evidence |
| :---: | :--- | :--- | :--- | :---: |
| **PHY-18** | Emergency Break-Glass Key Combo | Disconnect server. On locked PC 01, press `Ctrl + Alt + F12`. Enter master emergency staff PIN. | Station unlocks immediately into administrative maintenance mode. Local audit event logged for later sync. | [ ] PASS  [ ] FAIL |
| **PHY-19** | Invalid PIN Brute Force Defense | Enter incorrect PIN 3 consecutive times in emergency break-glass dialog. | Lock screen enforces 60-second lockout delay. Prevents unauthorized customer tampering. | [ ] PASS  [ ] FAIL |

---

## 3. Physical Acceptance Sign-Off Sheet

| Role | Name | Signature | Date |
| :--- | :--- | :--- | :--- |
| **Project Lead** | Eugene | ____________________ | ___/___/2026 |
| **QA / Test Engineer** | Amrutha / Imran | ____________________ | ___/___/2026 |
| **Client / Café Owner** | Customer Representative | ____________________ | ___/___/2026 |
