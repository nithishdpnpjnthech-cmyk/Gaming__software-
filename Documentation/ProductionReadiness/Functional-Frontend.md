# Frontend functional results

Headless Edge exercised Vite at localhost:4173 against the live API. Each route case checks navigation and a rendered marker. Sign-in used the isolated seed account. The connected indicator followed completion of the SignalR connection. The responsive check mounted the floor at 390 px. Initial navigation timeouts and incorrect heading locators were resolved by waiting for DOM readiness and asserting the actual empty-state text. There were zero uncaught page exceptions on the final run.

| Browser scenario | Result |
| --- | --- |
| Staff anonymous route redirects to login | PASS |
| Staff real login | PASS |
| Staff SignalR connected UI | PASS |
| Staff route / | PASS |
| Staff route /dashboard | PASS |
| Staff route /floor | PASS |
| Staff route /floor/unknown | PASS |
| Staff route /sessions | PASS |
| Staff route /members | PASS |
| Staff route /members/unknown | PASS |
| Staff route /billing | PASS |
| Staff route /bookings | PASS |
| Staff route /food | PASS |
| Staff route /games | PASS |
| Staff route /tournaments | PASS |
| Staff route /staff | PASS |
| Staff route /reports | PASS |
| Staff route /settings | PASS |
| Staff route /settings/offers | PASS |
| Staff route /notifications | PASS |
| Staff route /cash-drawer | PASS |
| Staff route /expenses | PASS |
| Staff route /audit | PASS |
| Staff route /help | PASS |
| Staff route /design-system | PASS |
| Staff route /display | PASS |
| Staff route /missing-route | PASS |
| Mobile floor mounts at 390px | PASS |
| Operations login | PASS |
| Operations route / | PASS |
| Operations route /sessions | PASS |
| Operations route /customers | PASS |
| Operations route /devices | PASS |
| Operations route /approvals | PASS |
| Operations route /commands | PASS |
| Operations route /users | PASS |
| Operations route /roles | PASS |
| Operations route /audit-logs | PASS |
| Operations route /security-policies | PASS |
| Operations route /security-events | PASS |
| Operations route /settings | PASS |
| Browser uncaught exceptions | PASS |

The staff dashboard merges live devices, sessions and customers with browser-local data. Source review found the local read/write path in `AdminDashboard/src/services/cafe.ts` and the server overlay in `services/live.ts`. Bookings, food/inventory, games, tournaments, memberships, expenses and other operational views can render even when server persistence is absent. Their browser routes passed the smoke cases. Their forms, browser-local reload behavior, and multi-user consistency are **NOT TESTED**. Server-backed cases marked **NOT IMPLEMENTED** are listed in the scope report.

Independent logout, browser write workflows, fine-grained error/loading/empty states, authenticated link navigation, screen-by-screen mobile layout, and client response to live device status changes remain **NOT TESTED**. A protected direct URL and both sign-in flows were executed.
