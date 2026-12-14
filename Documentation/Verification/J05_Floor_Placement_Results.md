# J05 — Save and reload PC floor placement through the layout APIs (results, 9 Dec 2026)

Assignee: Jagadesh. Branch `Dev-jag`. Full evidence: [K01_Floor_Layout_Persistence_Evidence.md](K01_Floor_Layout_Persistence_Evidence.md).

## Result

Done. Floor placement, naming and PC mapping are saved and reloaded only through `api/layouts`; nothing is kept in the browser. Save errors and conflicts are shown to the operator with the server's reason.

## Acceptance test: edit in one browser, verify in another

`Tests/IntegrationTests/J05LayoutTwoBrowserTests.cs` drives the layout APIs as two separate managers (Browser A = ADMIN, Browser B = SUPER_ADMIN, each its own user and client), plus a cashier (STAFF) and an anonymous client, against real PostgreSQL.

| Step | Expected | Result |
|---|---|---|
| A creates a layout, adds Seat 1 and Seat 2, maps PC 1 to Seat 1, moves Seat 2 | Saved, revision 5 | Pass |
| B fetches the layout | Sees both seats, Seat 2 at the new position, PC 1 on Seat 1 | Pass |
| Cashier views / edits / maps | View 200; edit 403; map 403 | Pass |
| Anonymous views / adds | 401 / 401 | Pass |
| B maps PC 1 to Seat 2 (duplicate PC) | 409 `DEVICE_MAPPED_ELSEWHERE` | Pass |
| B renames Seat 2 to "seat 1" (duplicate name) | 409 `DUPLICATE_STATION_NAME` | Pass |
| B maps a pending (unapproved) PC | 409 `DEVICE_NOT_APPROVED` | Pass |
| A and B move Seat 2 at the same moment from the same revision | One 200, one 409 `REVISION_CHANGED`; loser's position not applied; both browsers see the winner's | Pass |
| Losing browser retries with the old revision | 409 `REVISION_CHANGED` | Pass |
| Losing browser reloads, then maps PC 2 | Accepted; the other browser sees PC 2 on Seat 2 | Pass |
| Database after the run | Each PC mapped once; 7 audit entries (one per accepted edit) by A and B, none by the cashier | Pass |

Run on 2026-12-09 on a throwaway database `gcms_layout_test` (PostgreSQL 19, port 5434), dropped afterwards:

```
Passed GamingCafe.IntegrationTests.J05LayoutTwoBrowserTests.EditInOneBrowserIsSeenInAnotherAndConflictsAreReported [3 s]
Passed GamingCafe.IntegrationTests.K01LayoutTests.AssignmentsAreUniquePersistedMovableAndRevocationAware [4 s]
```

Admin frontend: 217/217 Vitest tests pass, including the editor showing conflict and permission errors, the editor button only for Owner/Manager, a second browser loading the saved layout, and old browser-stored layout ids being ignored.

## Commits

- `ffa5f86` Persist floor layout editing on the server and explain save conflicts
- `09f746d` Fix integration test build broken by the Dev-kar merge
- `9d2bd56` Add verification evidence for persisted floor layout editing
- J05 two-browser acceptance test and this results note

## Open items

- Review by the K01 and M03 owners (requirement 5).
- Group transfers: not approved for this issue, not included.
- Unrelated: 12 `SessionPricingAndLifecycleTests` unit tests fail on `Development/review` with or without these changes.
