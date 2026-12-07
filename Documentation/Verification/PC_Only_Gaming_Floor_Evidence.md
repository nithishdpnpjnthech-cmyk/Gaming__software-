# J02 - Connect the Gaming Floor to real PC and session data

Jira: J02 sub-task (Jagadesh), due 7 Dec 2026.

Branch: Dev-jag. Date: 7 Dec 2026.

The Gaming Floor now shows only approved Windows PCs from the server. It never shows invented stations, sessions, prices or revenue when the database is empty or the API is down. No database records are deleted.

## 1. Audit (production screens)

| Area | Found | Result |
| --- | --- | --- |
| Shell data (`services/cafe.ts`, `services/live.ts`) | Already live only since PR #12. Old `gcms-cafe-v1*` browser keys are cleared on load. | No change needed |
| `mock-data/cafe.ts` | Only imported by tests | Moved to `test-fixtures/cafe.ts`, PCs only. A test fails if production code imports it |
| `shared-ui/src/demo.ts` (demo plans, menu, read/writeDemo) | Not used anywhere | Deleted |
| `shared-ui/src/floor.ts` `demoFloor()` | Not used, 20 PC + PS5 + Xbox + VIP demo floor | Deleted |
| `shared-ui/src/floor.ts` `floorLayout()` | Invented zones (VIP, PS5 lounge, Xbox lounge) and invented "high-end" split (first 10 PCs) with prices 200/150/120/80 | One "Gaming PCs" zone, rows of 6, no price |
| Station type mapping (`live.ts`) | PS5/XBOX/VIP station rows shown as consoles | Every registered device is shown as a PC. Rows stay in the DB |
| Floor cards, list and tooltips | Rate shown as `zone.rate ?? 120` per hour (made up) | Removed |
| Floor type filter | PC/PS5/Xbox/VIP chips | Removed (only PCs) |
| `LayoutEditor.tsx` (browser-only layout editor) | Zone prices and PS5/Xbox type picker, only used without server data | Deleted. Server layout editor is used |
| `ServerLayoutEditor.tsx` | "Import local layout" read stations from `gcms-cafe-v1` browser data | Removed (flagged to K01 below) |
| Dashboard (`Overview.tsx`, `OverviewWidgets.tsx`) | All numbers come from `/api/dashboard`, `/api/dashboard/session-payments`, sessions and customers | No change needed |
| Design system page | Uses sample data | Dev build only, Owner/Manager only (already done in PR #12) |
| Other screens (`src/`, `shared-ui/src`) | No hardcoded records, `Math.random`, `placeholderData` or `initialData` | No change needed |

## 2. Changes

- **PC only**: `stationTypes` is now `["PC"]`. Floor icons, desk drawing, zone names and filters have no console options. Backend `PATCH /api/stations/{id}/type` no longer accepts `PS5` or `XBOX` (400). Existing rows and the DB check constraint are not changed.
- **States shown apart**: each PC card and list row shows Status (Available / In Use / Maintenance / Offline from the server), Connection (Online / Heartbeat late / Offline from the agent heartbeat) and Session (Active / Paused / No session from the sessions API). The floor plan tooltip and screen reader label show the same.
- **Loading / empty / error**:
  - Loading: skeleton (unchanged).
  - Empty: "No PCs registered" with a pointer to Devices. Summary says "No PCs registered yet." instead of "Quiet floor".
  - Error: if a refresh fails after data was loaded, the app shows the error with Retry instead of the old snapshot.

## 3. Tests

| Check | Result |
| --- | --- |
| Admin frontend typecheck + production build | Pass |
| Vitest | 163/163 pass (6 new in `features/floor/pages/PcOnlyFloor.test.tsx`) |
| dotnet test (Api, Agent, Integration, Security) | 253 pass. `StationMigrationTests` covers the new PS5 rejection (row stays `VIP`) |

New tests map to the acceptance criteria:

- Empty database: no PCs, sessions, payments or layout. Floor shows "No PCs registered", no PS5/Xbox/VIP text, no prices.
- Failed API: `loadLiveCafe` rejects, so the app shows the error state.
- Refresh: old `gcms-cafe-v1` browser data never comes back as stations.
- Only approved devices appear (pending and rejected are hidden). Old XBOX station row shows as a PC. Maintenance + online PC shows Maintenance / Online / No session. Offline PC with a session shows Offline / Active.
- Source checks: no production file imports test fixtures; floor code has no PS5/Xbox.

Note: `DeviceFlowHttpTests.ExpiredDelivery_IsNotExecuted_AndIsReportedInHistory` failed once in a full run and passed 3/3 on re-run. It is a command expiry timing test, not related to this change.

## 4. Browser evidence (same build)

All screenshots are from one build: Dev-jag at 95fe760 plus the error text fix in this commit, frontend dev server and backend run from the same checkout. The backend ran against disposable databases on the local test PostgreSQL (port 55439), never the real `gamingcafe_gcms`.

Setup:
- `gcms_j02_empty`: all 11 migrations + `Database/Seeds`. 0 devices, 0 stations, 0 sessions, 0 payments.
- `gcms_j02_evidence`: same start, then 3 PCs registered the way the client agent does it (own RSA certificate, `POST /api/devices/register`), approved by admin in the UI, PC-01 and PC-02 signed in with the certificate challenge and sent heartbeats to `/hubs/agent`. PC-03 never connected. PC-02 put in maintenance, a 60 min guest session started on PC-01 from the floor.

| # | Screenshot | Shows |
| --- | --- | --- |
| 1 | `J02_Evidence/01_empty_db_floor_top.jpg` | Empty DB: all counts 0, no type filter, no PS5/Xbox |
| 2 | `J02_Evidence/02_empty_db_floor_no_pcs.jpg` | Empty DB: "No PCs registered", summary "No PCs registered yet.", ₹0.00 |
| 3 | `J02_Evidence/03_empty_db_dashboard_zero.jpg` | Empty DB dashboard: ₹0.00, 0 active, 0 free, "0 registered · 0 online · 0 offline · 0 pending" |
| 4 | `J02_Evidence/04_pending_pcs_not_on_floor.jpg` | 3 pending PCs only in Pending approvals, floor still "No PCs registered" |
| 5 | `J02_Evidence/05_live_floor_plan.jpg` | Live: one "Gaming PCs" zone, PC-01 In Use 60m, PC-02 Maintenance, PC-03 Offline |
| 6 | `J02_Evidence/06_live_cards_states_apart.jpg` | Live cards: Status, Connection and Session shown separately |
| 7 | `J02_Evidence/07_live_list_states_apart.jpg` | Live list: Status / Connection / Session columns, no Type or Rate |
| 8 | `J02_Evidence/08_live_dashboard_real_metrics.jpg` | Live dashboard: 1 active session, 3 registered · 2 online · 1 offline |
| 9 | `J02_Evidence/09_api_disconnected_error.jpg` | API stopped while on the floor: "Could not load the data" + Retry, SignalR Offline, no PCs shown |

Found during the browser check and fixed in this commit:
- After a failed refresh the old banner still said "Dashboard data is stale. Showing the last successful update." even though the app now shows the error instead. Banner removed.
- Error text had a double full stop ("error.. Try again.").

Found, not changed (separate issue): reloading the page while the API is down logs the user out, because `src/contexts/AuthContext.tsx` removes the token when `/auth/me` fails for any reason, not only 401.

## 5. Coordination needed

| Owner | Item |
| --- | --- |
| K01 (layouts) | "Import local layout" in the server layout editor was removed because it reads browser demo data. Confirm nobody needs it. Layout API itself is unchanged. |
| K01 / backend | PS5/XBOX are still allowed by the `stations.station_type` DB check. Decide if a later migration should mark them for review instead. |
| M03 / M04 | Confirm the floor's use of `/api/devices`, `/api/sessions`, `/api/sessions/active`, `/api/dashboard` and `/api/stations` matches your contracts. The floor needs `isOnline`, `isMaintenance`, `status.lastSeenAt` and `registrationStatus` on devices. |
| A03 to A05 | Session price per PC is not shown on the floor because there is no rate per station in the API (`/api/sessions/rates` has no station link). Decide where the hourly rate should come from. |
