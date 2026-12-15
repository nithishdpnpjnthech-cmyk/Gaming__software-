# Gaming Cafe Management System — Physical LAN Deployment & Acceptance Checklist

> **Important:** Automated software builds, unit tests, and localhost PostgreSQL integration tests verify code correctness on the developer workstation. They do **not** replace physical multi-PC LAN validation. Complete every section below on actual cafe hardware before declaring the system live in production.

## 1. Target Physical Topology
- **Central Server PC (1x Windows 10/11 Pro or Windows Server)**: Runs PostgreSQL 18 + `GamingCafe.Api` Windows Service (`Release/GamingCafe/Server/`), bound to LAN IP over HTTPS (`Configure-LanTls.ps1`).
- **Administrator PC (1x Windows 10/11)**: Accesses the Admin Dashboard (`https://<server-lan-ip>:5022/`) in Chrome/Edge over the cafe LAN.
- **Gaming Client PCs (3+ Windows 10/11 Pro stations)**: Run `GamingCafe.ClientAgent` (LocalSystem Windows Service) + `GamingCafe.LockScreen` (interactive desktop companion) (`Release/GamingCafe/Client/`).
- **Network**: Dedicated gigabit router/switch with static DHCP reservations for Server PC and all Gaming PCs, firewall rules allowing TCP `5022` (HTTPS + SignalR) inbound on Server PC only, and PostgreSQL (`5432`) bound to localhost only.

## 2. Pre-Deployment Server Setup Checklist
- [ ] Run `Scripts\Deployment\Scripts\Configure-LanTls.ps1` on the Server PC to generate/bind the LAN TLS certificate and trust it on Admin + Gaming PCs.
- [ ] Create `gamingcafe_gcms` database with `Scripts\Database\Scripts\01_schema.sql`, `Scripts\Database\Seeds\02_seeds.sql`, and migrations `04`–`08` (verify `gcms_app` role least-privilege grants).
- [ ] Configure `appsettings.Production.json` with strong JWT secret (>= 32 chars), `ConnectionStrings:DefaultConnection`, `Cors:AllowedOrigins` (Admin PC / Server LAN origin), and `DefaultAdmin` credentials rotated immediately after first login.
- [ ] Verify `Backup-Database.ps1` runs via Windows Task Scheduler (daily) and test `Restore-Database.ps1` on a scratch DB before go-live.
- [ ] Start `GamingCafe.Api` and verify `https://<server-lan-ip>:5022/api/health` returns `Healthy` from the Admin PC.

## 3. Physical Multi-PC Acceptance Tests

| ID | Test Scenario | Machines Involved | Expected Result | Status |
|---|---|---|---|---|
| LAN-01 | Fresh Agent Enrollment & Certificate Pinning | Server PC + 3 Gaming PCs | Each Gaming PC registers with unique `DeviceCode`, awaits approval, is approved from Admin PC, and receives signed JWT + DPAPI-protected `BackendDeviceId`. | [ ] Pending |
| LAN-02 | Active Session Start, Lock Screen Unlock & Countdown | Admin PC + Gaming PC #1 | Starting a 60m session unlocks Gaming PC #1's `GamingCafe.LockScreen` within 2s and displays live countdown (`TIMESYNC`). | [ ] Pending |
| LAN-03 | Cash Payment, Partial Payment & Failure Audit | Admin PC + Server PC | Creating session leaves invoice `ISSUED`; partial cash marks `PARTIALLY_PAID`; full cash marks `PAID`; failed attempt logs `FAILED` without altering balance; `NotificationOutbox` delivers real-time toast. | [ ] Pending |
| LAN-04 | Extension Request & Approval | Gaming PC #1 + Admin PC | Customer requests +30m from `GamingCafe.LockScreen`; Admin approves in `SessionsPage`; new `ISSUED` invoice is created and timer updates on Gaming PC #1. | [ ] Pending |
| LAN-05 | Maintenance Mode Blocking | Admin PC + Gaming PC #2 | Toggling Maintenance Mode locks idle Gaming PC #2 with reason and blocks `StartSession` (`400`/`InvalidOperationException`), while an active session on Gaming PC #1 continues uninterrupted. | [ ] Pending |
| LAN-06 | Network Cable Unplug / Reconnect Recovery | Gaming PC #1 + Switch | Unplugging Ethernet for 30s logs SignalR disconnect; reconnecting triggers `RecoverSessionAsync` + `ReplayOutstandingCommands` and restores accurate remaining time. | [ ] Pending |
| LAN-07 | Power / Reboot & Lock Screen Watchdog | Gaming PC #3 | Rebooting Gaming PC #3 auto-starts `GamingCafe.ClientAgent`, launches `GamingCafe.LockScreen` via `InteractiveSessionLauncher`, and prevents unauthorized desktop access while idle. | [ ] Pending |
| LAN-08 | 10-Station Concurrent Soak Test (2+ Hours) | Server PC + 10 PCs (or 3 physical + 7 simulator agents) | Sustained 15s heartbeats, active sessions, and billing confirmations for 2 hours with zero memory leaks, zero DB deadlocks, and zero unhandled `NotificationOutbox` failures. | [ ] Pending |
| LAN-09 | Backup & Restore Drill | Server PC | Run `Backup-Database.ps1`, simulate table loss on a scratch database, run `Restore-Database.ps1`, and verify all `gaming_sessions`, `session_invoices`, and `session_payments` ledger rows match. | [ ] Pending |

## 4. Sign-Off
- **Software Implementation Readiness**: Verified in repository (`dotnet test`, PostgreSQL integration suite, `npm test`, `npm run build`, release packaging).
- **Physical Deployment & Operational Acceptance**: Pending physical cafe hardware execution above.
  - Operator / Installer Signature: ______________________  Date: ____________
