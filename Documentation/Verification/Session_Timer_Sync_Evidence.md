# Real-time session timer sync (Admin Dashboard and Client Agent)

Branch: Dev-jag. Date: 7 Dec 2026. Owner: Jagadesh.

## Problem

Every admin timer (Gaming Floor, Session Manager, Overview, warnings) showed `endTimeUtc - browser clock`. If the counter PC's clock differs from the server, the admin shows a different time than the Client Agent, which counts the server's `remainingSeconds`. Extend also only reached the PC on the next 2 s timer tick.

## Changes

| Area | Change |
| --- | --- |
| `src/services/session-clock.ts` (new) | One timer rule for all admin screens: count down from the server's `remainingSeconds` from the moment it was received. Paused sessions stay frozen at the server value. A reload or push that differs only by network delay (1 s or less) keeps the timer on screen, so it never jumps back. |
| `AdminDashboard/src/services/live.ts` | Gaming Floor data uses `remainingSeconds`, not `endTimeUtc`. `ActiveSessionsUpdated` (every 2 s) now patches the timers in place, so pause, resume and extend show without a page refresh. A session the server no longer lists is shown as ended at once and a reload is asked for. After a SignalR reconnect, the floor and Session Manager reload the server state. Session actions also refresh the Session Manager. |
| `src/pages/SessionsPage.tsx` (Session Manager) | Same timer rule. The 2 s push patches the list (extend, pause, resume, end show at once, completed or expired sessions drop out) instead of only asking for a reload. |
| `shared-ui/src/ui.tsx` `SessionTimer` | Reads the time at render, so fresh server data never shows one second extra. |
| `AdminDashboard/src/services/sessions.ts` | Removed the old browser-only `pauseSession`, `resumeSession` and `extendSession` timer maths (not used by live screens any more). |
| Backend `ExtendSessionCoreAsync` | After the extension is saved, sends `SessionUpdated` with the new remaining time to `device_{id}` straight away (manual extend and approved extension requests). Before, the PC waited for the next timer tick. |

SignalR subscriptions: the live feed (`useLiveUpdates`) and the Session Manager each add one handler per event and remove it on unmount. A test checks that mounting twice still leaves one handler per event and that unmount removes them all.

Errors: failed pause, resume, extend and end show the server message (Session Manager alert, floor toast). When SignalR is down, the app shows "Live updates are unavailable" and keeps refreshing through the API.

## Tests

| Check | Result |
| --- | --- |
| Admin typecheck + production build | Pass |
| Vitest | 170/170 pass |
| dotnet test (Api 107, Security 12, Agent 69, Integration 66) | 254 pass |

New or changed tests:
- `src/services/session-clock.test.ts`: counts from `remainingSeconds`, not `endTimeUtc`. Refresh does not reset or extend. Pause freezes, resume and extend re-anchor, completed drops out.
- `live.events.test.ts`: the 2 s push follows server time when the browser clock is 5 min off. Pause, resume, extend and end are applied from the push. One handler per event, removed on unmount. Reconnect reloads session state.
- `BillingAndSessions.test.tsx`: Session Manager shows 30:00 when the server says 30 min and `endTimeUtc` says 40 min. A push from another screen applies extend, pause and end with no refresh.
- `SessionPricingAndLifecycleTests.Extend_SendsNewRemainingTimeToThePcRightAway`: extend sends `SessionUpdated` with the new time to `device_{id}`.

## Live check (local test backend, one PC)

Local backend on the test PostgreSQL (`gcms_j02_evidence`, never the real database). The test agent signs in with its certificate, joins `/hubs/agent` and prints every session event it receives, the same events the Client Agent handles.

| Step | Admin (Session Manager) | Agent received |
| --- | --- | --- |
| Start state | 00:39:02 at 14:41:00 | 2339 s (00:38:59) at 14:41:03 |
| Extend +30 min, clicked 14:41:19 | 01:08:43 at 14:41:20 | `SessionUpdated` 4123 s (01:08:43) at 14:41:19 |
| Pause, clicked 14:41:27 | 01:08:35, still 01:08:35 5 s later, PAUSED | `SessionPaused` 4115 s (01:08:35), stays 4115 |
| Resume, clicked 14:41:37 | 01:08:30 at 14:41:42 | `SessionResumed` 4115 s, then 4111 s at 14:41:41 |
| Browser refresh | 01:08:26 before, 01:08:21 5 s after (no reset, no extra time) | - |
| Backend stopped and started | Reconnecting, then Connected at 14:42:21; 01:07:45 vs server 01:07:44 | - |
| Gaming Floor card | 01:07:18 vs server 01:07:18 | - |
| End, clicked 14:43:01 | "No active sessions." | `SessionEnded` at 14:43:02 |

No new console errors on the page after load (errors listed were from before the backend was started).

## Still to do

- Run it on two physical PCs (admin PC and gaming PC with the real Client Agent).
- Karthik (backend contracts): confirm the extra `SessionUpdated` after extend is fine. Payload is the same `ClientSessionNotificationDto` as the 2 s tick.
- Roopesh (Client Agent): the agent already handles `SessionUpdated`, so no agent change is needed. Please check the lock screen shows the new time right after an extend.
