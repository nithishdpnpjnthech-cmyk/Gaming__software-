# Session ordering contract (AF02)

Scope: how the Backend and the Client Agent agree on **which state of one gaming PC is the newest** when
events arrive late, twice, out of order, across a reconnect, an Agent restart, a transfer, or a Backend outage.

This document records the contract that is implemented and enforced today. It introduces **no wire change**:
the revision counters, the snapshot call and the Agent acceptance rule already ship in the 24 applied
migrations and in the current Agent. Any future change must stay compatible with section 8.

## 1. Who is the authority

1. **PostgreSQL is the only authority** for "does this PC have a paid entitlement right now". The state is
   decided inside one SQL statement (section 3), never from a notification and never from the Agent's memory.
2. **SignalR notifications are hints.** `SessionCreated`, `SessionStarted`, `SessionUpdated`, `SessionPaused`,
   `SessionResumed`, `SessionEnded`, `SessionExpired` carry no revision and the Agent never applies their
   content. A hint for this device and a non-empty session id makes the Agent bump an internal event counter and
   re-read the authoritative snapshot. A hint for another device, an empty id or a retired connection is dropped.
3. **The Agent's own record is a staleness guard, not a credential.** `%ProgramData%\GamingCafe\session-ordering.bin`
   (DPAPI, machine scope, bound to the local and backend device ids) can only make the Agent *refuse* an older
   snapshot. It can never unlock a PC: after a restart the Agent still has to obtain a current snapshot, and
   without the Backend the in-memory trusted deadline is gone, so the PC stays locked (zero extra grace).

## 2. Revision counters (Backend, `Scripts/Database/Scripts/13_*.sql`, `14_*.sql`)

| Counter | Stored in | Bumped by a trigger, in the same transaction as the change, when |
|---|---|---|
| `SessionRevision` | `gaming_sessions.session_revision` | `device_id`, `session_status`, `allocated_duration_minutes`, `start_time_utc`, `end_time_utc`, `actual_end_time_utc` or `paused_at_utc` of that session changes (start, pause, resume, extension, end, expiry, transfer). Price, notes and elapsed-time bookkeeping do not bump it. |
| `DeviceRevision` | `device_session_revisions.revision` | any session row that is inserted for the device, or whose `session_revision` changed, touches the device. A **transfer bumps both** the source and the destination device. |

* The upsert takes a row lock on the device counter and holds it until commit, so two changes of one PC commit
  in counter order. A sequence cannot promise that.
* The order is the pair **(DeviceRevision, SessionRevision)**, compared in that order. `SessionRevision` alone
  orders nothing across sessions, which is why a session that moves between PCs is ordered by the device counter.
* Wall-clock expiry of an ACTIVE session does not bump anything by itself. The snapshot simply stops returning
  the session, and the timer service writes the completed state (which bumps both counters).

## 3. The snapshot (`AgentHub.GetOrderedSessionSnapshot`, device JWT only)

Returns `OrderedSessionSnapshotDto { DeviceId, DeviceRevision, SessionRevision, Session, TemporarilyUnavailable }`.

* One `SELECT` joins `device_session_revisions` with the device's current session, so the counters and the row come
  from one MVCC snapshot and cannot disagree.
* `Session` is the device's **PAUSED** session, or its **ACTIVE** session whose end time is still in the future;
  otherwise `null` (idle) and `SessionRevision` is `0`.
* A device that is not approved (for example revoked), has no active, unexpired credential for the presented
  certificate, or is unknown gets `HubException("Device is not authorized.")`, never an idle answer.
* A database or timeout error returns `TemporarilyUnavailable = true`, never "no session".
* Completion locks (`SessionCompletionLockDto`) carry the device revision they were issued at. The Agent applies
  one only when a fresh snapshot of its own has the **same** device revision, no session, the same device and is
  not `TemporarilyUnavailable` (`AgentWorkerService.CanApplyCompletionLock`). It checks again if a hint arrived in
  between and once more after the lock reached the LockScreen. A newer state (for example a new session) wins over
  a late lock: the lock is acknowledged `CANCELLED` and the new session is unlocked through the normal rule.
  A snapshot older than the protected record acknowledges `REJECTED`.

## 4. Agent acceptance rule (`AgentWorkerService.IsOrderingCompatible`)

Let `P` be the protected record (or none) and `C` the snapshot just received. `C` is accepted when:

| # | Condition | Result |
|---|---|---|
| 1 | no record `P` | accept |
| 2 | `C.DeviceRevision < P.DeviceRevision` | **reject** (older) |
| 3 | same session as `P` and `C.SessionRevision < P.SessionRevision` | **reject** (older) |
| 4 | `C.DeviceRevision > P.DeviceRevision` | accept (newer) |
| 5 | equal device revision, same session, same status, same session revision | accept (exact duplicate, idempotent) |
| 6 | anything else at an equal device revision (different status, different session, different revision) | **reject** (conflicting content at one revision: corrupt or forged) |

A rejected snapshot is not applied and does not replace the record. The Agent locks with the reason
`Session state unavailable` and the next hint or reconnect asks again. An accepted snapshot is written to the
record **before** it is acted on, so a restart can never resurrect something the Agent had already moved past.

Applying an accepted snapshot: `ACTIVE` with time left → `UNLOCK`; `PAUSED` → `PAUSE`; anything else → `LOCK`.
A repeated snapshot of the session that is already unlocked becomes `TIMESYNC`, which updates the display but does
not reset the monotonic deadline.

Rule 6 deliberately does **not** allow `PAUSED → ACTIVE` at an unchanged revision. A resume always bumps both counters.
(An unused copy of the rule in `SessionSyncService` allowed it; it was deleted so there is a single implementation.)

