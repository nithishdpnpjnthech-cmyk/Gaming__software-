# 05 — Business Logic & End-to-End Workflow Audit

**Audit Date**: 2026-11-30  
**Scope**: Complete code-level trace of all 20 operational workflows, state transitions, race conditions, and financial invariants.

---

## 1. End-to-End Workflow Verification Table

| # | Workflow | Trace Verdict | Critical Gaps / Race Conditions Found |
| :- | :--- | :---: | :--- |
| 1 | **Device Registration & Approval** | `PASS` | `DeviceService.RegisterDeviceAsync` -> `ApproveDeviceAsync` updates device + credential + audit log. No rate limiting on `/register`. |
| 2 | **Device Connection & Heartbeat** | `PASS` | `AgentWorkerService` connects to `/hubs/agent`, `AgentHub.SendHeartbeat` records heartbeat & updates `device_status`. |
| 3 | **PC Going Offline** | `PASS` | `DeviceTimeoutBackgroundService` detects `LastSeenAt < now - 15s`, logs `TIMEOUT`, broadcasts `DeviceStatusChanged`. Active session timer continues running (no auto-pause policy configured). |
| 4 | **PC Reconnecting** | `PARTIAL` | SignalR auto-reconnects, `OnConnectedAsync` logs `CONNECTED`. **Gap**: Does not push missed `DeviceCommands` or current active session state to the Agent upon reconnection. |
| 5 | **Admin Starting a Session** | `DEFECTIVE` | 1. Fails on PostgreSQL due to inserting into `session_transactions` view.<br>2. `DispatchCommandAsync(..., "UNLOCK", ...)` fails PostgreSQL `CHECK` constraint.<br>3. `DeviceCommandService` does **not** push `"ReceiveCommand"` via SignalR, and `GamingSessionService` does **not** emit `"SessionStarted"` via SignalR.<br>4. **Result**: PC never unlocks. |
| 6 | **Customer Session Starting** | `PARTIAL` | `CustomerId` linkage works in API/DB, but no API controller or frontend UI exists to create/select registered customers. |
| 7 | **Session Pause & Resume** | `DEFECTIVE` | Timer math (`EndTimeUtc.AddSeconds(pauseDurationSeconds)`) is accurate. **Defect**: Neither `SessionPaused`/`SessionResumed` nor `LOCK`/`UNLOCK` SignalR events are sent to the PC! |
| 8 | **Session Extension Request** | `DEFECTIVE` | `AgentHub.RequestSessionExtension` does not check `session.DeviceId == authenticatedDeviceId` (cross-PC spoofing risk). Partial unique index prevents duplicate `PENDING` requests at DB level. |
| 9 | **Admin Approving Extension** | `DEFECTIVE` | Updates session duration & `EndTimeUtc`, creates `SessionInvoice` + `SessionPayment` (good), then crashes on PostgreSQL inserting into `session_transactions` view. Does not notify PC via SignalR (`SessionUpdated` only arrives within 2s via background loop). |
| 10 | **Session Expiration** | `DEFECTIVE` | `SessionTimerBackgroundService` marks session `COMPLETED`, logs `SESSION_EXPIRED`, calls `DispatchCommandAsync(..., "LOCK")`, **but `DispatchCommandAsync` never pushes over SignalR, and `SessionExpired` is never emitted to the PC!** |
| 11 | **Session Cancellation & Refund** | `DEFECTIVE` | **Double-Refund Bug**: `CancelSessionAsync` does not check if `session.SessionStatus == SessionStatuses.Cancelled`, allowing repeated calls to issue multiple full refunds! |
| 12 | **Session Termination (`EndSessionAsync`)** | `DEFECTIVE` | Marks `COMPLETED` and logs `SESSION_TERMINATED`, but `LOCK` command is never pushed via SignalR to the Agent. |
| 13 | **PC Locking & Unlocking** | `BROKEN` | `CommandExecutor.Lock` calls Win32 `LockWorkStation()` from Session 0 (fails); `Unlock` is a no-op; Kiosk lock screen app does not exist. |
| 14 | **Backend Restart During Active Session** | `PASS` | `EndTimeUtc` is persisted in PostgreSQL; `SessionTimerBackgroundService` resumes monitoring on startup. |
| 15 | **Agent Restart During Active Session** | `PARTIAL` | Windows Service restarts in 5–30s (`sc.exe failure`), re-authenticates, and receives `SessionUpdated` within 2s — **except** `_activeSessionId` is lost until `SessionUpdated` arrives, and no lock screen exists to enforce state. |
| 16 | **LAN Disconnection During Active Session** | `NOT IMPLEMENTED` | No offline grace period or local cached `EndTimeUtc` enforcement exists in `AgentWorkerService.cs`. |
| 17 | **Duplicate Session Start Requests** | `PASS` | Protected by application check (`GetActiveSessionForDeviceAsync`) AND PostgreSQL partial unique index `uq_single_active_session_per_device`. |
| 18 | **Duplicate Payment Requests** | `PARTIAL` | `SessionPayment.IdempotencyKey` has a `UNIQUE` DB constraint, **but** `StartSessionAsync` and `ExtendSessionAsync` generate `Guid.NewGuid()` on the server instead of accepting a client-provided idempotency key from the request DTO! Network retries by the Admin UI still create duplicate payments/invoices. |
| 19 | **Refund Processing** | `DEFECTIVE` | Refund creates credit note (`CN-...`) and negative `SessionPayment` (`-session.TotalAmount`). Missing: guard against double-cancellation, partial refund validation, and `session_transactions` view insert crash. |
| 20 | **Invoice Generation** | `PARTIAL` | `SessionInvoice` rows are generated in DB (`INV-...`, `CN-...`), **but** `ApplyDiscountAsync` never creates/updates an invoice or `SessionPayment`, and no API endpoints exist to fetch/print invoices. |

---

## 2. Specific Financial & Operational Risk Analysis

- **Double Billing / Duplicate Payments**: Because `StartSessionRequestDto` and `ExtendSessionRequestDto` lack a client-supplied `IdempotencyKey`, clicking "Confirm" twice during a slow network response creates two extension charges (or two `SessionPayment` rows).
- **Double Refund**: Calling `POST /api/sessions/{id}/cancel` twice on the same session issues two full negative `SessionPayment` entries.
- **Unpaid Sessions Treated as Paid**: `StartSessionAsync` unconditionally hardcodes `PaymentStatus = PaymentStatuses.Paid` (`Services.cs:968`) regardless of actual payment gateway confirmation.
- **Partial State Corruption**: `StartSessionAsync`, `ExtendSessionAsync`, `CancelSessionAsync`, and `ReviewExtensionRequestAsync` perform 4–6 sequential `SaveChangesAsync()` calls with **no `BeginTransactionAsync()`**. A failure mid-way leaves an orphaned `GamingSession` without an invoice/payment or an `APPROVED` extension request without extended time.
- **Discount Integrity Bypass**: `ApplyDiscountAsync` (`Services.cs:1469-1495`) accepts negative `DiscountAmount` (increasing price) or discounts exceeding `BaseAmount`, does not recalculate `TaxAmount`, and does not record a `SessionPayment` adjustment.
- **PC Remaining Permanently Locked / Unlocked**: Because Kiosk UI does not exist and `LOCK`/`UNLOCK` SignalR delivery is broken, PCs remain permanently unlocked in their current Windows session regardless of billing state.
