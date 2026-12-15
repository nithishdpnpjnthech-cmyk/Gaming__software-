# GCMS Maintenance Mode fix report

Date: 15 December 2026. Applies to the work after release 1.0.2-rc13 (built as 1.0.2-rc14, see the update test report).

**What was and was not checked.** Everything below was checked by automated tests, by read-only inspection of the live database, and against a simulated PC on an isolated server. **Nothing was tested on PC-04 itself.** Where a physical result is needed it is marked *awaiting physical confirmation*.

## What the operator saw on PC-04

- The dashboard showed PC-04 in Maintenance and kept showing it. Pressing Enter maintenance again looked like it worked each time.
- Update client failed, and the operator concluded that Maintenance Mode was broken.

## What the live data showed (read-only)

PC-04 (`pc-04`, hostname DESKTOP-G099MGL) on 15 December 2026:

| Fact | Value |
|---|---|
| Client Agent version on PC-04 | **1.0.2.12 (RC12)**, not RC13 |
| `is_maintenance` / `maintenance_until_utc` | true / **empty** (no end time) |
| Observed kiosk state | LOCKED |
| Enter maintenance commands that day | 7, all recorded SUCCEEDED within 11 minutes |
| Exit maintenance commands that day | 2, both SUCCEEDED |
| Update client | 1 command, FAILED: "Update download returned HTTP 404" |

The server log had no errors for PC-04.

## Root causes

1. **The RC12 Agent reported success without confirmation.** `TryEnterRemoteMaintenanceAsync` returned true as soon as it had published the state. The Lock Screen was never asked to confirm. (The RC13 source already waits for the Lock Screen; PC-04 was still on RC12.)
2. **The server stored maintenance with no end.** On SUCCEEDED it set `IsMaintenance = true` and `MaintenanceUntilUtc = null`. A null end means "unbounded", and the timeout service only expires maintenance that has an end. So the dashboard showed Maintenance forever.
3. **The heartbeat never reported remote maintenance.** Only the local emergency maintenance end time was sent, so the server could not learn that the lease had ended.
4. **Duplicate Enter was allowed.** Seven presses created seven "successful" commands.
5. **Update client could never have worked** (a separate cause, see the update report): the server had no package hosting, the dashboard asked the operator to type a URL and a hash, and PC-04 was shown a made-up address (`https://ROOPESH:5022/updates/...`).

## Fixes

| Area | Change | Files |
|---|---|---|
| Agent | Enter maintenance reports SUCCEEDED only after the Lock Screen confirmed it. The result carries `confirmedByLockScreen` and the lease end `expiresAtUtc`. | `Client/Agent/Commands/CommandExecutor.cs`, `Client/Agent/LockScreen/LockScreenIpcServer.cs` |
| Agent | The heartbeat reports the later of the local and the remote maintenance end time, so the server always knows the real end. | `Client/Agent/Agent/HeartbeatService.cs` |
| Server | A new rule decides the end of the lease: the Agent's end time, kept between 1 minute and 4 hours from now; 30 minutes if none is given. A maintenance record without an end can no longer be created. | `Backend/Services/MaintenanceLease.cs`, `Backend/Services/Services.cs` |
| Server | Enter maintenance is refused (HTTP 409, plain message) when the PC is already in maintenance. | `Backend/Services/Services.cs`, `Backend/Controllers/DeviceControllers.cs` |
| Dashboard | The Enter maintenance button is disabled for a PC that is already in maintenance, with the reason as its tooltip. Exit maintenance stays available. Colors unchanged. | `Frontend/AdminDashboard/src/features/device-operations.tsx` |

No second maintenance implementation was added. The existing commands, journal, lease and Lock Screen path are used.

## How each requirement is met

| Requirement | Result |
|---|---|
| Only authorized users | Unchanged: ADMIN and SUPER_ADMIN roles; STAFF cannot manage. |
| No active paid session | Unchanged and covered by tests (refused by server and by Agent). |
| No conflicting command | Unchanged (`CommandConflicts`); Exit maintenance while Enter is in flight stays refused. |
| Delivered and confirmed | SUCCEEDED now means the Lock Screen entered maintenance. Queued, dispatched and acknowledged are shown as such, never as success. |
| Persistence | Maintenance ends at the lease end (default 30 minutes, at most 4 hours) and the Agent heartbeat reports it. What happens when the Agent or Windows restarts during maintenance was not changed in this work and was not tested on hardware. The server still ends the record at the lease end. |
| Duplicate presses | Refused with a clear message (30 of 30 in the latency run). |
| Network loss | The Agent journal replays an unresolved outcome after reconnect (existing tests, unchanged). |
| Exit maintenance | Restores the Lock Screen. Verified by automated tests with the real Lock Screen state machine over the real local pipe. Repeated cycles: 30 enter and 30 exit in the latency run, none lost. |
| Emergency recovery password focus | Not changed in this work. The earlier fix (focus held, Enter and Escape work, Show password) is still covered by its tests, which pass. *Awaiting physical confirmation on PC-04.* |

## Tests

| Suite | Result |
|---|---|
| Server unit tests | 484 passed, 0 failed (includes new lease and conflict tests) |
| Security tests | 29 passed |
| Client tests | 602 passed, 4 skipped (existing skips), includes new maintenance lease assertions |
| Dashboard tests | 529 passed (includes the "already in maintenance" button test) |

## What the operator must do for PC-04

1. **Restart the server** so it uses the new code (no database change is needed for this work).
2. On the dashboard, press **Exit maintenance** for PC-04. The stale record is cleared by a normal, audited command, not by editing the database. It will also end by itself 30 minutes after the next Enter, or when RC13/RC14 reports its lease.
3. **Install the new Client Setup on PC-04 once, by hand** (as administrator, no uninstall). PC-04 runs RC12, which cannot confirm maintenance and cannot update itself.
4. Then test Enter maintenance and Exit maintenance on PC-04 using the checklist in the PC-04 live test report.

## Not done / blocked

- Physical test of Enter and Exit maintenance on PC-04: **awaiting physical confirmation**.
- Maintenance surviving a Windows restart on PC-04: **awaiting physical confirmation**.
