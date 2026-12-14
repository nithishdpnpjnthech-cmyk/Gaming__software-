# J04: Integrated Admin frontend regression (9 Dec 2026)

Owner: Jagadesh · Branch: `Dev-jag` · App: `frontend/GamingCafeAdmin`
Environment: Windows 11, Node via `npx`, local backend (`dotnet run`, port 5268) and PostgreSQL 19 (port 5434), Vite dev server (5173), Chromium (built-in browser of the Claude desktop app).

## Result per acceptance criterion

| Criterion | Result |
|---|---|
| Build results | **Pass.** `npm run build` (tsc + vite build) succeeds; no chunk over 500 kB. |
| Lint results | **Pass.** ESLint (new) on 116 files, `--max-warnings 0`: 0 errors, 0 warnings. |
| Type-check results | **Pass.** `tsc` and strict `tsc --noUnusedLocals --noUnusedParameters`: 0 errors. |
| Test results | **Pass.** Vitest 28 files, 230 tests passed. |
| Screenshots | See "Screenshots". |
| Reconnect console check (K04) | **Pass after a fix.** The regression found that the admin page's SignalR connection was dropped by the server every 15–60 s while running normally. Fixed (see "Regression found"). Retested: backend restart → automatic reconnect in 18 s; no further drops in 87 s of watching; no token in the console. |

## Exact output (final run on the committed code)

```
== npx tsc (project, noEmit)
exit=0
== npx tsc --noEmit --noUnusedLocals --noUnusedParameters
exit=0
== npm run lint (eslint . --max-warnings 0)
exit=0
files linted: 116
== npm test (vitest run)
 Test Files  28 passed (28)
      Tests  230 passed (230)
== npm run build (tsc && vite build)
in "node_modules/zod/v4/core/util.js" contains an annotation that Rollup cannot interpret due to the position of the comment. The comment will be removed to avoid issues.
in "node_modules/zod/v4/core/regexes.js" contains an annotation that Rollup cannot interpret due to the position of the comment. The comment will be removed to avoid issues.
in "node_modules/@microsoft/signalr/dist/esm/Utils.js" contains an annotation that Rollup cannot interpret due to the position of the comment. The comment will be removed to avoid issues.
in "node_modules/@microsoft/signalr/dist/esm/Utils.js" contains an annotation that Rollup cannot interpret due to the position of the comment. The comment will be removed to avoid issues.
dist/operations.html                      0.47 kB │ gzip:   0.33 kB
dist/index.html                           0.82 kB │ gzip:   0.39 kB
dist/assets/index-nlc6bPSY.css           63.00 kB │ gzip:  14.36 kB
dist/assets/vendor-signalr-CbhzrNZU.js   55.54 kB │ gzip:  14.34 kB
dist/assets/vendor-motion-VISpHI2x.js   116.49 kB │ gzip:  38.71 kB
dist/assets/vendor-forms-876ujB_R.js    121.88 kB │ gzip:  37.76 kB
dist/assets/vendor-react-BMlxKYkq.js    226.19 kB │ gzip:  72.77 kB
dist/assets/index-BFRHG0Gx.js           399.22 kB │ gzip: 117.16 kB
dist/assets/vendor-charts-Dty363Rb.js   407.00 kB │ gzip: 111.39 kB
✓ built in 10.18s
```

## Bundle warnings investigated

- **">500 kB chunk" warning (fixed 9 Dec, `d94b3eb`):** the app was one 1,329.75 kB JS file. Vendor libraries are now split (`vite.config.ts` `manualChunks`): charts 407 kB, app 399 kB, react 226 kB, forms 122 kB, motion 116 kB, signalr 56 kB. The warning no longer appears.
- **Remaining 4 notices:** Rollup reports that `/*#__PURE__*/` comments in `zod/v4/core` and `@microsoft/signalr` are in a position it cannot use, and drops them. They come from the libraries, don't affect the output, and need no action.
- **`npm install` audit:** 0 vulnerabilities.

## Lint (new)

No linter existed. Added (approved by the task owner on 9 Dec) as dev dependencies: `eslint` 10.16.0, `typescript-eslint` 8.75.0 and `eslint-plugin-react-hooks` 7.1.1. Also added `eslint.config.js` and the `npm run lint` script.

Rules: typescript-eslint recommended, `react-hooks/rules-of-hooks` (error), `react-hooks/exhaustive-deps` (warn), and **`no-console` (error) in app code**, so the token-leaking `console.error(err)` pattern can't come back. Tests, fixtures and config files are exempt from `no-console` and `no-explicit-any`. Unused parameters prefixed `_` are allowed (deliberate placeholders).
A probe confirms the console rule: `console.error(e)` in `src/pages/Probe.tsx` reports `no-console`.

The first run found 22 errors and 2 warnings in 13 of 115 files, all fixed with no behaviour change:

| Rule | Count | Fix |
|---|---|---|
| `no-explicit-any` | 13 | `catch (err: any)` + `err.response?.data?.message` replaced by a typed `apiMessage(err, fallback)` helper in `services/api-error.ts` (same text as before); one `as any` cast replaced by its union type; list toolbar/pager made generic instead of `useList<any>`. |
| `no-unused-vars` | 9 | 8 were `_`-prefixed placeholders (rule configured); 1 unused `catch (err)` removed. |
| `exhaustive-deps` | 2 | Billing `load` wrapped in `useCallback([offset])`; station panel effect depends on the station id value. |
| `no-console` | **0** | Confirms no app code logs to the console. |

One test used a plain object as a fake API error; it now has `isAxiosError: true`, like the errors the real `apiClient` throws.

## Regression found: SignalR connection dropped repeatedly (fixed)

