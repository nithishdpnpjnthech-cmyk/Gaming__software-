# Frontend mock-data audit — partial

**Status: FAILED for production acceptance.** The audit has not exhaustively covered every page.

- `AdminDashboard/src/services/cafe.ts` reads `seed()` and browser-local branch data; `updateCafe` persists mutations to browser storage. `loadLiveCafe` overlays selected server data, leaving other locally stored fields. A live login alone does not make every module server-backed.
- `AdminDashboard/src/mock-data/cafe.ts` contains the runtime seed. Test fixtures must not be deleted.
- `features/operations/Expenses.tsx` explicitly uses demo revenue and local mutations. `features/operations/Help.tsx`, `features/design-system`, `features/overview`, and `shared-ui/src/demo.ts` contain demo content or fallback logic.
- The dashboard banner explicitly identifies unconnected modules as demo-backed. Do not remove it until those paths are replaced or clearly unavailable.
- The Audit & backup page no longer claims a local browser snapshot is a database backup; it links to `/audit-logs`. Existing browser storage was not removed.
- The audit-log page now reports a server-request failure separately from an empty history and does not claim tamper evidence without verification.

Next: map each route, field, action and permission to an actual API and tests; show unavailable where no supported backend exists. Preserve approved pricing, saved layouts, valid database records and existing backend behavior. Do not treat local-only success as a server operation.

## Local continuation

The live adapter now clears locally seeded games, notices and bookings from its returned snapshot without deleting stored data. Live Overview labels the unavailable games library; the shell no longer presents the browser-local shift as real. Cash drawer, expenses, offers, food, members, bookings, games, tournaments and staff routes show unavailable instead of performing local-only workflows; the server-backed Customers, Users and Notifications routes remain available. Live floor booking, transfer, player messaging and local availability changes are disabled. PC-only filters replace console filters; existing layouts and records are not deleted. The floor displays the server-provided session amount instead of a client-side estimate.

This is not exhaustive mock removal: `seed()` and `updateCafe` remain, including local floor layout persistence and other potentially demo-derived fields and controls. Inspect and replace the remaining paths, including local pricing assumptions and layout semantics, before production. The live banner is retained. Regression coverage checks that the live adapter excludes the three seeded collections; the other UI changes require browser acceptance.

## Capability mapping continuation

Of the nine previously unavailable routes, Members now opens the existing server-backed customer profile screen and Staff opens existing server-backed administrative user management. Customer profiles are not a replacement for loyalty wallets or points; user accounts do not supply scheduling or payroll. The other seven routes (cash drawer, expenses, offers, food, bookings, games and tournaments) have no corresponding controllers in the inspected local backend and their business rules and persistence require definition. Floor booking, transfer, messaging and manual availability remain unavailable; session start, pause, resume, extension and end use existing endpoints. Server layouts endpoints exist, but the current floor editor still persists a local snapshot and is not integrated with them. Do not treat that as server persistence. The floor's hourly amount now uses the server session-payment series instead of local invoices.

Chrome displayed the customer and staff screens and the floor with its view controls against the disposable test server; save operations and all floor actions were not successfully exercised through the browser. Remaining production seed, hardcoded branches, local workflows and potential simulated values are unresolved.

## Layout integration continuation

Live floor layout edits use `/api/layouts` and revision-aware station/device routes through the new layout adapter. Local layout storage is retained as an explicitly labelled fallback and for existing data, not silently migrated. The old non-live editor and other seeded/demo paths remain; this is not complete mock removal. Fabricated RTX/monitor specifications were removed from arena displays. Server coordinates currently determine row and seat order, not exact rendered spatial positions; browser refresh, logout/login and cross-computer verification remain open.

## Coordinate and seed continuation

The server-backed floor now renders saved X/Y/width/height at a fixed scale; the editor supports drag-to-draft, drag resize handles, numeric dimensions, and validated non-destructive local-layout import. Layout choice is stored only as a UI preference.

## Complete module integration & mock-data removal (2026-12-04)

- `AdminDashboard/src/services/cafe.ts`: live mode (`gcms_token` present) now initializes exclusively from `emptyCafe()` + `loadLiveCafe`, never reading `gcms-cafe-v1` business records into live state, and `updateCafe` throws if invoked in live mode.
- Removed the demo-unavailable route block and demo status banner in `AdminDashboard/src/App.tsx`: `/cash-drawer`, `/expenses`, `/settings/offers`, `/food`, `/bookings`, `/games`, and `/tournaments` are all connected to real backend REST APIs via `AdminDashboard/src/services/modulesApi.ts`.
- Connected Gaming Arena actions (`Transfer`, `Message`, `Book`, `Mark as available`) in `Floor.tsx` and `ArenaDetails.tsx` to real backend endpoints (`/api/arena/transfers`, `/api/arena/messages`, `/bookings`, `/devices/{id}/maintenance`), keeping offline stations disabled from manual availability overrides.
- `AdminDashboard/src/mock-data/cafe.ts` remains solely as a test fixture for unit tests. Physical browser acceptance against a live two-PC deployment remains pending.

## Release-candidate verification continuation

The current production source routes now point at business-module screens; `services/cafe.ts` still contains a local-storage legacy path, and `ServerLayoutEditor.tsx` reads existing local layout data for import. The packaged active JS did not contain the inspected names `Pulse Gaming`, `Arjun Rao` or `Loaded nachos`, but it did contain `demo stations`; an extra older JS asset also contains sample strings. String presence alone does not establish reachability. A complete production-route, API-failure and bundle reachability audit remains open; no claim of complete mock removal is made.
