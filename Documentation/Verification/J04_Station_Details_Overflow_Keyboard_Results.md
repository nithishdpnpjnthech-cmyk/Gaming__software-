# J04: Station details overflow and keyboard access (results)

Owner: Jagadesh · Date tested: 9 Dec 2026 (due 8 Dec) · Branch: `Dev-jag`
App: Admin dashboard, Live floor map (`/floor`). Browser: Chromium (built-in browser of the Claude desktop app), local backend and PostgreSQL.
Viewports: **393×852** and **1440×900**.

## Result

**Pass.** At both sizes the station panel fits the screen with no sideways overflow. It scrolls to its last control, can be opened, used and closed from the keyboard, and every control has a name. A disabled action explains why in visible text.

## Problems found and fixed

| # | Problem | Size | Fix |
|---|---|---|---|
| 1 | Opening a station dropped keyboard focus to the top of the page ("Skip to content"). Reaching the panel took 22 Tab presses because the panel comes after every station in the page order. **Cause:** the shell's `<main>` was keyed on `location.key`, and `/floor` and `/floor/:stationId` were separate routes, so opening a station rebuilt the whole page. | both | `<main>` is keyed on the top-level section (`/floor`), and the floor uses one route `/floor/:stationId?`. When a station opens, focus moves to its name in the panel. |
| 2 | No keyboard way to close the panel and get back to the station. | both | Escape inside the panel closes it, and focus returns to the button that opened it (Details button or floor-plan tile). |
| 3 | `/floor/:stationId` was a separate route that skipped the role check (`permitted`) applied to the `/floor` page. | both | Removed; the single floor route goes through the same check. |
| 4 | In the Cards and List views every station's button was just "Details" (three identical names for a screen reader). | both | Named "Details for <station>"; "Set up/Manage session at <station>"; "End session at <station>". |
| 5 | "Mark as available" on an offline PC was disabled, with the reason only in a hover tooltip, which keyboard and touch users can't see. | both | Visible text "An offline PC can't be marked available by hand." linked to the button with `aria-describedby`. |
| 6 | The floating + (Quick actions) button covered 28×29 px of the panel's last button. | 1440×900 | The floor page has 72 px of room at the bottom, so the panel scrolls clear of it (button now ends at y=789; + starts at y=832). |
| 7 | Duration and Billing-mode chip rows had an `aria-label` but no role, so the label wasn't announced. | both | `role="group"`. |
| 8 | The member picker showed the database id (`name · id`). | both | Shows `name · phone`. |

## Measurements after the fixes

### 393×852 (panel is a bottom sheet)

| Check | Result |
|---|---|
| Panel box | left 6, right 387 (screen 393), top 394, bottom 846 |
| Horizontal overflow | page 0 px; panel `scrollWidth` 380 = `clientWidth` 380; 0 controls past the right edge |
| Vertical scrolling | content 472 px in a 449 px area, `overflow: auto`; after scrolling, the last button is fully inside the panel (y 790–830) |
| Keyboard open | Tab to "Details for Sim Station 4", Enter: focus on heading "Sim Station 4" inside the panel |
| Keyboard close | Shift+Tab: "Clear station selection"; Escape: panel closes, focus back on "Details for Sim Station 4", URL back to `/floor` |
| Floating + button | covered by the open panel (cannot overlap panel controls) |

### 1440×900 (panel is a side column)

| Check | Result |
|---|---|
| Cards, List and Floor plan views | each: open puts focus on the station name, Escape closes and returns focus to the opener, 0 controls past the right edge, page overflow 0 |
| Vertical | panel 474 px high; scrolled to the bottom the last button is fully visible and clear of the + button |

## Validation, loading and error states in the panel

- **Offline PC:** "Mark as available" disabled, reason shown as text (see fix 5). The server also rejects this ("Offline devices cannot be marked available manually.").
- **Available PC:** "Start session" is disabled until a station is in the selection; the price is calculated by the server in the Start session dialog, which shows the server's error (for example tax method not set) as an alert.
- **Live session:** Extend and Pause are disabled when the session time is unavailable or expired, and the panel says "Time is unavailable or expired. End this session if it is still open."
- **Layouts:** if saved layouts can't be loaded, the page shows an alert with Retry (from K01).
- **Group checkout:** shows "Some selected stations are unavailable for this slot." as a status message.

## Automated tests

New file `AdminDashboard/src/features/floor/pages/StationDetailsKeyboard.test.tsx` (5 tests):

1. Opening a station moves focus to its heading; Escape closes the panel and returns focus to the opener.
2. Available station: "Session duration" and "Billing mode" groups, the labelled "Find a member" field, and the member shown as name · phone (not id); Start session enabled.
3. Live session: Extend, Pause, Transfer, Message, Lock and End session are all present and enabled.
4. Offline station: "Mark as available" is disabled and its accessible description is the visible reason.
5. Cards view: every Details button is named after its station.

Exact results:

```
== tsc
exit=0
== tsc --noUnusedLocals --noUnusedParameters
exit=0
== vite build
dist/operations.html                      0.47 kB │ gzip:   0.33 kB
dist/index.html                           0.82 kB │ gzip:   0.39 kB
dist/assets/index-nlc6bPSY.css           63.00 kB │ gzip:  14.36 kB
dist/assets/vendor-signalr-CbhzrNZU.js   55.54 kB │ gzip:  14.34 kB
dist/assets/vendor-motion-VISpHI2x.js   116.49 kB │ gzip:  38.71 kB
dist/assets/vendor-forms-876ujB_R.js    121.88 kB │ gzip:  37.76 kB
dist/assets/vendor-react-BMlxKYkq.js    226.19 kB │ gzip:  72.77 kB
dist/assets/index-BgAxgGoF.js           399.56 kB │ gzip: 117.24 kB
dist/assets/vendor-charts-Dty363Rb.js   407.00 kB │ gzip: 111.39 kB
✓ built in 7.92s
== vitest
 Test Files  27 passed (27)
      Tests  229 passed (229)
```

## Screenshots

`screenshots/J04-station-details/`:

- `393x852-panel-opened-by-keyboard-focus-on-name.jpg`
- `393x852-panel-scrolled-to-last-button.jpg`
- `1440x900-panel-focus-on-name.jpg`
- `1440x900-before-fab-overlapped-button.jpg`: before fix 6

## Not covered

- In the browser, only an **offline** station could be opened: all simulated PCs on the local server are offline. The Available and In use panels are covered by the automated tests above, not by a live browser check.
- Chromium only; Firefox and Safari not tested.
- Side effect to know about: because `<main>` is no longer rebuilt on every navigation, moving between two addresses in the same section (for example `/sessions` and `/sessions/manage`) no longer replays the fade-in. Each page's own route still renders as before.
