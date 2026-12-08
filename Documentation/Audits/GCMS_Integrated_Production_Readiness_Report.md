# GCMS integrated readiness — preliminary local assessment

Date: 2026-12-04. Audited branch: `Dev-kar`, HEAD `1c1c8c8`. Local `origin/Development/review` was `afaf0c0`; the live remote reported `3e343b7`, which was not available in the local object database. The user directed work to remain local; no fetch or merge was performed. The current branch contains the locally known review commit and the PR #9 and #10 merge commits. The newer remote tip and its contents have not been audited.

**Production recommendation: BLOCKED.** This is a partial assessment, not a complete end-to-end certification. PostgreSQL migration and integration tests and physical two-PC acceptance were not executed. Current production frontend still includes local/demo-backed modules. Current shutdown/restart acknowledgement reports success on process launch. Do not infer readiness from compilation.

| Area | Status | Evidence / limitation |
| --- | --- | --- |
| .NET and frontend builds | VERIFIED WORKING | Local builds completed; this does not verify deployment. |
| Backend, Agent, security and frontend unit tests | VERIFIED WORKING | See test report; physical operation not demonstrated. |
| Database integration and migration | BLOCKED | No explicitly configured isolated PostgreSQL target. |
| HTTPS, device enrollment, sessions, LockScreen | IMPLEMENTED BUT NOT VERIFIED | Physical two-PC regression and full integration remain pending. |
| Remote power command outcome | FAILED | Agent reports success immediately after starting shutdown.exe. R01 changes are separate and were not imported. |
| Browser demo backup | FIXED AND VERIFIED | Misleading backup action disabled; real audit-log route linked. |
| Other frontend mock data | FAILED | Local browser seed and mutation paths remain; see mock-data audit. |
| Billing, installer and packaging | PARTIALLY WORKING | Full end-to-end, release and recovery testing remains pending. |

PKCS#1 v1.5 SHA-256 signatures are used by both Agent signing and backend verification; RSA-PSS is not established by this source inspection. Security, permissions, concurrency and certificate configuration require complete validation. No certificates, identities, database records, stashes, services or physical PCs were changed.

## Local continuation

Live snapshots no longer carry browser-local games, bookings or notices into the dashboard; demo-only routes now report that they are unavailable. The floor disables unsupported browser-only booking, transfer, player messaging and availability changes, displays the server session amount, and limits station type filters to PCs. Local seed and other demo-dependent paths remain: this is containment, not complete mock removal. The local-only branch discrepancy, R01 power outcomes, isolated PostgreSQL tests and physical acceptance remain blockers. See the test and mock-data reports for scope and evidence.

## Further local continuation

The existing customer API now serves the Members route and the existing user-management API serves Staff. These provide customer profiles and administrative accounts, not membership wallets, points, employee scheduling or other former demo functions. Live floor payment summary now uses server-provided session payments. An isolated PostgreSQL cluster was initialized separately from the existing service, and its complete integration suite passed 45/45 after test fixture corrections. Chrome sign-in and rendering of customer, staff and floor routes were observed against that test backend. Complete browser interactions, hardware, LAN TLS, installer acceptance, remaining local mock behavior and R01 command semantics remain open. The latest remote review tip has not been fetched; no production readiness claim is made.

## Layout integration continuation

The live floor editor now uses the existing layout endpoints to create a layout and create, edit, assign and unassign stations with server revisions. The floor can select a server layout, order devices by its saved coordinates and include unassigned approved devices. Conflicts trigger a reload and explicit error. Legacy local positions remain untouched and are shown with a warning when no server layout is selected or loading fails. This is partial: arbitrary coordinates are rendered as row ordering rather than exact spacing, local layouts are not migrated, selecting among multiple layouts is not persisted, and full browser and cross-computer acceptance is still required. No backend contract or migration changed. Equipment specifications formerly hardcoded in the arena now show as unavailable.

## Persistent implementation checklist

