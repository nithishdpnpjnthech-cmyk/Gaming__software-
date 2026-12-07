# J03 - Bind Gaming Floor and Session Manager to authoritative timer updates

Jira: J03 sub-task (Jagadesh), due 7 Dec 2026.

Branch: Dev-jag. Date: 7 Dec 2026. Code: commit `6356c45` ("Sync session timers between admin and client agent"). Design and tests: [Session_Timer_Sync_Evidence.md](Session_Timer_Sync_Evidence.md).

## Requirements

| # | Requirement | Done in |
| --- | --- | --- |
| 1 | Active session API in Gaming Floor and Session Manager | Both load `/api/sessions/active`. Timers count from the server `remainingSeconds`, not `endTimeUtc` and the browser clock (`src/services/session-clock.ts`, `AdminDashboard/src/services/live.ts`, `src/pages/SessionsPage.tsx`). |
| 2 | Subscribe to SignalR session updates | `ActiveSessionsUpdated` (server sends every 2 s) patches both views. One handler per event per view, removed on unmount. After a reconnect, both reload the server state. |
| 3 | Remaining time updates right after an extension | Both views take the new time from the extend response refresh and the next push. The backend also sends `SessionUpdated` to the PC as soon as the extension is saved. |
| 4 | Timer stops when paused | Paused sessions show the server's frozen `remainingSeconds` in both views. |

## Acceptance: start and extend, both admin views from backend data

Setup: local backend on the test PostgreSQL (`gcms_j02_evidence`, never the real database), admin frontend from the same checkout, and the test agent for PC-01 and PC-02 (certificate login, `/hubs/agent`, heartbeats). Two browser tabs were open: Session Manager (tab A, where all actions were done) and Gaming Floor cards (tab B, never touched or reloaded). The server value is from `GET /api/sessions/active` at the same moment.

| Step | Session Manager (tab A) | Gaming Floor (tab B, no reload) | Server | Agent (PC-01) |
| --- | --- | --- | --- | --- |
| Before | PC-01 "Station available" | PC-01 Available / Online / No session | no active session | - |
| Start 60 min, 14:58:15 | 00:59:58, ACTIVE, 60m, ₹60 | 14:58:22: In Use / Active / J03 Test / 00:59:53 | 00:59:53, ACTIVE, 60m | `SessionStarted` 3600 s at 14:58:15 |
| Extend +30 min, 14:58:36 | 00:59:39 before, 01:29:39 1 s later, 90m, ₹90 | 14:58:38: 01:29:37 | 01:29:37, 90m, ₹90 | `SessionUpdated` 5379 s (01:29:39) at 14:58:36 |
| Same moment | 01:29:33 | 01:29:33 | - | - |
| Pause, 14:58:50 | 01:29:25 after 2 s and still 01:29:25 after 7 s, PAUSED | Paused / 01:29:25, same 4 s later | 01:29:25 PAUSED | `SessionPaused` 5365 s (01:29:25), stays 5365 |
| End (clean up) | "No active sessions." | - | - | `SessionEnded` |

No console errors on the Gaming Floor tab. The Session Manager tab only had connection errors from the first load, before the backend was running.

Screenshots (`J03_Evidence/`):

| File | Shows |
| --- | --- |
| `01_before_session_manager.jpg` | No active sessions, PC-01 available |
| `02_before_floor.jpg` | PC-01 Available, No session |
| `03_started_session_manager.jpg` | J03 Test, ACTIVE, 00:59:48, 60m, ₹60 |
| `04_started_floor.jpg` | PC-01 In Use, Active, 00:59:49 (no reload) |
| `05_extended_session_manager.jpg` | 01:29:33, 90m, ₹90 |
| `06_extended_floor.jpg` | 01:29:33 (no reload) |
| `07_paused_session_manager.jpg` | PAUSED, 01:29:25 |
| `08_paused_floor.jpg` | Paused, 01:29:25 |
| `agent_events.log` | Every session event the test agent received, with time |

## Tests

Admin typecheck and build pass, Vitest 170/170, dotnet test 254 pass (details in [Session_Timer_Sync_Evidence.md](Session_Timer_Sync_Evidence.md)).

## Still to do

- Same check on two physical PCs with the real Client Agent (Roopesh).
- Karthik to confirm the extra `SessionUpdated` after extend (same payload as the 2 s tick).
