# Device flow check

Verified on 2 December 2026. “Before” refers to the first verification pass, after its original fixes. The follow-up uses PostgreSQL, real HTTP requests and SignalR WebSockets through TestServer. Frontend tests exercise the service adapters. React behavior was traced in code.

Backend references below are relative to `backend/GamingCafeApi`, agent references to `client/GamingCafeClientAgent` and dashboard references to `frontend/GamingCafeAdmin`. `DeviceFlowHttpTests.cs` and `IntegrationWorkflowTests.cs` are in `Tests/IntegrationTests`.

| # | Scenario | Backend OK? | Agent OK? | Dashboard OK? | Test exists | Evidence (file:line) | Problem found |
|---|---|---|---|---|---|---|---|
| 1 | Register and re-register | Before and after, yes. A new device and its credential are Pending. Stores code, name, hostname, fingerprint hash, agent version, credential thumbprint, serial and subject, initial Unknown power state and supplied NICs. Same code and thumbprint reuse the device ID. Pending updates details, Approved returns the existing approval and Rejected can resubmit as Pending. Revoked codes or mismatched credentials return 409. | Before and after, reuses its saved identity and backend ID. | N/A | Yes, HTTP repeat registration. | `Controllers/DeviceControllers.cs:32`, `Services/Services.cs:294`, `Services/Services.cs:343`, `Agent/AgentWorkerService.cs:148`, `Communication/ApiClient.cs:48`, `DeviceFlowHttpTests.cs:24` | A new identity on the same hardware can create a separate Pending enrollment. The fingerprint is stored as metadata. |
| 2 | List Pending devices | Before and after, yes. SUPER_ADMIN, ADMIN and STAFF can read the Pending list. | N/A | Before and after, Pending list refreshes every 15 seconds. | Yes, HTTP and frontend adapter. | `Controllers/DeviceControllers.cs:172`, `AdminDashboard/src/features/device-operations.tsx:25`, `tests/service-adapters.test.mjs:109`, `DeviceFlowHttpTests.cs:53` | None found. |
| 3 | Approve, reject and review again | Before and after, approval stores operator and UTC timestamp, activates the credential and writes an audit entry. Repeat approval returns 200 without another write. Direct approval of Rejected fails. Rejection revokes credentials and records the operator. | Before and after, proceeds only after polling shows Approved and Active. | Before and after, approval and rejection refresh device queries. | Yes, HTTP actor, audit, repeat approval and reject checks. | `Controllers/DeviceControllers.cs:197`, `Services/Services.cs:438`, `Services/Services.cs:481`, `Agent/AgentWorkerService.cs:179`, `AdminDashboard/src/features/device-operations.tsx:165`, `DeviceFlowHttpTests.cs:53`, `DeviceFlowHttpTests.cs:73` | None found. |
| 4 | Challenge, signature and JWT | Before and after, Pending, Rejected and Revoked get HTTP 401 from challenge and login. Approved devices need a matching active, unexpired credential and a valid signed one-time challenge. After, existing device JWTs are also rechecked on requests. | Before and after, Pending keeps polling, Rejected and Revoked pause the polling cycle, and the HTTP client returns null for a denied challenge or login. | N/A | Yes, device proof, rejection and current credential checks. | `Controllers/AuthControllers.cs:56`, `Controllers/AuthControllers.cs:67`, `Services/Services.cs:98`, `Services/Services.cs:149`, `Agent/AgentWorkerService.cs:179`, `Agent/AgentWorkerService.cs:229`, `IntegrationWorkflowTests.cs:71`, `DeviceFlowHttpTests.cs:112` | Consumption of a previously issued token is now validated centrally. |
| 5 | SignalR connect, reject and revoke | Before, the connection closed on reject/revoke in the same process and selected hub methods rechecked credentials. After, JWT validation checks every request bearing a signed device token, and the hub filter checks each authorized device invocation. Reject and revoke close all tracked sockets on the API process. | Yes, tested using a live SignalR client. Installed-agent reconnect is **Not verified**. | Before and after, revoke refreshes device queries. | Yes, reject and revoke close WebSockets without another call. An expired credential on an otherwise Approved device invalidates both HTTP and a subsequent invocation. | `Program.cs:120`, `Program.cs:166`, `Program.cs:275`, `Hubs/AgentHub.cs:44`, `Hubs/AgentConnections.cs:24`, `Hubs/DeviceEnrollmentHubFilter.cs:12`, `Services/Services.cs:481`, `Services/Services.cs:511`, `DeviceFlowHttpTests.cs:89`, `DeviceFlowHttpTests.cs:112` | Fixed stale-token access to routes such as `/api/auth/me`. Immediate cross-instance disconnect is **Not verified** because connection tracking is process-local. |
| 6 | Single-command dispatch | Before, offline dispatch failed with the previous message and WAKE used the ordinary agent route. After, offline agent commands are recorded as FAILED with `Device offline`. WAKE uses server-side UDP broadcast on port 9 and reports packet send or failure. SUPER_ADMIN and ADMIN can dispatch. STAFF receives 403. The allowlist and Approved check apply to both. | Online receipt verified. Physical Wake-on-LAN and Windows power actions are **Not verified**. | Before, Wake was disabled. After, available and reports packet send or failure. | Yes, live dispatch, role and offline/Wake path tests. The Wake test checks the explicit failure when no eligible NIC exists. | `Controllers/DeviceControllers.cs:305`, `Services/Services.cs:595`, `Services/Services.cs:608`, `Services/Services.cs:662`, `AdminDashboard/src/features/device-operations.tsx:265`, `DeviceFlowHttpTests.cs:140`, `DeviceFlowHttpTests.cs:258` | A disconnect during send can still leave a record awaiting acknowledgement. The maintenance script handles expired records. A sent wake packet does not confirm the machine woke. |
| 7 | Execute and acknowledge | Before, legacy ACKNOWLEDGED rows could complete, HTTP acknowledgements did not publish, and duplicate hub acknowledgements could republish. After, only DISPATCHED transitions to SUCCEEDED or FAILED. Old EXPIRED payloads map to FAILED. Accepted first transitions atomically save result and log, then publish from either transport. Identical terminal-status retries return success without writes or notifications. Unknown IDs and conflicting terminal statuses are rejected. | Before, one HTTP fallback attempt. After, v1.0.1 uses up to three HTTP attempts, with 250 ms and 500 ms backoffs for transient failure. The hub method and payload still support older agents. | Before and after, history shows status, timestamps and failure text and polls every three seconds while commands are outstanding and within expiry. | Yes, WebSocket receipt, HTTP/SignalR acknowledgement, duplicate notification suppression, rejected legacy state, requester preservation and HTTP retry tests. Physical command effects are **Not verified**. | `Hubs/AgentHub.cs:245`, `Controllers/DeviceControllers.cs:358`, `Services/Services.cs:689`, `Repositories/Repositories.cs:263`, `Agent/AgentWorkerService.cs:283`, `Communication/ApiClient.cs:103`, `AdminDashboard/src/features/device-operations.tsx:104`, `DeviceFlowHttpTests.cs:140`, `DeviceFlowHttpTests.cs:206`, `Tests/ClientTests/AckFallbackTests.cs:13` | Fixed legacy state transitions, duplicate broadcasts, missing HTTP notification and unavailable retry/backoff. |
| 8 | History and audit actor | Before and after, history eagerly loads the requesting user and returns `requestedByUsername` in the existing response shape. Audit records the operator for review and dispatch. Registration, device auth, connection and acknowledgement have their own persisted records. | N/A | Before and after, history and administrative activity use the same adapters. | Yes, history requester and approval audit actor tests were already green before the follow-up. | `Controllers/DeviceControllers.cs:336`, `Controllers/DeviceControllers.cs:353`, `Controllers/DeviceControllers.cs:398`, `Repositories/Repositories.cs:230`, `DeviceFlowHttpTests.cs:53`, `DeviceFlowHttpTests.cs:140`, `tests/service-adapters.test.mjs:88` | The audit route is not a combined timeline of machine events. No history shape change was needed. |
| 9 | Bulk dispatch | Before, offline targets recorded the previous failure text. After, each offline agent target records FAILED and `Device offline`. WAKE uses the same sender as single dispatch. Both versions cap the submitted list at 50 and dispatch each distinct ID once. Unapproved and missing targets return a per-target error, and forbidden staff get a request-wide 403. | Same receive and execution path as single dispatch. Physical bulk execution is **Not verified**. | Before and after, the adapter retains per-target status and error. | Yes, mixed offline and Pending results, de-duplication, request limit and role checks. | `Controllers/DeviceControllers.cs:530`, `Controllers/DeviceControllers.cs:537`, `Services/Services.cs:608`, `DeviceFlowHttpTests.cs:181`, `AdminDashboard/src/services/device-operations.ts:10`, `tests/service-adapters.test.mjs:117` | No separate per-target permissions exist. |
| 10 | Dashboard updates | Before, accepted hub acks published, and HTTP acks did not. After, each accepted first ack publishes across either transport. | N/A | Before and after, approve/reject/revoke invalidate device queries and remote command history polls. After, Wake is enabled and the single-dispatch toast reflects the server outcome. Browser interaction is **Not verified**. | Yes, frontend adapter tests and production build. Browser component updates are outside the Node suite. | `Services/Services.cs:717`, `AdminDashboard/src/App.tsx:256`, `AdminDashboard/src/features/device-operations.tsx:104`, `AdminDashboard/src/features/device-operations.tsx:190`, `AdminDashboard/src/features/device-operations.tsx:318`, `tests/service-adapters.test.mjs:64`, `tests/service-adapters.test.mjs:117` | No command-history response or adapter shape change. |