## 5. The required behaviours, mechanism and proof

| Required behaviour | Mechanism | Proof |
|---|---|---|
| Delayed event cannot overwrite newer state | events are hints; every hint triggers a fresh snapshot read; rows 2, 3, 6 | `RealSignalR_AgentReconcilesStaleEventsAndReplayedOrderingWithCurrentSession` (delayed start/resume hint after a pause, delayed pause hint after a resume, hint for another device, hint on a retired connection); `SessionOrderingContractTests` rows `delayed-*` |
| Duplicate event ignored | rule row 5, `TIMESYNC` instead of a second `UNLOCK` | same integration test (four concurrent hints, no extra `UNLOCK`); `SessionOrderingContractTests.exact-duplicate` |
| Older start cannot reactivate a completed session | completion bumps both counters; an older `ACTIVE` snapshot has a lower device revision | integration test (stale hint after end); `SessionOrderingContractTests.delayed-start-after-completion` |
| Older pause cannot overwrite a newer resume | resume bumps both counters; rows 2 and 3 | integration test; `SessionOrderingContractTests.delayed-pause-after-resume` |
| Extensions are ordered | approval changes `allocated_duration_minutes` / `end_time_utc`, so it bumps both counters in its own transaction | `RealSignalR_ExtensionVersusExpiry_And_LostLifecycleNotifications_ReconcileSafely`; `SessionOrderingContractTests.extension-*` |
| A transfer cannot restore an obsolete entitlement | transfer bumps **both** devices; the source reads idle at the higher revision; a racing change makes the transfer itself fail with 409 (optimistic tokens on status, end time, updated-at and device) | integration test (transfer with an in-flight response dropped, transfer back); `ArenaActions_TransferRacingAnotherSessionChange_IsRejectedAsAConflictAndMovesNothing`; `SessionOrderingContractTests.transfer-*` |
| Correct after an Agent restart or reconnect | record loaded and checked before use; a restarted Agent still queries the server; wrong device, corrupt or half-written record → lock | integration test (restart with an older record, interrupted write, wrong-device record, corrupt record) |
| Offline recovery keeps zero extra grace | a transport failure keeps a session only while the IPC server's monotonic deadline for **that session** is valid; no deadline after a restart → lock; authorization and invalid-data errors never retain | `PostgreSql_PausedSession_RealIpcRestart_BackendOutage_And_InterruptedOrdering_PreserveBilling`; `AgentTests.RecoveryFailure_ExplicitAuthorizationAndInvalidStateFailClosed` |
| Billing never changes because of ordering | the Agent has no write path to sessions, invoices or payments | the billing and ledger snapshots asserted unchanged throughout the integration test |

## 6. Failure behaviour (every row fails closed)

| Situation | What the Agent does |
|---|---|
| snapshot older than the record, or conflicting at one revision | lock, `Session state unavailable`, nothing saved |
| ordering record unreadable, wrong device, bad format | lock, record not replaced until a valid snapshot is applied |
| Backend unreachable and no trusted deadline | lock |
| Backend unreachable and a trusted deadline for the same session | keep running until that deadline, then lock |
| `Device is not authorized` | lock immediately, no retention |
| `TemporarilyUnavailable` | treated like unreachable, never as "no session" |

## 7. Operator procedures

**Restoring an older database backup while PCs keep running.** The restored counters can be lower than the
Agents' records. Every Agent then rejects snapshots (rule 2) and keeps its PC locked; this is deliberate, an
older state must not unlock a PC. After the restore, on each affected PC:

1. stop the `GamingCafeClientAgent` service (elevated PowerShell);
2. move `%ProgramData%\GamingCafe\session-ordering.bin` to a backup folder (do not delete it, keep it for the incident record);
3. start the service. The first snapshot is accepted as rule 1 and the record is rebuilt.

Do this only after the restore is final: removing the record removes the staleness guard for that PC until
the next snapshot. It cannot grant time, because the entitlement still comes from the restored database.
Prefer restoring into a new database and cutting over during a maintenance window with PCs locked.

**A single PC stuck on `Session state unavailable`.** Check the Agent log for `older than the protected ordering
record`; if the Backend was restored or replaced, use the procedure above. Any other cause (authorization, TLS,
outage) is reported with its own message.

## 8. Rules for future changes (compatibility)

* Counters only move up and only inside the transaction that changes the session. Never reset, renumber or
  re-seed `session_revision` or `device_session_revisions` outside a documented restore.
* Add fields to `OrderedSessionSnapshotDto` only as optional additions. An older Agent must keep working, and
  a newer Agent must treat a missing field as "not provided" and fail closed, not as zero.
* Notifications stay advisory. If revision stamps are ever added to them they may only let the Agent **skip**
  a pointless re-read; they must never let an event apply state by itself.
* Any new column that changes entitlement (time, status, device) must be added to the trigger in
  `13_session_revision.sql` in the same migration that adds the column. The tests in
  `Backend/Tests/IntegrationTests` assert the counters; extend them with the new column.
* The Agent rule has exactly one implementation (`AgentWorkerService.IsOrderingCompatible`). Do not copy it.

## 9. Known limits

* A hint is answered by one round trip. During that window the previous state stands, bounded by the existing
  monotonic deadline.
* A DPAPI file cannot detect that an older, valid copy of itself was put back. That is acceptable only because the
  record is a guard and never a credential (section 1, item 3).
* The 10 second snapshot timeout and the 5 second command timeouts are not ordering mechanisms and are not changed here.
* Hardware proof (two physical PCs, real network loss) is pending; see the acceptance checklist.
