# Responsive UI and frontend regression: evidence

Date: 9 Dec 2026 · Branch: `Dev-jag` · Commits: `d94b3eb` (layout, logging, build), `8e5b4df` (real data only on Settings)
App: Admin dashboard (`frontend/GamingCafeAdmin`), Vite dev server against the local backend and PostgreSQL.
Viewports tested: **1440×900** (desktop) and **393×852** (phone), both in the Claude desktop app's built-in Chromium browser.

## Result against the acceptance criteria

| Criterion | Result |
|---|---|
| No clipped controls or horizontal overflow at the tested sizes | **Pass.** 25 routes at 393×852 and key routes at 1440×900: page horizontal overflow 0 everywhere; no control past the right edge except inside a deliberate horizontal scroll box (wide tables). |
| Build and tests pass | **Pass.** `tsc` 0 errors, `vite build` succeeds with no chunk over 500 kB, Vitest 26 files / 224 tests passed. |
| Console has no token or recurring event errors | **Pass.** No `Bearer` or `eyJ` (JWT) text in the console. After the backend restart, every request is 200 and nothing keeps failing. The 409 from `calculate-price` (no tax method set) appears once per Start-session dialog and is shown to the user. |
| Screenshots and exact build/test results attached | See below. |
| All critical controls reachable at both sizes | **Pass.** Checked: navigation, Quick start, Start session dialog, Add administrator dialog, Users Deactivate, sort controls in card tables, station details panel. |

## What was fixed

- **Start session dialog (393 px):** a long Member option made the form 552 px wide inside a 362 px dialog, clipping fields and the close button. Dialog forms now use one bounded grid column; the dialog is now 361/361 px. The member option shows name and phone instead of the database id.
- **Users, Audit logs, Security events tables:** `overflow-hidden` hid the Actions column on phones (Deactivate unreachable). They now scroll horizontally inside their card.
- **Card-mode tables (Food, Games, Expenses at ≤620 px):** the column headers were visually hidden but still focusable off-screen. They are now a wrapping row of sort chips.
- **Top bar 611–760 px:** wrapped onto two rows. Search and Quick start become icon-only below 760 px.
- **Sidebar (desktop):** the menu had a 1 px horizontal scrollbar. Now `overflow-x: hidden` with ellipsis.
- **Hand-built modals** (Add administrator, Start session, Extend session) now use `ModalFrame`: `role="dialog"`, `aria-modal`, labelled by their title, focus moved in and restored, Escape closes, scrolls on short screens; every field is linked to its label.
- **Token leak:** Roles, Users, Security events, Security policies and Settings called `console.error(err)` with the axios error, whose `config.headers.Authorization` holds the bearer token. They now show the failure on the page (`role="alert"`). A test asserts nothing containing the token reaches any console method.
- **Logout:** stops SignalR quietly, so no error is logged on sign-out.
- **Real data only:** the Settings page pre-filled "Elite Gaming Lounge", 5 s and 15 s before the server answered, and kept them if loading failed (Save would then overwrite real values). The fields now start empty and are filled only from `/api/settings`; if loading fails, saving is turned off and a Retry button is shown. The "Gaming Arena" default for a new layout name was removed.
  Note: the local database still holds those three values because `Database/Seeds/02_seeds.sql` (development seed, excluded from releases by `ReleasePreflight.ps1`) inserted them. The page shows what the server stores.
- **Bundle warning:** one 1,329.75 kB JS file triggered Vite's >500 kB warning. Vendor libraries are now split into cacheable chunks.

## Build and test results (exact output)

```
== tsc
exit=0
== tsc --noUnusedLocals --noUnusedParameters
exit=0
== vite build
dist/operations.html                      0.47 kB │ gzip:   0.33 kB
dist/index.html                           0.82 kB │ gzip:   0.39 kB
dist/assets/index-BP6Lyc7e.css           62.98 kB │ gzip:  14.35 kB
dist/assets/vendor-signalr-CbhzrNZU.js   55.54 kB │ gzip:  14.34 kB
dist/assets/vendor-motion-VISpHI2x.js   116.49 kB │ gzip:  38.71 kB
dist/assets/vendor-forms-876ujB_R.js    121.88 kB │ gzip:  37.76 kB
dist/assets/vendor-react-BMlxKYkq.js    226.19 kB │ gzip:  72.77 kB
dist/assets/index-BQK87da-.js           398.48 kB │ gzip: 116.87 kB
dist/assets/vendor-charts-Dty363Rb.js   407.00 kB │ gzip: 111.39 kB
✓ built in 6.29s
== vitest
 Test Files  26 passed (26)
      Tests  224 passed (224)
```

