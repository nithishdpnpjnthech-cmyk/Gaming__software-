# J03 - Handle pause, reconnect and final timer state

Jira: J03 sub-task (Jagadesh), due 7 Dec 2026.

Branch: Dev-jag. Date: 7 Dec 2026. Builds on commit `6356c45` (timer sync) and [J03_Timer_Binding_Evidence.md](J03_Timer_Binding_Evidence.md).

## Requirements

| # | Requirement | Where |
| --- | --- | --- |
| 1 | Timer resumes correctly | On resume, the timer restarts from the server's frozen `remainingSeconds`, so no time is lost or added (`src/services/session-clock.ts`). |
| 2 | Sync after browser refresh and SignalR reconnect | A refresh loads `/api/sessions/active` and counts from `remainingSeconds`. After a SignalR reconnect, the floor and Session Manager reload the server state (`live.ts`). |
| 3 | No duplicate or conflicting timer maths | All admin timers use one rule. `endTimeUtc` is only used to show the end time of finished sessions. The old browser-only pause/resume/extend maths was removed in `6356c45`. |
| 4 | Remove completed and expired sessions when the backend confirms | A session the server no longer lists in `ActiveSessionsUpdated` leaves both views at once, and the "ending soon" warning clears. |
| 5 | Meaningful errors when updates fail | **Changed in this commit**, see below. |
| 6 | Coordinate with Karthik and Roopesh | See "Contract notes" below. |

### Changed in this commit (requirement 5)

Before: with the API down, a failed pause only said "The server returned an error." The floor said "Check your permissions and station state" even when the server could not be reached.

- `src/services/api-error.ts`: 502/503/504 with no server message now reads "Can't reach the server". That is what a proxy or gateway in front of the API returns when the API is down. New `sessionActionError` names the action: "Could not pause the session. Can't reach the server."
- `src/pages/SessionsPage.tsx`: start, pause, resume, extend, end and extension review failures use it.
- `AdminDashboard/src/services/live.ts`: floor session actions use it, and say "Can't reach the server" instead of the permissions text when there is no response.
- `vite.config.ts` (dev only): when the API is not running, the dev proxy answers 502 like a real gateway instead of an empty 500.
- New `src/services/api-error.test.ts`.

## Live check on two test PCs

Local backend on the test PostgreSQL (`gcms_j02_evidence`, never the real database). PC-01 and PC-02 run the test agent: certificate login, `/hubs/agent`, heartbeats, and a log of every session event received. PC-02 was taken out of maintenance for this run. Two browser tabs: Session Manager and Gaming Floor (cards). The server value is from `GET /api/sessions/active` at the same moment.

| Check | Session Manager | Gaming Floor | Server / Agent | Result |
| --- | --- | --- | --- | --- |
| Start PC-01 60 min | 00:59:48 | 00:59:49 | server 00:59:48 | Pass |
| Pause 15:03:09 | 00:59:40 after 2 s and still after 10 s, PAUSED | - | agent `SessionPaused` 3580 s (00:59:40) | Pass |
| Resume 15:03:19 | 00:59:40, then 00:59:35 6 s later | 00:59:35 | server 00:59:34, agent `SessionResumed` 3580 s | Pass |
| Refresh while paused | 00:59:28 before and 5 s after reload | 00:59:28 after reload | server 00:59:28 PAUSED | Pass |
| Refresh while active | 00:59:26 at 15:03:54, 00:59:17 at 15:04:03 (9 s later, 9 s less) | - | server 3556 s (00:59:16) | Pass |
| API down, pause clicked | "Could not pause the session. Can't reach the server." Timer stays ACTIVE (last server state), feed Reconnecting | "Can't reach the server" + Retry | - | Pass (after fix) |
| API back, SignalR reconnect | Connected 6 s after the API was up; 00:54:49 | 00:54:40 | server 00:54:48 / 00:54:39; agent 3290 s | Pass |
| Session kept running while API was down | 00:56:14 after restart | - | server time-based, not reset | Pass |
| Expiry PC-02 (1 min) | counted to 00:00:00 at 15:09:48, "Station available" at 15:09:49, warning gone | "Available / No session" at 15:09:49 | agent `SessionExpired` 15:09:48 | Pass |
| Pause again (two PCs) | PC-01 PAUSED 00:53:16, PC-02 available | same | agent 3196 s (00:53:16) | Pass |
| Resume after 16 s | 00:53:13 4 s after resume | - | agent `SessionResumed` 3196 s | Pass |
| End PC-01 (completed) | "No active sessions." at once | both PCs "Available / No session", no timers | agent `SessionEnded` 15:10:23 | Pass |

No console errors on the final page loads of either tab.

Notes from the run:
- The floor goes back to the Floor Plan view after its error screen (the view choice is not kept). Data and counts were correct.
- My test agent does not auto-reconnect, so it was restarted after the API restart. The real Client Agent uses automatic reconnect and also polls `GetOrderedSessionSnapshot` after every heartbeat, so it re-syncs on its own.
- Reloading the admin page while the API is down still logs out (`AuthContext` clears the token on any `/auth/me` failure). Same as noted in J02, not changed here.

Screenshots (`J03_Part2_Evidence/`):

| File | Shows |
| --- | --- |
| `01_api_down_session_manager_error.jpg` | "Could not pause the session. Can't reach the server.", feed Reconnecting |
| `02_api_down_floor_error.jpg` | Floor: "Can't reach the server" + Retry |
| `03_two_pcs_pc2_expired_pc1_paused_session_manager.jpg` | PC-02 available after expiry, PC-01 PAUSED 00:53:16 |
| `04_two_pcs_pc2_expired_pc1_paused_floor.jpg` | Same on the floor |
| `05_completed_removed_session_manager.jpg` | After End: "No active sessions." |
| `06_completed_removed_floor.jpg` | After End: both PCs Available, "No active sessions on 3 PCs." |
| `agent_events.txt` | Start, pause, resume, end and expiry events received by both test agents |

## Tests

| Check | Result |
| --- | --- |
| Admin typecheck + production build | Pass |
| Vitest | 172/172 pass (2 new in `api-error.test.ts`) |
| dotnet test | 254 pass (no backend change in this commit) |

## Contract notes

**For Karthik (backend events)**, as the admin and agent use them now:

| Event | Group | Payload | When |
| --- | --- | --- | --- |
| `ActiveSessionsUpdated` | `AdminDashboard` | `GamingSessionDto[]` (all ACTIVE and PAUSED) | Every 2 s, plus one empty list after the last session ends. Admin counts from `remainingSeconds` and treats a missing session as finished. |
| `SessionStarted` / `SessionPaused` / `SessionResumed` | `device_{id}` | `ClientSessionNotificationDto` | On each action |
| `SessionUpdated` | `device_{id}` | `ClientSessionNotificationDto` | Every 2 s, and now also right after an extension is saved (`6356c45`) |
| `SessionEnded` / `SessionExpired` | `device_{id}` | `ClientSessionEndedNotificationDto` | Once, on end or expiry |

Please confirm: (1) the extra `SessionUpdated` after extend is fine, (2) `remainingSeconds` in `ActiveSessionsUpdated` stays the source of truth (admin no longer reads `endTimeUtc` for live sessions), (3) the empty list after the last session stays.

**For Roopesh (Client Agent)**: no agent change was needed. The agent re-reads `GetOrderedSessionSnapshot` on connect, on each session event and after every heartbeat, so a missed `SessionEnded` during a disconnect is picked up after reconnect. Please check on the real PCs: lock screen time matches the admin after extend, pause, resume and reconnect.

## Still to do

- Same run on two physical PCs with the real Client Agent.
