# GCMS Phase 21 — Server-Authoritative Session Lifecycle & Desktop Enforcement Architecture

## 1. Complete Session Lifecycle State Machine

The Gaming Cafe Management System (GCMS) enforces a strict, server-authoritative state machine governing every PC booking from initial station allocation to post-session release.

```mermaid
stateDiagram-v2
    [*] --> AVAILABLE : Station Idle & Locked
    
    AVAILABLE --> CREATED : Admin Creates Session
    CREATED --> CANCELLED : Admin Cancels / Customer Aborts
    CREATED --> ACTIVE : Payment Verified (Unlock Station)
    
    ACTIVE --> PAUSED : Customer / Admin Pauses Session
    PAUSED --> ACTIVE : Customer / Admin Resumes Session
    
    ACTIVE --> EXTENSION_PENDING : Customer Requests Extension
    EXTENSION_PENDING --> ACTIVE : Extension Rejected / Expired
    EXTENSION_PENDING --> ACTIVE : Extension Approved & Paid (Time Added)
    
    ACTIVE --> COMPLETED : Server Expiry Reached (Time Elapsed)
    ACTIVE --> TERMINATED : Admin Early Termination
    PAUSED --> TERMINATED : Admin Early Termination
    
    COMPLETED --> AVAILABLE : Station Re-locked & Cleaned
    CANCELLED --> AVAILABLE : Station Released
    TERMINATED --> AVAILABLE : Station Released
```

---

## 2. Comprehensive State Transition Matrix

| # | Current State | Trigger / Event | Target State | Guard Conditions / Pre-requisites | Database Actions | Client Agent Action | SignalR Typed Message |
|---|---|---|---|---|---|---|---|
| 1 | `AVAILABLE` | Admin clicks "Start Session" in Dashboard | `CREATED` | Physical PC is `APPROVED`, `ONLINE`, and has no row in `uq_single_active_session_per_device`. | Insert row in `gaming_sessions` with status `'CREATED'`, rate snapshot, allocated minutes. Insert `session_events('SESSION_CREATED')`. | Station remains LOCKED. Lock screen displays booking preview and customer name. | `SessionCreated` |
| 2 | `CREATED` | Payment received or Admin overrides credit | `ACTIVE` | Ledger transaction recorded (`session_transactions`) or post-paid account permitted. | Update `gaming_sessions`: `session_status = 'ACTIVE'`, `start_time_utc = NOW()`, `end_time_utc = NOW() + INTERVAL`. Insert `session_events('SESSION_STARTED')`. | **Station UNLOCKS**. Lock screen minimizes to floating HUD; timer starts counting down. | `SessionStarted` |
| 3 | `CREATED` | Customer leaves before payment | `CANCELLED` | No positive payments settled or full refund processed. | Update `gaming_sessions`: `session_status = 'CANCELLED'`, `actual_end_time_utc = NOW()`. Insert `session_events('SESSION_CANCELLED')`. | Station remains LOCKED. Reset display to default cafe kiosk wallpaper. | `SessionCancelled` |
| 4 | `ACTIVE` | Customer clicks "Pause" or Admin pauses station | `PAUSED` | Session is `ACTIVE` and remaining time `> 0`. Max pause time not exceeded. | Update `gaming_sessions`: `session_status = 'PAUSED'`, `paused_at_utc = NOW()`. Insert `session_events('SESSION_PAUSED')`. | **Station LOCKS**. Topmost screen displays "Session Paused" and QR code/PIN to resume. | `SessionPaused` |
| 5 | `PAUSED` | Customer enters PIN or Admin clicks "Resume" | `ACTIVE` | Session is `PAUSED`. Pause duration computed (`delta = NOW() - paused_at_utc`). | Update `gaming_sessions`: `session_status = 'ACTIVE'`, `end_time_utc = end_time_utc + delta`, `total_paused_seconds = total_paused_seconds + delta_sec`, `paused_at_utc = NULL`. Insert `session_events('SESSION_RESUMED')`. | **Station UNLOCKS**. Floating HUD restored; countdown resumes. | `SessionResumed` |
| 6 | `ACTIVE` | Customer requests time from in-game HUD | `EXTENSION_PENDING` | Session is `ACTIVE`. No existing pending extension (`uq_single_pending_extension_per_session`). | Insert row in `session_extension_requests` (`status = 'PENDING'`). Insert `session_events('EXTENSION_REQUESTED')`. | Station remains UNLOCKED. HUD shows "Extension Request Pending Cashier Approval". | `ExtensionRequested` |
| 7 | `EXTENSION_PENDING` | Admin rejects or 5min timeout passes | `ACTIVE` | Request in `PENDING` status. | Update `session_extension_requests`: `request_status = 'REJECTED'`, `reviewed_at = NOW()`. Insert `session_events('EXTENSION_REJECTED')`. | Station remains UNLOCKED. HUD notifies "Extension Request Declined". | `ExtensionRejected` |
| 8 | `EXTENSION_PENDING` | Admin approves and verifies payment | `ACTIVE` | Payment transaction settled in `session_transactions`. | Update `session_extension_requests`: `request_status = 'APPROVED'`. Update `gaming_sessions`: `allocated_duration_minutes += added_min`, `end_time_utc += added_min`. Insert `session_events('EXTENSION_APPROVED')`. | Station remains UNLOCKED. HUD updates new remaining time with audio chime. | `SessionTimeUpdated` |
| 9 | `ACTIVE` | Server Timer Worker detects `NOW() >= end_time_utc` | `COMPLETED` | Remaining seconds `= 0`. Grace period expired. | Update `gaming_sessions`: `session_status = 'COMPLETED'`, `actual_end_time_utc = NOW()`. Insert `session_events('SESSION_EXPIRED')`. | **Station LOCKS**. Lock screen covers desktop; user applications minimized or logged off. | `SessionExpired` |
| 10 | `ACTIVE` or `PAUSED` | Admin terminates session early (Dispute, emergency) | `TERMINATED` | Executed by authorized admin role. | Update `gaming_sessions`: `session_status = 'TERMINATED'`, `actual_end_time_utc = NOW()`. Calculate refund if eligible. Insert `session_events('SESSION_TERMINATED')`. | **Station LOCKS**. Reset lock screen to idle cafe state. | `SessionTerminated` |

