# Persist PC floor layout and station editing — verification evidence

Branch `Dev-jag`, based on `origin/Development/review` @ `19fb6f9`. Commits `ffa5f86` (feature) and `09f746d` (integration test build fix).
Verification date: 2026-12-09. Database tests ran on a throwaway database `gcms_layout_test` (local PostgreSQL 19, port 5434), dropped afterwards. The working database `gamingcafe_gcms` was not used by any test.

## 1. State before this change

| Area | Finding |
|---|---|
| Backend contract | `api/layouts` (K01) already persisted layouts and stations in `pc_layouts` / `pc_stations`, with a `revision` per layout, unique `(layout_id, name)` and unique `device_id`, SUPER_ADMIN/ADMIN-only writes and audit logging. |
| Editor access | The `ServerLayoutEditor` existed, but the button that opened it was removed in `c279ff5`, so no one could reach it. |
| Save errors | Every 409 returned the same generic message ("revision, station name, position or device assignment conflicts"); the editor could not tell the operator what conflicted. |
| Browser storage | The chosen layout id was kept in `localStorage` (`gcms-selected-layout`); with no layout chosen the floor said it was "showing local positions". |
| Integration tests | The integration test project did not compile: merge `7267008` pasted a seeding block into the database identity check of `AdminSessionSnapshotTests`. |

## 2. Changed files

| File | Purpose |
|---|---|
| `backend/GamingCafeApi/Services/LayoutService.cs` | Conflict results carry a code: `REVISION_CHANGED`, `DUPLICATE_STATION_NAME`, `STATION_OVERLAP`, `STATION_HAS_DEVICE`, `STATION_ALREADY_MAPPED`, `DEVICE_NOT_APPROVED`, `DEVICE_MAPPED_ELSEWHERE`, `DUPLICATE_MAPPING`. Duplicate station names are rejected case-insensitively before the unique index. Unique-index violations from racing writers map to a code by constraint name. |
| `backend/GamingCafeApi/Controllers/LayoutsController.cs` | 409 body is `{ code, message }` with a message per code. |
| `AdminDashboard/src/services/layouts.ts` | `layoutSaveError` turns 409/401/403/404/400/network failures into operator messages; `deviceCode` on stations. |
| `AdminDashboard/src/features/floor/components/ServerLayoutEditor.tsx` | Shows the server's reason as an alert; on conflict reloads the saved layout and drops the unsaved local edit; client-side duplicate-name check; PC codes instead of ids; offline PCs marked. |
| `AdminDashboard/src/features/floor/pages/Floor.tsx` | "Floor layout editor" button restored for Owner (SUPER_ADMIN) and Manager (ADMIN). Layout choice no longer stored in the browser; the first saved server layout is shown. No "local positions" wording. |
| `Tests/IntegrationTests/K01LayoutTests.cs` | Asserts the `STATION_OVERLAP`, `DUPLICATE_STATION_NAME` and `REVISION_CHANGED` codes. |
| `AdminDashboard/.../ServerLayoutEditor.test.tsx`, `FloorLayoutPersistence.test.tsx` | New frontend tests (section 4). |
| `Tests/IntegrationTests/AdminSessionSnapshotTests.cs` | Build fix: identity check restored; `billing.tax_method` seed moved into the real seeding block. |

## 3. Development requirements

| # | Requirement | How it is met |
|---|---|---|
| 1 | Bind placement, naming and layout edits to backend contracts | Every create, move, resize, rename, delete, assign and unassign goes through `api/layouts`; nothing is written locally. |
| 2 | Validate PC identity, duplicate mapping and layout conflicts; show save errors | Server checks approval, unique mapping, duplicate names, overlap and revision; the editor shows the specific reason. |
| 3 | Reload persisted layout after refresh and restart; no browser storage as source of truth | Layouts are read from the API on every load; `gcms-selected-layout` is ignored and no longer written. |
| 4 | Handle concurrent edits and display conflicts | Each write sends the layout revision; a stale revision returns `REVISION_CHANGED`, the editor reloads and explains. Open dashboards refresh on the `LayoutChanged` SignalR event. |
| 5 | Coordinate with K01 and M03 owners; attach reviewed changes and evidence | This document and the commits above; owner review pending. |

Group transfers: not approved for this issue, so not included. No group transfer code exists in the repository.

## 4. Test evidence

### Backend integration test (real PostgreSQL)

`K01LayoutTests.AssignmentsAreUniquePersistedMovableAndRevocationAware` on `gcms_layout_test` after applying all 17 migrations:

```
Passed!  - Failed: 0, Passed: 1, Skipped: 0, Total: 1, Duration: 5 s - GamingCafe.IntegrationTests.dll (net10.0)
```

It covers: anonymous read → 401; STAFF create and assign → 403; overlap → 409 `STATION_OVERLAP`; duplicate name → 409 `DUPLICATE_STATION_NAME`; stale revision → 409 `REVISION_CHANGED`; two concurrent assignments of one PC → exactly one 204 and one 409; a direct database write of a duplicate mapping hits the unique index; moves across layouts; delete of a mapped station refused; revoked device credentials rejected.

Rows left in the database after the test process exited (data outlives the server process):

```
 name                                 | revision | stations | mapped_pcs
 K01-81676de519074f5fae1dfad72d099111 |        4 |        1 |          0

 action                  | count
 LAYOUT_CREATED          |     2
 LAYOUT_DELETED          |     1
 LAYOUT_RENAMED          |     1
 STATION_DELETED         |     1
 STATION_MAPPING_CHANGED |     4
 STATION_SAVED           |     3
```

### Frontend (Vitest)

Full admin suite: 24 files, 217 tests passed. New tests:

- the server's conflict reason is shown and the unsaved edit is dropped;
- a 403 shows a permission message and never "saved";
- a duplicate station name is rejected before any request;
- the editor button is shown to Manager, not to Cashier;
- a second browser (fresh query cache, empty storage) shows the saved layout fetched from `/layouts`;
- a layout id left in browser storage by older builds is ignored and nothing layout-related is written to storage.

### Known failures outside this issue

`GamingCafe.Api.Tests` has 12 failing `SessionPricingAndLifecycleTests`; the same 12 fail on `19fb6f9` without these changes.

## 5. Acceptance criteria

| Criterion | Result |
|---|---|
| Layout survives browser and server restart | Met: stored in PostgreSQL, read from the API on every load (section 4). |
| Unauthorized edits fail; duplicate mappings rejected | Met: 401/403 and 409 asserted by the integration test. |
| No local-only operational records remain | Met: no layout data or choice is kept in the browser. |
| A second browser sees the saved layout after fetching it | Met: frontend test; open browsers also refresh on `LayoutChanged`. |