Remaining build notices (not warnings about our code): Rollup reports that `/*#__PURE__*/` comments in `zod/v4/core` and `@microsoft/signalr/dist/esm/Utils.js` are in a position it cannot use and removes them. Harmless; it comes from the libraries.

Production build smoke check (`vite preview`): `/`, `/operations.html`, `/floor` and all 7 JS/CSS assets returned 200; the API proxy returned 200; the app chunk contains 0 `console.log` calls.

Lint: the project has no ESLint setup; `tsc --noUnusedLocals --noUnusedParameters` was used as the static check.

## Layout audit (393×852)

`ox` = page horizontal overflow in px; `scroll boxes` = wide tables scrolling inside their card; `off` = controls past the right edge outside a scroll box, before the card-table fix (Food, Games, Expenses entries were the hidden sort headers, fixed afterwards and rechecked: 0).

| Route | ox | scroll boxes | off |
|---|---|---|---|
| / | 0 | 1 | 0 |
| /floor | 0 | 0 | 0 |
| /sessions | 0 | 0 | 0 |
| /sessions/manage | 0 | 0 | 0 |
| /bookings | 0 | 0 | 0 |
| /cash-drawer | 0 | 0 | 0 |
| /devices | 0 | 0 | 0 |
| /remote-commands | 0 | 0 | 0 |
| /billing | 0 | 1 | 2 (inside table scroll) |
| /food | 0 | 0 | 1 → 0 |
| /customers | 0 | 0 | 0 |
| /users | 0 | 1 | 3 (inside table scroll) |
| /roles | 0 | 0 | 0 |
| /games | 0 | 0 | 2 → 0 |
| /tournaments | 0 | 0 | 0 |
| /settings/offers | 0 | 0 | 0 |
| /reports | 0 | 0 | 0 |
| /expenses | 0 | 0 | 3 → 0 |
| /security-policies | 0 | 1 | 4 (inside table scroll) |
| /security-events | 0 | 1 | 0 |
| /audit-logs | 0 | 1 | 0 |
| /settings | 0 | 0 | 0 |
| /notifications | 0 | 1 | 0 |
| /audit | 0 | 0 | 0 |
| /help | 0 | 0 | 0 |

Desktop 1440×900: `/`, `/floor`, `/sessions/manage`, `/billing`, `/users`, `/expenses`, `/security-policies` all ox 0, off 0.

Keyboard: skip link to `#main`, no positive `tabindex`, every focusable element on the Session manager page has an accessible name, `:focus-visible` outline defined in `shared-ui/src/main.css`.

## SignalR reconnect (K04)

> **Correction (9 Dec, later run):** this check polled the label every 0.5 s and missed quick drop-and-reconnect cycles. The 9 Dec integrated regression found that the server dropped the browser connection every 15–60 s (client ping 15 s against server `ClientTimeoutInterval` 15 s). The problem is fixed and retested; see `J04_Integrated_Admin_Frontend_Regression_9Dec.md`.

The backend (`GamingCafe.Api.exe`) was stopped at 12:49:05 and started again with `dotnet run` (listening at 12:49:26). The SignalR status label in the open admin page, sampled every 0.5 s:

| Time | Label |
|---|---|
| 12:47:37 | Connected |
| 12:49:05 | Reconnecting |
| 12:49:22 | Offline |
| 12:49:29 | Connected (automatic, no page reload, still signed in) |

During the 24 s outage the browser recorded failed requests (Vite proxy 502/500) for the data refreshes that ran while the API was down. That is expected while the server is offline. In the 30 s after reconnecting, every API request returned 200 (devices and approvals polling every 15 s) and no new console errors appeared. No console message contained `Bearer` or `eyJ`.

## Screenshots

In `screenshots/J-responsive/`:

- `393x852-overview.jpg`
- `393x852-floor.jpg`
- `393x852-users-table.jpg`: table scrolls inside its card
- `393x852-start-session-dialog.jpg`: dialog fits; tax-method notice shown
- `393x852-settings.jpg`: values from the server
- `1440x900-overview.jpg`
- `1440x900-users.jpg`

## Not covered

- The station details panel with a **live session** at 393×852 was not tested: all simulated PCs are offline. Only an offline station's panel was checked (fits, scrolls, last button reachable).
- Firefox and Safari were not tested; only Chromium.
- Owner coordination for J01, J02, J03, A02 and A03 is for the task owner.