---

## 3. Server-Authoritative Timer Architecture

In client-server gaming management, trusting the client workstation clock is an unacceptable security flaw. Customers can modify Windows system time, suspend processes, or disable NTP to extend free playtime. GCMS enforces strict server authoritativeness.

```mermaid
flowchart TD
    subgraph Server["GCMS Backend Server (Kestrel + PostgreSQL)"]
        Clock["Server System Clock (UTC)"]
        Worker["SessionTimerWorker (Background Service, 1s tick)"]
        DB[(PostgreSQL Database)]
        Hub["AgentHub (SignalR WSS)"]
    end

    subgraph ClientPC["Gaming Station (Windows 10/11)"]
        Agent["GCMS Windows Service (Session 0)"]
        Companion["GCMS LockScreen Companion (Session 1)"]
    end

    Clock --> Worker
    Worker -->|Query Active Sessions| DB
    Worker -->|Evaluate: NOW >= end_time_utc| Worker
    Worker -->|SessionExpired Command| Hub
    Hub -->|WSS SignalR Payload| Agent
    Agent -->|Local Named Pipe| Companion
    Companion -->|Enforce Topmost Kiosk Lock| Companion
```

### 3.1 Authoritative Formula for Remaining Session Time

The server determines the remaining session time via a single immutable calculation:

$$\text{RemainingSeconds} = \begin{cases} 
\max\left(0, \left\lfloor (\text{end\_time\_utc} - \text{NOW()}).\text{TotalSeconds} \right\rfloor\right) & \text{if } \text{status} = \text{'ACTIVE'} \\
\max\left(0, \left\lfloor (\text{end\_time\_utc} - \text{paused\_at\_utc}).\text{TotalSeconds} \right\rfloor\right) & \text{if } \text{status} = \text{'PAUSED'} \\
0 & \text{otherwise}
\end{cases}$$

- **No Client State Reliance**: The client workstation displays a local visual countdown solely for user experience. If the client clock drifts or is manipulated, the server's 1-second background worker overrides the client upon the next sync tick.
- **Expiry Detection**: `SessionTimerWorker` queries `SELECT id, device_id FROM gaming_sessions WHERE session_status = 'ACTIVE' AND end_time_utc <= NOW()`. It immediately transitions expired sessions to `COMPLETED` and dispatches `SessionExpired` to the target workstation over SignalR.

### 3.2 Resilience & Edge Case Recovery

| Edge Case / Failure Vector | System Behavior & Recovery Protocol |
|---|---|
| **Backend Server Restart** | Active and paused sessions reside in PostgreSQL. On boot, `SessionTimerWorker` loads all sessions with `session_status IN ('ACTIVE', 'PAUSED')`. If any session passed its `end_time_utc` while the server was down, it is immediately marked `COMPLETED` and a lock command is queued. For still-valid sessions, the exact `end_time_utc` remains authoritative and unchanged. |
| **Client Agent Restart / PC Reboot** | When the PC reboots, the Client Agent Windows Service connects to SignalR and sends `RegisterAgent`. The server inspects `gaming_sessions` for that `device_id`. If active, the server responds with `SessionResumePayload` containing exact server-computed remaining seconds. If no active session exists, the server commands the agent to lock. |
| **PostgreSQL Database Interruption** | The backend API Kestrel process maintains an in-memory thread-safe dictionary (`ConcurrentDictionary<Guid, ActiveSessionCache>`) of all active timers. If PostgreSQL is temporarily unreachable for 10-30 seconds, timer countdowns continue in RAM. Upon DB reconnection, buffered elapsed times and completions are flushed atomically. |
| **LAN Network Disconnection** | The Client Agent maintains an autonomous local watchdog timer initialized with `AllocatedRemainingSeconds`. If LAN connection drops, the client continues counting down locally. If the countdown reaches zero while offline, the station **locks automatically**. If disconnected for more than a configurable grace period (e.g. 3 minutes), the station locks for anti-theft security and waits for network restoration. |
| **Clock Tampering by Customer** | Customer changes local Windows clock from 2026 to 2020. The Client Agent uses `System.Diagnostics.Stopwatch` (hardware monotonic QPC timer) rather than `DateTime.Now` for local countdown, completely immunizing the client against Windows system clock manipulation. |

---

## 4. Windows Session 0 & Desktop Enforcement Architecture

### 4.1 Forensic Analysis of Draft Flaws
The draft implementation contained two severe architectural misunderstandings:
1. **`LockWorkStation()` Fallacy**: Calling the Win32 API `LockWorkStation()` invokes `LogonUI.exe` (the Windows lock screen). Microsoft provides **NO programmatic API to unlock `LockWorkStation`** from a background service or script. The only way to unlock Windows is physical keyboard entry of the Windows user account password or smart card. In a gaming cafe where users share a common Windows account (e.g., `Gamer`), locking the OS forces the cafe attendant to walk to the PC and type the password manually every time!
2. **Session 0 Isolation**: Since Windows Vista, all Windows Services run in **Session 0**. Interactive users run in **Session 1, Session 2, etc.** A process in Session 0 cannot display GUI windows, cannot show message boxes, and cannot intercept keyboard/mouse messages on the user desktop.

### 4.2 Proposed Dual-Process Production Architecture

GCMS implements a robust, two-tier architecture:

```mermaid
graph TD
    subgraph Session0["Session 0 (System Service Context)"]
        Service["GamingCafe.ClientAgent.exe<br/>(Windows Service - SYSTEM)"]
        ServiceState["Authoritative Client State Machine"]
        ServiceWatchdog["Companion Process Watchdog"]
    end

    subgraph Session1["Session 1+ (Interactive Gaming User Desktop)"]
        Companion["GamingCafe.LockScreen.exe<br/>(WPF Desktop Companion - Standard User)"]
        TopmostLock["Fullscreen Topmost Window<br/>(WS_EX_TOPMOST, Non-AltTab)"]
        FloatingHUD["Floating Gaming HUD<br/>(Remaining Time & Extension Button)"]
        KeyHook["Low-Level Keyboard Hook<br/>(WH_KEYBOARD_LL)"]
    end

    Service <-->|Local Authenticated Named Pipe| Companion
    ServiceWatchdog -->|Spawns via CreateProcessAsUser| Companion
    Companion --> TopmostLock
    Companion --> FloatingHUD
    Companion --> KeyHook
```

### 4.3 Key Components of the Desktop Enforcement Suite

1. **`GamingCafe.ClientAgent` (Session 0 Windows Service)**:
   - Runs with `NT AUTHORITY\SYSTEM` privileges.
   - Manages SignalR WSS connection to backend server.
   - Listens to Windows Terminal Services events (`WTSRegisterSessionNotification`).
   - Uses `WTSQueryUserToken(sessionId)` and `CreateProcessAsUser` with the token of the logged-in desktop user to launch `GamingCafe.LockScreen.exe` directly on the active desktop.
   - Monitors the companion process PID; if a customer attempts to kill `GamingCafe.LockScreen.exe` using Process Hacker, the service restarts it within 200 milliseconds.

2. **`GamingCafe.LockScreen` (Session 1+ Interactive WPF Kiosk Companion)**:
   - Runs in the user session with normal privileges.
   - Connects to the service via a secure Named Pipe: `\\.\pipe\GamingCafe_IPC_{SessionId}`.
   - **When Station is Locked (`AVAILABLE`, `CREATED`, `PAUSED`, `COMPLETED`)**:
     - Displays a borderless, full-screen, hardware-accelerated WPF window.
     - Sets window styles `WS_EX_TOPMOST` (always on top) and `WS_EX_TOOLWINDOW` (hidden from Alt+Tab).
     - Installs a low-level keyboard hook (`SetWindowsHookEx(WH_KEYBOARD_LL)`) blocking:
       - Windows Key (`VK_LWIN`, `VK_RWIN`)
       - Task Switching (`Alt + Tab`, `Alt + Esc`)
       - Start Menu (`Ctrl + Esc`)
       - Application Close (`Alt + F4`)
     - Disables Task Manager via standard Windows registry kiosk policy (`DisableTaskMgr = 1` in `HKCU\Software\Microsoft\Windows\CurrentVersion\Policies\System`).
   - **When Station is Unlocked (`ACTIVE`)**:
     - Topmost lock window hides immediately.
     - Replaced by a sleek, unobtrusive **Floating Gaming HUD** in the top-right corner of the desktop displaying remaining minutes, current customer name, and a one-click "Request 30m / 1h Extension" button.

3. **Administrator Maintenance Bypass (Emergency PIN)**:
   - On the lock screen, pressing `Ctrl + Alt + F12` opens an administrative login dialog.
   - Attendant enters the master admin PIN or credentials.
   - The lock screen temporarily minimizes for 10 minutes to allow administrative maintenance, driver updates, or game installations without requiring an active customer session.

4. **Gaming & Anti-Cheat Compatibility**:
   - The companion app is a pure standard Windows desktop window.
   - **Zero DLL Injection**: Does not inject into game binaries.
   - **Zero Graphics Hooking**: Does not hook DirectX, Vulkan, or OpenGL runtimes.
   - Completely transparent to anti-cheat systems: Easy Anti-Cheat (EAC), BattlEye, Riot Vanguard, and Tencent Anti-Cheat (PUBG/BGMI) operate without triggering false positives or integrity warnings.
