# Gaming Session Management Module – Architecture & Operations

## 1. Module Overview
The Gaming Session Management Module is the core business billing, lifecycle orchestration, and client authorization engine of the Gaming Cafe Management System (GCMS).

```
+-----------------------------------------------------------------------------------------+
|                               Gaming Session Lifecycle                                  |
+-----------------------------------------------------------------------------------------+

 AVAILABLE (Station Unlocked / Idle)
     |
     v
 SESSION CREATED (Customer info & pricing selected by Admin)
     |
     v
 PAYMENT VERIFIED (Recorded in Immutable Session Transaction Ledger)
     |
     v
 SESSION ACTIVE (Workstation Unlocked, Background Timer Started)
     | <-----------------------------------+
     v                                     |
 SESSION PAUSED (Screen Locked) ------> RESUMED (Timer adjusted)
     |
     +---> EXTENSION REQUESTED (Customer initiates from PC Overlay)
     |          |
     |          v
     |     ADMIN APPROVAL & PAYMENT (Extension Ledger Entry)
     |          |
     |          v
     |     TIMER EXTENDED (SignalR push to PC)
     |
     v
 SESSION COMPLETED (Duration elapsed or ended by Admin)
     |
     v
 PC RELEASED & LOCKED (Desktop locked, Station set back to AVAILABLE)
```

---

## 2. Server-Authoritative Session Timers
- All session calculations (`StartTimeUtc`, `EndTimeUtc`, `PausedAtUtc`) use server **UTC timestamps**.
- The `SessionTimerBackgroundService` continuously evaluates active session timers every 2 seconds.
- When an active session expires (`now >= session.EndTimeUtc`), the server automatically marks the session as `COMPLETED` and dispatches a secure `LOCK` command to the client PC.
- Active sessions survive server restarts and agent service restarts without losing customer time.

---

## 3. Duplicate Session Prevention
- A database-level partial unique index (`idx_single_active_session_per_device`) guarantees that only **one** active or paused session can exist on a PC at any time.
- The `GamingSessionService` also verifies device availability before opening any session.

---

## 4. Workstation Lock & Unlock Control
- Upon session activation: The server sends an `UNLOCK` command to the client agent.
- Upon session pause or completion: The server sends a `LOCK` command triggering `user32.dll!LockWorkStation` to ensure unauthorized play is prevented.