## Bugs and gaps

1. **High, fixed** — A still-signed device JWT could be used on a generic authenticated HTTP route after revocation. JWT validation now checks current enrollment and credential, and the hub filter rechecks connected devices per invocation. Instant reject/revoke disconnect is covered on one API process. Cross-instance disconnect is **Not verified**. `Program.cs:166`, `Hubs/DeviceEnrollmentHubFilter.cs:12`, `DeviceFlowHttpTests.cs:89`
2. **High, fixed** — Accepted HTTP acknowledgements now notify the dashboard, and retries do not republish or rewrite terminal state. An old agent sending EXPIRED still receives a successful acknowledgement for the corresponding FAILED result. `Services/Services.cs:689`, `DeviceFlowHttpTests.cs:206`
3. **High, deployment action pending** — Offline dispatch reports a per-target failure for single and bulk. Existing expired DISPATCHED commands can be cleaned up using the script below. Production cleanup was not run. `Services/Services.cs:608`, `Database/Scripts/maintenance/fail_expired_dispatched_commands.sql:2`, `DeviceFlowHttpTests.cs:278`
4. **Medium, fixed** — Transient HTTP acknowledgement errors now retry with backoff. The old agent can continue using SignalR. `Communication/ApiClient.cs:103`, `Tests/ClientTests/AckFallbackTests.cs:13`
5. **Medium, verified** — The requester username was already fixed in the first pass and remained green during the follow-up. `Repositories/Repositories.cs:230`, `DeviceFlowHttpTests.cs:140`
6. **Medium, open verification** — A physical station, a browser session and a multi-instance deployment were unavailable. Wake packet receipt, physical power/lock effects, live dashboard interactions and cross-instance socket closure are **Not verified**. `Services/Services.cs:662`, `Hubs/AgentConnections.cs:24`, `AdminDashboard/src/features/device-operations.tsx:104`
7. **Low, outside this follow-up** — A unified audit timeline and per-device permission rules are absent. `Controllers/DeviceControllers.cs:398`, `Controllers/DeviceControllers.cs:530`

