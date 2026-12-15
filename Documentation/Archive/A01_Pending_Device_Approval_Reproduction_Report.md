# A01 – Reproduce how operators reach pending device approvals

**Date** 4 December 2026 (IST)  
**Repository** `Dev-amr` at `e49520f`, compared with its first parent `e42e3ba`  
**Jira** [A01 / GCMS-1084](https://keerthanpjntech.atlassian.net/browse/GCMS-1084)  
**Overall status** BLOCKED for authenticated browser reproduction and live decisions. The Development API, PostgreSQL connectivity, readiness and unauthenticated pending-endpoint challenge passed. Route, shell gap, role rules and API contract were verified in source. Focused frontend automation passed.

## Objective and scope

Verify how operators reached pending device approvals before A01 and how the integrated floor works today. Check frontend routing, roles, the API contract and the J01/K01 dependencies. This run used source inspection and unauthenticated HTTP probes. The original local database was used only through health/readiness checks. Authenticated decisions require a separately approved isolated test environment.

## Route and primary shell gap

| Workflow | Operator path | Source and behavior |
| --- | --- | --- |
| Before `e49520f` | Sign in → Operations → Live floor map (`/floor`) → Operations → **Device approval** (`/devices`) → **Pending** | `AdminDashboard/src/App.tsx` mounted `DeviceApproval` from `features/device-operations.tsx`. It was already in the shell and loaded independently of the main café snapshot. The floor itself had no pending queue or review controls. Operators had to leave the map, locate the device on a separate screen, then return. |
| Alternate queue | System → **Pending approvals** (`/approvals`) | In the current shell this mounts `src/pages/PendingApprovalsPage.tsx` after café data loads. The repository also retains a route definition in `src/routes/AppRoutes.tsx`. Current `operations.html#/approvals` redirects to `/approvals`. |
| Current on `Dev-amr` | Sign in → Operations → **Live floor map** (`/floor`) → **Pending PC approvals** | `features/floor/pages/Floor.tsx` mounts `PendingPcReviewPanel`. It shows the queue and available last-seen data, confirms decisions for admins, prevents duplicate submission while busy and refreshes pending/inventory/café data. Pending devices stay out of the station map. The standalone `/devices` route is still available. |

Both main views use the three approval endpoints below and also read `GET /api/devices` for inventory data. The integrated views share the pending query and poll every 15 seconds. The legacy queue uses the same approval endpoints through `src/services/devices.ts`. The floor route depends on the café snapshot loading. A snapshot failure can therefore prevent access to the floor panel even when the standalone route can render its own error state. The [parent Jira issue](https://keerthanpjntech.atlassian.net/browse/GCMS-1058) reports unreliable access from the primary UI. The inspected parent commit shows a navigation gap within the shell.

## Reproduction and evidence

| Check | Status | Observed evidence |
| --- | --- | --- |
| Route and original floor gap | PASS | Compared `App.tsx` and `Floor.tsx` at the two commits. The integration commit adds the floor panel. |
| Floor component behavior | PASS | From `frontend/GamingCafeAdmin`, `npm.cmd test -- AdminDashboard/src/features/floor/pages/Floor.test.tsx` passed **9/9**, exit **0**. Mocked coverage includes pending identity and timestamps, exclusion from station tiles, stale-confirmation prevention, STAFF read-only UI and SUPER_ADMIN access to the standalone flow. |
| Frontend request shape | PASS | From the same directory, `node --test tests/service-adapters.test.mjs` passed **10/10**, exit **0**. Covers the pending route, bodyless decisions and forwarding the captured revision. |
| Combined test invocation | FAIL | `npm.cmd test -- AdminDashboard/src/features/floor/pages/Floor.test.tsx tests/service-adapters.test.mjs` exited **1**. The floor file passed all nine tests. The adapter file failed during import and registered zero tests. |
| Development API and PostgreSQL | PASS | The repository's Development API was already running at `http://localhost:5268` when checked. The process was left in place. Startup logs show Development and listening at 10:49:14 IST. The API process had established TCP connections to PostgreSQL at `127.0.0.1:5432`. The verified Development database is `gamingcafe_`, schema `public`. |
| Frontend route delivery | PASS | A temporary Vite server on `127.0.0.1:5173` served the dashboard HTML for `/floor`, `/devices` and `/approvals`. Direct calls to the API-only listener for `/floor` and `/devices` returned 404. This checks delivery of the app shell. Authenticated page content remains unverified. The temporary frontend server was stopped after the probes. |
| Unauthenticated pending GET | PASS | The live endpoint returned 401 with a Bearer challenge both directly and through the Vite proxy. |
| Operator permissions and API contract | PASS | Verified controller role attributes, review logic and frontend role gating in source. Existing adapter and component tests provide automated evidence. The unauthenticated GET was the only live authorization check. |
| Authenticated ADMIN and SUPER_ADMIN workflow | BLOCKED | No existing authorized ADMIN or SUPER_ADMIN test account, approved credential reference or authenticated test session was identified in the reviewed project material. No sign-in, device identity or status was captured from the UI. |
| Live approval, rejection, queue and floor refresh | BLOCKED | No isolated write-enabled test endpoint and no two pending device IDs explicitly designated for test decisions were available. The original database was excluded from decision testing. No decision was submitted. |
| Authenticated role checks and screenshots | BLOCKED | STAFF, ADMIN and SUPER_ADMIN rules were reviewed in source and available automated evidence. Live STAFF/403 and screenshot checks require approved test access. No screenshots were captured. |
| J01/K01 contract review | PASS | Read the implementation handoff and station contract and reviewed the Jira records. A confirmation request is drafted below. |
| J01/K01 explicit confirmations | BLOCKED | J01 shares review evidence but does not record A01 sign-off. K01 has no visible comments. Formal confirmation from both owners remains outstanding. |

**Why the combined invocation fails**

`npm test` invokes `vitest run`. The repository's Vitest configuration sets `environment: 'jsdom'` for the test files it collects. The adapter file uses Node's `node:test` runner and imports esbuild before executing its test declarations. In the jsdom worker, esbuild's import-time assertion `new TextEncoder().encode("") instanceof Uint8Array` evaluated to false. This is consistent with the encoder and typed-array constructor coming from different JavaScript realms. The failure occurred before any adapter assertion. The independent Node run loaded the module and passed all ten tests. No test code or configuration was changed. [Vitest config](frontend/GamingCafeAdmin/vitest.config.ts#L4) · [Adapter suite](frontend/GamingCafeAdmin/tests/service-adapters.test.mjs#L1) · [Exact test output](A01_Frontend_Test_Results.txt)

**Live HTTP evidence captured on 4 December 2026 at 12:29 IST**

```text
API 127.0.0.1:5268
GET /api/health                       200  status=Healthy, databaseConnected=true
GET /api/health/ready                 200  status=Ready
GET /api/devices/approvals/pending     401  WWW-Authenticate: Bearer
GET /floor                            404
GET /devices                          404

Vite 127.0.0.1:5173
GET /floor                            200  Dashboard HTML
GET /devices                          200  Dashboard HTML
GET /approvals                        200  Dashboard HTML
GET /api/devices/approvals/pending     401  WWW-Authenticate: Bearer
```

The evidence above is a summary of the live responses. It contains no tokens, credentials, or device or operator identifiers. Startup evidence is in [the local API log](backend/GamingCafeApi/logs/server-20261204.log#L147650). No screenshot files were created.

**Live steps when the isolated test environment is available**

1. Use the approved isolated environment and sign in with the existing ADMIN test account. Record the designated test enrollments' redacted IDs and pending revisions.
2. Open Operations → Device approval → Pending. Verify the test PC and the successful pending GET. Visit System → Pending approvals if validating the alternate entry.
3. Open Live floor map → Pending PC approvals. Verify the same ID appears in the queue and has no floor tile while pending.
4. As ADMIN, approve the enrollment designated for approval. Capture the bodyless POST and response, then verify queue removal, active credential, audit actor and floor refresh. As SUPER_ADMIN, reject the separate designated enrollment and verify queue removal, rejected status, audit actor and floor refresh.
5. Use the approved STAFF test account to check that it can read the queue and receives 403 on a decision. Use only an explicitly designated test ID. Capture redacted screenshots of both frontend paths and HTTP evidence, including a stale-revision 409 if exercising resubmission.

## Operator roles

| Operator role | List pending | Approve | Reject |
| --- | --- | --- | --- |
| STAFF | Yes | No | No |
| ADMIN | Yes | Yes | Yes |
| SUPER_ADMIN | Yes | Yes | Yes |

These rules come from the API role attributes, with matching review controls in both dashboard views and the alternate queue. The shell maps SUPER_ADMIN to Owner, ADMIN to Manager and STAFF to Cashier for navigation. The API uses JWT bearer authentication. The pending query filters by `PENDING` and applies no branch predicate in this handler or its repository query. [Shell role mapping](frontend/GamingCafeAdmin/AdminDashboard/src/App.tsx#L121) · [Review controls](frontend/GamingCafeAdmin/AdminDashboard/src/features/device-operations.tsx#L141)

## Backend contract

Prefix `/api/devices/approvals`. [Controller](backend/GamingCafeApi/Controllers/DeviceControllers.cs#L212), [service](backend/GamingCafeApi/Services/Services.cs#L451) and [repository](backend/GamingCafeApi/Repositories/Repositories.cs#L103).

| Request | Purpose and inputs | HTTP 200 |
| --- | --- | --- |
| `GET /pending` | List pending devices. STAFF, ADMIN or SUPER_ADMIN. No request body. | JSON array, including `[]` when empty. Fields are `id`, `deviceCode`, `displayName`, `hostname`, `hardwareFingerprintHash`, `agentVersion`, `createdAt`, `thumbprint`, `enrollmentRevision` and `networkInterfaces` (`interfaceName`, `macAddress`, `ipAddress`, `isPrimary`). Last seen comes from inventory in the floor panel. |
| `POST /{id}/approve` | Approve a pending enrollment, activate its credential and audit the actor. ADMIN or SUPER_ADMIN. GUID path ID, no request body. Send `?enrollmentRevision=<int>` from the queue. | `{"message":"Device approved and credential activated.","deviceId":"<guid>"}` |
| `POST /{id}/reject` | Reject a pending enrollment, revoke its credentials and audit the actor. ADMIN or SUPER_ADMIN. Same path/query contract. No request body or rejection-reason field. | `{"message":"Device rejected.","deviceId":"<guid>"}` |

- **401** for missing or invalid bearer authentication on all three endpoints. **403** for an authenticated caller without a listed role, including a STAFF decision request.
- **404** on POST when a valid GUID has no device, with `{"message":"Device not found."}`. A malformed GUID fails route matching. GET has no device-specific 404.
- **409** on POST for a non-pending status or revision mismatch, including a repeated decision after the first succeeded. Approval also requires exactly one pending credential. EF concurrency conflicts return 409 with a refresh message. Conflict responses carry `{message}`. GET has no explicit 409 path.
- Omitted revision is treated as **1** for legacy callers. Always send the revision captured when opening the confirmation. Reload and open a new confirmation after 409. A non-integer query value fails model binding with **400**. Review persistence failures caught as `DbUpdateException` return **500** with a correlation ID.

## J01 and K01 dependencies

- **J01 (Jagadesh)** covers the shell and deep-link contract. Its owner reports browser and deep-link checks, one SignalR connection and sharing the A01/A02 contracts for review in [J01 comment 10118](https://keerthanpjntech.atlassian.net/browse/GCMS-1086?focusedCommentId=10118). This is owner-reported evidence from the J01 review branch. For enrollment, the repository handoff and implementation show that repeated pending registration retains the device ID, certificate binding and revision. Eligible rejected resubmission keeps the same identity and advances the revision. Agents proceed to challenge/login only after approval with an active credential. Confirm the revision-aware requests, shell parity and one-connection behavior with Jagadesh for the integrated build. [J01 issue](https://keerthanpjntech.atlassian.net/browse/GCMS-1086) · [Enrollment handoff](docs/DEVICE-FLOW-CHECK.md#a01-enrollment-revision-contract)
- **K01 (Karthik)** covers approval endpoint and role verification and agreement on layout contracts. The station foundation adds a trigger that can create a station linked to a newly approved device and preserves existing operator-managed assignments. The station API allows STAFF to list and ADMIN/SUPER_ADMIN to mutate. Assignment requires an approved device in the same branch, with a unique device link. The current floor adapter projects approved devices into tiles keyed by device ID. Consumers should refresh on the post-commit `DeviceEnrollmentChanged` event and preserve the distinction between device identity, enrollment attempt and station identity. Confirm identity and layout mapping, refresh behavior and integrated test evidence with Karthik. The K01 issue was In Progress and had no visible comments or attachments at review time. [K01 issue](https://keerthanpjntech.atlassian.net/browse/GCMS-1085) · [Station contract](docs/STATIONS-STAGE-2.md) · [Floor live adapter](frontend/GamingCafeAdmin/AdminDashboard/src/services/live.ts)
- **NOT VERIFIED** for owner sign-off. The repository records the handoff and test contracts. No explicit A01 approval from either owner was found in the reviewed Jira records.

**J01 confirmation request to Jagadesh (unsent)**

> Jagadesh (J01), please confirm that the integrated build keeps `/floor` and `/devices` reachable under the same authenticated shell, uses one SignalR connection, and sends the enrollment revision captured at confirmation. Please share the test evidence for those checks.

**K01 confirmation request to Karthik (unsent)**

> Karthik (K01), please confirm the pending/approve/reject role and revision contract, including stale-review 409, and the expected device-to-station mapping and queue/floor refresh after a decision. Please share the integration test evidence and call out any unresolved layout dependency.

## Local PostgreSQL migration issue

**PASS** for local schema repair and API readiness. The earlier `42703: column d.enrollment_revision does not exist` came from a missing model column. In the separately authorized repair, EF recorded all four migrations through `20261203122000_EnrollmentRevision` on `127.0.0.1:5432/gamingcafe_`, schema `public`. The column now exists, and the repair checks confirmed all 28 then-pending enrollments had revision 2. No migrations or database writes were performed by this follow-up investigation. [EF mapping](backend/GamingCafeApi/Data/GamingCafeDbContext.cs#L216) · [Migration](backend/GamingCafeApi/Data/Migrations/20261203122000_EnrollmentRevision.cs) · [SQL](Database/Scripts/09_enrollment_revision.sql)

## Final evidence index

| Evidence | Location |
| --- | --- |
| Reproduction findings, prior unauthenticated HTTP results and final checklist | [A01 report](A01_Pending_Device_Approval_Reproduction_Report.md) |
| Independent runs and combined-run diagnostic, with exact commands, exit codes and console output | [Frontend test results](A01_Frontend_Test_Results.txt) |
| Shell routes, floor panel, standalone view and post-decision refresh | [Shell routes](frontend/GamingCafeAdmin/AdminDashboard/src/App.tsx#L278) · [Floor panel](frontend/GamingCafeAdmin/AdminDashboard/src/features/floor/pages/Floor.tsx#L283) · [Device review views](frontend/GamingCafeAdmin/AdminDashboard/src/features/device-operations.tsx#L171) · [SignalR refresh](frontend/GamingCafeAdmin/AdminDashboard/src/services/live.ts#L37) |
| HTTP method, role attributes, review guard and adapter requests | [Approval controller](backend/GamingCafeApi/Controllers/DeviceControllers.cs#L212) · [Review service](backend/GamingCafeApi/Services/Services.cs#L451) · [Frontend API adapter](frontend/GamingCafeAdmin/src/services/devices.ts#L41) |
| Automated coverage | [Floor tests](frontend/GamingCafeAdmin/AdminDashboard/src/features/floor/pages/Floor.test.tsx) · [Adapter tests](frontend/GamingCafeAdmin/tests/service-adapters.test.mjs) · [Existing backend HTTP tests, inspected only](Tests/IntegrationTests/DeviceFlowHttpTests.cs#L175) |
| Dependency contracts | [Enrollment handoff](docs/DEVICE-FLOW-CHECK.md#a01-enrollment-revision-contract) · [Station contract](docs/STATIONS-STAGE-2.md) |

## Closure decision

**Keep A01 open.** The report, frontend test output, source references, prior read-only HTTP evidence and unsent handoffs are ready for Jira. The combined test-run failure is documented and the supported independent commands pass. No Jira updates were made.

**Required test access**

- Approved frontend and API URLs for an isolated GCMS environment on the reviewed build, with PostgreSQL readiness confirmed, SignalR enabled and permission to make the two designated test enrollment decisions. The original database is excluded.
- Existing approved ADMIN, SUPER_ADMIN and STAFF test sessions or credentials delivered through the approved channel. STAFF must have no ADMIN or SUPER_ADMIN role so that the expected 403 is meaningful.
- Two distinct pending test enrollments with known GUIDs and current revisions. The ADMIN approval target needs exactly one pending credential. Specify which test ID may be approved and which may be rejected. Exercise STAFF 403 against a designated ID before the authorized decision, then verify the enrollment remains unchanged.
- Permission to capture redacted queue and network evidence and inspect resulting enrollment, credential, audit and floor state. Capture authenticated pre/post queue evidence for both decisions and record the STAFF read and forbidden decision.

**Draft request to the project owner (unsent)**

> Please provide the isolated GCMS frontend and API URLs and access to existing ADMIN, SUPER_ADMIN and STAFF test accounts through the approved credential channel. Designate one pending device ID for ADMIN approval and another for SUPER_ADMIN rejection. Confirm that these test writes, STAFF 403 verification, and redacted screenshots and network evidence are authorized.

Once access is confirmed, run the live steps, capture redacted browser and HTTP evidence for both routes, and obtain explicit J01 and K01 confirmations before closing A01.