**Symptom.** After a backend restart the page reconnected. It then kept dropping and reconnecting about every 15–60 s with no restart: new hub negotiations at 13:11:12, 13:11:28, 13:11:59 and 13:14:00. The 9 Dec reconnect check in `J_Responsive_UI_Frontend_Regression_Evidence.md` polled the status label only every 0.5 s and missed these quick cycles.

**Server's reason** (captured from the hub's close event, token redacted):
> Server returned an error on close: Connection closed with an error. OperationCanceledException: Client hasn't sent a message/ping within the configured ClientTimeoutInterval.

**Cause.** `backend/GamingCafeApi/Program.cs` sets `ClientTimeoutInterval = 15 s`. The browser SignalR client's default ping interval is also 15 s, so any slightly late ping crossed the limit. (The PC agent sends heartbeats every few seconds, which count as traffic, so agents are not affected.)

**Fix.** `src/services/signalr.ts`: `.withKeepAliveInterval(5000)` (a third of the server timeout, equal to the server's own keep-alive). Test `src/services/__tests__/signalrKeepAlive.test.ts` asserts the browser pings at most every 7.5 s (half the server timeout).

**Retest.**
- **Steady state:** page loaded 13:15:08 and negotiated once (13:15:09). In over 2 minutes there were no further negotiations and the label stayed "Connected".
- **Backend restart**, status label polled every 0.1 s:

| Time | Label |
|---|---|
| 13:17:26 | Connected (backend stopped with Ctrl+C) |
| 13:17:27 | Reconnecting |
| 13:17:45 | Connected (automatic, inside the retry schedule, never "Offline") |
| to 13:19:12 | no further change |

- **Hub negotiations:** 13:17:26, 13:17:29 and 13:17:35 → 500 (backend down); 13:17:45 → 200; none after.
- **API requests after reconnecting:** 18, all successful.
- **Console:** during the 18 s outage the browser itself logged "Failed to load resource" for the hub negotiations and the data refreshes that ran while the API was down (Vite proxy 500/502). That is expected while the server is offline, and none appear after reconnecting. No console message contains `Bearer`, `eyJ` (JWT) or `access_token`.

## Sensitive browser logging

- **Removed:** `console.error(err)` with the axios error (whose `config.headers.Authorization` holds the bearer token) in Roles, Users, Security events, Security policies and Settings (`d94b3eb`). Those pages now show the failure on screen.
- **Guarded by:**
  - the ESLint `no-console` rule (0 hits);
  - the test `src/pages/__tests__/LoadFailures.test.tsx`, which fails if any console method receives the token;
  - the production bundle, which contains 0 `console.log` calls from app code.

## Changes in this regression run (for review)

| File | Change |
|---|---|
| `package.json`, `package-lock.json`, `eslint.config.js` | ESLint dev dependencies, config, `lint` script |
| `src/services/signalr.ts` (+ test) | browser keep-alive 5 s |
| `src/services/api-error.ts` | `apiMessage(err, fallback)` |
| `src/pages/BillingPage.tsx`, `DevicesPage.tsx`, `SecurityPoliciesPage.tsx`, `SettingsPage.tsx`, `UsersPage.tsx`, `SessionsPage.tsx`, `AuditLogsPage.tsx` | typed error handling (same messages); Billing `load` in `useCallback` |
| `src/components/ListControls.tsx` | generic toolbar/pager |
| `AdminDashboard/src/features/floor/components/ArenaDetails.tsx` | effect dependency |
| `src/pages/__tests__/SettingsTax.test.tsx` | realistic axios error in one test |

Earlier J04 commits on the same branch: `d94b3eb` (responsive fixes, logging removal, bundle split), `8e5b4df` (Settings shows only server data), `496a199` (responsive evidence), `582fd88` (station panel keyboard and overflow).

## Integration contracts other owners should review

These changes touch shared code or contracts outside J04's own screens:

| Change | Who it affects |
|---|---|
| App shell `<main>` is keyed on the top-level section, not `location.key` (`shared-ui/src/ui.tsx`). Pages under one section (e.g. `/sessions` and `/sessions/manage`) are no longer rebuilt when moving between them, and the fade-in doesn't replay. | owners of pages that relied on remounting on navigation |
| One floor route `/floor/:stationId?` through the role check (`AdminDashboard/src/App.tsx`); the old separate `/floor/:stationId` route skipped it. | floor / layout owners (K01) |
| Browser SignalR keep-alive 5 s against server `ClientTimeoutInterval` 15 s. Changing either value must keep the client at most half the server's. | backend SignalR / K04 owners |
| `no-console` lint rule in all app code; new code must report errors on screen. | all frontend owners |
| `apiMessage(err, fallback)` for API error text. | all frontend owners |

**Sign-off.** Coordination with J01, J02, J03, A02 and A03 is to be recorded here by the J04 owner:

| Owner | Area reviewed | Reviewed by / date | Notes |
|---|---|---|---|
| J01 | | | |
| J02 | | | |
| J03 | | | |
| A02 | | | |
| A03 | | | |

## Screenshots

- `screenshots/J04-regression-9dec/floor-connected-after-backend-restart.jpg`: page after the 13:17 restart, label "Connected"
- Responsive screenshots at 393×852 and 1440×900: `screenshots/J-responsive/`
- Station panel at both sizes: `screenshots/J04-station-details/`

## Not covered

- Browser checks used Chromium only.
- Browser DevTools could not be screenshotted from this environment. The console check above lists the browser console messages read through the browser's API instead.
- The 12 failing backend `SessionPricingAndLifecycleTests` (noted on K01) are backend tests and were not part of this frontend run.