## Cleanup of expired dispatches

Run from the repository root with PostgreSQL credentials for the intended GamingCafe database. The preview executes the update in an explicit transaction and rolls it back. Review the returned command IDs and device IDs before applying.

```powershell
$deviceFlowDatabase = "your-gamingcafe-database"
psql -X -v ON_ERROR_STOP=1 -d $deviceFlowDatabase -c "BEGIN" -f Database/Scripts/maintenance/fail_expired_dispatched_commands.sql -c "ROLLBACK"
```

To apply the same cleanup to the reviewed database, replace the final `"ROLLBACK"` with `"COMMIT"`. The script affects only expired DISPATCHED rows with no completion timestamp and adds one FAILED command log for each updated row. Historical records use `Dispatch expired without acknowledgement` because their prior connectivity is unknown. Re-running the script skips previously cleaned rows. The integration test exercised both runs in a rollback transaction.

## Agent rollout

Upgrade approved Windows PCs running **1.0.0 or earlier** to **1.0.1** to get HTTP acknowledgement retry and backoff. Old agents still work over SignalR. The deployed fleet inventory was unavailable for this verification. Run this read-only query against the operating database and use the latest heartbeat as the version source. PCs with an unknown version need an installed-version check.

```sql
SELECT d.device_code, d.display_name,
       COALESCE(h.agent_version, d.agent_version) AS last_reported_agent_version,
       h.received_at AS last_heartbeat
FROM devices AS d
LEFT JOIN LATERAL (
    SELECT agent_version, received_at
    FROM device_heartbeats
    WHERE device_id = d.id AND agent_version IS NOT NULL
    ORDER BY received_at DESC
    LIMIT 1
) AS h ON true
WHERE d.registration_status = 'APPROVED'
ORDER BY d.device_code;
```