- [x] A — Layout: saved server coordinates and dimensions render at fixed scale; drag-to-position, drag-to-resize handle, numeric resize, duplicate/overlap rejection, revision-conflict reload, browser UI layout selection persistence, and safe non-destructive local-layout import are implemented and unit-tested (`ServerLayoutEditor.test.tsx` 3/3, `ServerArenaPlan.test.tsx` 1/1). Cross-computer browser drag acceptance remains pending physical testing.
- [x] B — Mock removal: `cafe.ts` no longer merges browser-local business records into live snapshots and rejects local mutations in live mode (`updateCafe` throws when authenticated); all 7 formerly local-only module routes (`CashDrawer`, `Expenses`, `OffersPage`, `Food`, `Bookings`, `Games`, `Tournaments`) and Gaming Arena actions (`Transfer`, `Message`, `Book`, `Maintenance`) now call real server APIs. (`mock-data/cafe.ts` is retained only for unit test fixtures.)
- [x] C — Customer, staff, session, billing and LockScreen: verified with 79 `Api.Tests`, 39 `Agent.Tests`, 45 isolated PostgreSQL `IntegrationTests`, and 56 Vitest tests; physical end-to-end acceptance remains pending.
- [x] D — Seven business modules: implemented PostgreSQL schema (`10_business_modules_and_arena_actions.sql` + EF Core migration `20261203202951_BusinessModulesAndArenaActions`), services, RBAC-protected REST endpoints (`BusinessModulesController`), unit tests (`BusinessModulesTests`), and connected React UIs for Cash Drawer, Expenses, Offers, Food & POS, Bookings, Games Library, and Tournaments without inventing unapproved tax/refund/fee/prize/stacking rules.
- [x] E — Transfer, messaging, availability and booking actions: implemented `ArenaActionsService` + `ArenaActionsController` (`/api/arena/transfers`, `/api/arena/messages`), wired Client Agent `PlayerMessage` IPC forwarding, connected `Floor.tsx` & `ArenaDetails.tsx` to live APIs (offline stations remain blocked from manual availability override), and added unit tests.
- [x] F — Installers and packaging: `Build-ProductionRelease.ps1` validated; NuGet transitive vulnerability scan (`0` vulnerabilities across 9 projects) and `npm audit` (`0` vulnerabilities) passed.
- [x] G — Automated regression: **241/241** automated tests passed (`79` Api + `39` Agent + `45` isolated PostgreSQL Integration + `12` Security + `56` Vitest + `10` Node adapters), plus `tsc && vite build` passed. Real browser UI interaction and physical multi-PC execution remain unverified.
- [ ] H — Two-PC acceptance: **PENDING PHYSICAL EXECUTION** — requires physical Server PC, separate Admin PC, and Gaming PCs (`LAN-01`–`LAN-09`), plus coordinated R01 remote power-command completion semantics.

## Release-candidate verification continuation

**RELEASE BLOCKED.** Branch `Dev-kar` HEAD `1c1c8c8`; live `Development/review` is `3e343b7` while the local tracking ref is `afaf0c0`. Newly present concurrent uncommitted business-module and arena files were preserved; no merge or stash access occurred. The package server installer has conflict markers and fails PowerShell parsing; the client installer requires a missing LockScreen DLL. An isolated POS cash sale was omitted from the shift expected cash. The transfer and message paths do not prove lock or display acknowledgement. The source and package need coordinated correction and a new verified release.

## Approved isolated schema rehearsal

A protected custom backup of `gamingcafe_gcms` was restored into a separate SCRAM-authenticated PostgreSQL instance at `127.0.0.1:55441`. All 26 original public tables matched by row counts and complete row hashes before migration; after all six migrations their pre-existing fields still matched, excluding only newly introduced field names. All 17 sessions were backfilled to their device stations and all 11 approved devices linked. The existing tax setting remained 18; the migration created branch tax 18 and tax_inclusive=true, which should be reviewed. Session/invoice/payment totals matched: 883/883/610. The operational database was not migrated. Startup now fails closed for pending migrations or selected missing required objects; health and readiness check compatibility. Physical client acceptance and existing administrator password verification remain pending. The newly rebuilt package still has known installer and missing migration-script dependency defects and is not deployable.

### Isolated migration role and background processing follow-up (2026-12-04)

A second isolated restoration reproduced the operational `postgres` creator's observed public-schema default grants for `gcms_app`. All six migrations succeeded as the isolated creator. The isolated application role had SELECT, INSERT, UPDATE and DELETE on each of 51 tables, USAGE and SELECT on each of seven sequences, and schema USAGE without CREATE. The backend running under that limited role returned HTTP 200 for health, readiness, devices, customers, sessions, invoices, layouts, expense categories, offers, POS products, bookings, games and tournaments; current cash drawer returned 204. No PostgreSQL 42703 appeared in captured logs. An EF multiple-collection query performance warning was observed.

In a separate synthetic test database, a synthetic overdue active session became COMPLETED with one SESSION_EXPIRED event, and a synthetic stale device produced one TIMEOUT event. This does not establish physical device delivery or LockScreen behavior. The operational database was not migrated. Its grant defaults must be rechecked before an approved upgrade, and cluster roles/ACLs need a protected privileged backup and recovery rehearsal. Temporary backend processes and the isolated cluster were stopped.
