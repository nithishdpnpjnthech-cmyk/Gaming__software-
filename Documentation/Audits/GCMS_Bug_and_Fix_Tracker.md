# GCMS bug and fix tracker — preliminary

| Priority | Finding | State and next action |
| --- | --- | --- |
| P0 | Browser snapshot labelled as a backup could be mistaken for a server database backup. | FIXED AND VERIFIED: `AdminDashboard/src/features/operations/AuditBackup.tsx` disables the action, explains the limitation, and links to server audit logs. Component regression test added. |
| P1 | Audit-log request failure appeared as an empty history, and the page claimed tamper evidence without verification. | FIXED AND VERIFIED: `src/pages/AuditLogsPage.tsx` distinguishes failed and loading states and uses evidence-neutral wording; a failure-path test was added. |
| P0 | Production-visible modules use browser-local seeded data and local writes, e.g. `AdminDashboard/src/services/cafe.ts`; demo expenses and other features remain. | FAILED: Inventory and replace or disable each unsupported workflow without discarding legitimate data or changing working modules blindly. |
| P1 | `client/GamingCafeClientAgent/Commands/CommandExecutor.cs` marks SHUTDOWN and RESTART successful after process creation without checking process exit or physical outcome. | FAILED: Coordinate the separately developed R01 lifecycle; do not duplicate or import stashed work. |
| P1 | `backend/GamingCafeApi/Services/Services.cs` records WAKE as SUCCEEDED after UDP packet transmission. | FAILED: Packet transmission alone does not confirm device wake. Coordinate command lifecycle with its owner. |
| P1 | Remote `Development/review` tip differs from local tracking reference. | BLOCKED for latest-branch certification: user directed local-only work; no fetch, merge, or branch switch. |
| P1 | Isolated PostgreSQL and physical two-PC acceptance not demonstrated. | BLOCKED: provision a dedicated disposable test database and authorized physical test window. |

The backup change does not alter browser storage, server data, TLS, device identity or deployment configuration. The real server audit screen must be checked against a running authorized backend during physical acceptance. Prioritize the missing production data paths before release.

## Local continuation

- PARTIAL: live seed leakage of games, bookings and notices is contained and tested; other local seed and mutation paths remain.
- MITIGATED: unsupported demo-only pages and identified floor actions show unavailable or disabled controls instead of local-only success. Actual API implementations and full browser verification remain outstanding.
- FIXED IN CODE: live floor session amount uses the server value; the local shift label no longer asserts an open or closed state. PC filters no longer offer consoles. These UI changes have not been physically accepted.
- STILL OPEN: command completion semantics, end-to-end database and two-PC acceptance, and exhaustive frontend and installer verification. Counts represent findings recorded here, not a complete defect census.

## Further local continuation

- Customer-profile and administrative-user functions were connected to their existing APIs at the formerly unavailable Members and Staff paths; loyalty and workforce features are still unsupported.
- Corrected integration fixtures to include the actual fifth K01 migration and latest review-conflict contract. The authenticated-device test expects forbidden and a separate unknown-device test asserts unauthorized; scratch cleanup respects station foreign keys. The full isolated integration suite subsequently passed.
- Corrected live floor hourly payment summary to use server session-payment records. Full browser, two-PC and business acceptance remain open. The other seven demo pages and unsupported floor actions require defined backend functionality; local mock removal is incomplete.

## Layout integration continuation

- PARTIAL: the live editor saves layout and station changes through existing server APIs and checks revisions, but exact coordinate fidelity, import of local layouts and cross-computer browser acceptance remain unresolved.
- FIXED IN CODE: fabricated hardware specification labels were replaced by an unavailable state. Device APIs do not currently supply those specifications.
- OPEN DECISIONS: booking conflicts/cancellation and session conversion; transfer pricing, ownership and lock synchronization; message delivery semantics; cash reconciliation and expense categories; discount stacking/tax treatment; food inventory and refunds; game licensing/inventory; tournament format, entry fees and settlement. No rules were invented for these modules.

## Coordinate continuation

- Server layout mutations now reject overlapping rectangles and refuse deletion while a station has a device assignment. Existing revision checks and uniqueness constraints remain in force; isolated integration coverage was extended.
- Drag-to-resize handle and safe non-destructive local-layout import added to `ServerLayoutEditor.tsx` and covered by `ServerLayoutEditor.test.tsx`.
- **COMPLETED IN CODE (2026-12-04):** Implemented PostgreSQL schema (`20261203202951_BusinessModulesAndArenaActions`), services, controllers, unit tests, and connected frontend UIs for all 7 remaining modules (Cash Drawer, Expenses, Offers, Food & POS, Bookings, Games Library, Tournaments) and Gaming Arena actions (PC Transfer, Player Messaging, Manual Availability, Booking).
- **OPEN EXTERNAL / POLICY ITEMS:** R01 power-command completion semantics (`SHUTDOWN`, `RESTART`, `WAKE`) remain owned by the separate R01 stream; physical two-PC LAN acceptance (`LAN-01`–`LAN-09`) and unapproved commercial policy decisions (discount stacking, POS tax/refund rules, booking deposits/cancellation fees, tournament entry fees/prizes) remain outside scope until approved.

## Release-candidate verification continuation

- P0: packaged `Server/Scripts/Install-Server.ps1` has conflict markers and 25 parser errors. No installation attempted.
- P0: packaged client installer checks for `GamingCafe.LockScreen.dll`, which is not present.
- P0: isolated API test recorded a 10.00 cash POS order and closed the shift with expected cash 0.00. POS cash sales are not included in shift calculation.
- P0: transfer changes the session then sends lock and unlock events without a lock acknowledgement. A connected destination can be unlocked without proof that the source locked.
- P1: player-message status is DELIVERED immediately after SignalR send; receipt and display are not acknowledged and no LockScreen PLAYER_MESSAGE handler was found.
- P1: booking overlap checks are application-side with no evident serializing lock or exclusion constraint; concurrent overlap is unverified. POS stock decrement lacks evident row locking or optimistic version checks; concurrency is unverified.
- P1: R01 shutdown/restart still acknowledge success on process launch; WAKE reports success after sending a packet. Separate R01 work was not accessed.

No source fix was made to concurrent files. Financial cancellation, cash reconciliation and delivery contracts require a coordinated correction and regression tests.