## Tests

| Suite | Before follow-up | After follow-up | Failed | Skipped |
|---|---:|---:|---:|---:|
| Backend xUnit | 23 | 23 | 0 | 0 |
| Windows agent xUnit | 11 | 13 | 0 | 0 |
| Integration xUnit | 13 | 18 | 0 | 0 |
| Security xUnit | 12 | 12 | 0 | 0 |
| **.NET total** | **59** | **66** | **0** | **0** |
| Frontend Node tests | 6 | 6 | 0 | 0 |

The first regression run failed for stale JWT acceptance, missing ack notifications, incorrect offline text and absent HTTP retries. The cleanup test first failed because the maintenance script was absent. The requester-shape test and permanent HTTP rejection case already passed. The final .NET solution run used an isolated artifacts directory because the workspace API binaries were open. Both repository solutions reference the same four test projects. The four older projects under Tests/GamingCafe.*Tests are outside both solutions and reference missing src/ projects. Frontend checks used `npm.cmd test` and `npm.cmd run build` from `frontend/GamingCafeAdmin`.

## A01 enrollment revision contract

`GET /api/devices/approvals/pending` includes the positive integer
`enrollmentRevision` for each row. Clients should capture the revision when
they open confirmation and submit it as `?enrollmentRevision=<value>` on the
existing bodyless approve or reject POST. Reviewing an outdated revision or
omitting it on a protected attempt returns HTTP 409. Refresh the queue and
open a new confirmation after a conflict.

Legacy callers can still omit the revision for attempt 1. The migration
requires an explicit revision for pre-upgrade pending entries, and any
rejected device that registers again advances its revision while keeping its
device ID and certificate binding. Repeating a registration that is still
pending keeps the same revision.

J01/K01 handoff for review: enrollment consumers should pass the captured
revision, and floor or station consumers should refresh on the existing
post-commit enrollment event without treating a pending revision as a new
device or station identity. This note records the implemented contract and
does not record owner approval.
