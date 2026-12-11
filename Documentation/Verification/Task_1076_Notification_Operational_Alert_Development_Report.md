# Jira 1076 and Jira 1110 K05 — Reliable notifications, operational alerts and audit visibility

## A. Executive summary

**Jira 1076** asks that authorized staff can see extension requests, command failures and operational problems through reliable notifications. **Jira 1110 K05** is its persistence and visibility subtask. Both use the same implementation and report.

The development changes add durable extension notifications, outbox attempt visibility, and operational alert transitions using the existing audit, outbox, SignalR and inbox paths. There is no duplicate outbox, incident table, heartbeat worker or notification controller. Runtime verification and all external approvals remain pending.

Original acceptance criteria remain: failed delivery retries without duplicate effects, authorized staff can see extension requests and failures, and audit records identify actor, target, time and outcome. Jira 1110 adds representative event generation and role visibility verification. All are pending. Neither issue is closed.

## B. Original five shared requirements

| # | Original requirement | Opening state | Local result | Dependency |
|---|---|---|---|---|
| 1 | Verify outbox persistence, retry, deduplication and final failure visibility | Durable queue, row locking and recipient uniqueness existed. Attempt history and poison classification were incomplete. | Preserved transaction-based at-least-once delivery. Added bounded configurable retries, send timeout, UTC attempt metadata, terminal audit and protected diagnostics. | Runtime fault injection and retry/dedup evidence pending. |
| 2 | Complete approved extension request review and notification lifecycle | Request/review concurrency existed. Dashboard notices were transient. | Request, approval and rejection enqueue atomically with existing writes. An authorized application failure leaves the request pending and records a safe failure independently when persistence is available. | K02 review and real concurrent approval tests pending. |
| 3 | Expose permission-protected audit and notification APIs; add stale agent, stuck command, kiosk mismatch and service/database alerts | K04 APIs and branch delivery existed. Device and command authority existed. Dedicated alert and recovery records were incomplete. | Reused protected reports/audit/inbox. Added persisted state transitions, terminal command attribution, and independent outage warning with later DB reconciliation. | Validate authorized/denied visibility and host-unavailable monitoring in deployed topology. |
| 4 | Define retention and operational thresholds with lead | Heartbeat and command expiry behavior existed. No approved cleanup windows found. | Added validated operational settings and prepared retention windows. Destructive cleanup stays disabled. Existing heartbeat and command timing remain authoritative. | Lead policy and activation approval pending. |
| 5 | Coordinate integration and test contracts with K02, K03 and M03; attach reviewed changes and relevant test evidence | Existing module handoffs available. No approval for this change. | Prepared one owner handoff, acceptance matrix and copy-ready status comment. | All owner approvals, actual evidence and attachments pending. |

## C. Fifteen implementation areas

Verification for every row is **NOT EXECUTED**.

| Area | Opening classification | Local result and evidence |
|---|---|---|
| 1. Outbox persistence | Already implemented | Existing `NotificationOutbox` and transactional producer model retained. New extension producers join existing saves in `Repositories.cs`. |
| 2. Retry and recovery | Partial | `NotificationOutboxDispatcher.DispatchPendingAsync` keeps row locks, persisted scheduling, bounded exponential retry and cancellation. Invalid envelopes fail immediately. |
| 3. Deduplication | Already implemented | Scoped uniqueness on `user_notifications(SourceOutboxId, RecipientUserId)`, session concurrency and receipt semantics retained. Postgres request-driven inbox catch-up only considers committed delivered items, leaving pending work to the dispatcher. |
| 4. Final failure visibility | Partial | Added first failure, last attempt, next retry, attempt ceiling, branch set and allowlisted related resource in `ReportsController.GetNotifications` and existing outbox tab. Final audit references the outbox ID. |
| 5. Extension review lifecycle | Already implemented | Existing request status concurrency token plus session concurrency protects approval/rejection and a single invoice/application. Existing roles and pricing preserved. |
| 6. Extension notifications | Partial | Existing `ExtensionRequestReceived` and `ExtensionReviewed` dashboard methods are dispatched from the durable outbox for request, decision and application failure. The Agent's review hint and timer synchronization remain. |
| 7. Audit APIs | Already implemented | Existing `GET /api/devices/logs/audit` authorization and K04 filtering retained. Projection adds branch IDs. New events have explicit actor type, action, identity where available and outcome. |
| 8. Notification APIs | Already implemented | Existing inbox counts, pagination, ID-based read, bulk read and branch/recipient filters retained. |
| 9. Stale agent | Partial | `DeviceOperationalAlerts.ReconcileAsync` opens once per stale episode from persisted heartbeat observations and closes on recovery or loss of applicability. Never-seen devices, maintenance and expected power states are excluded. |
| 10. Stuck and failed commands | Partial | Existing deadline reconciliation and completion-lock terminal paths emit safe audit and durable notices. Device ACK paths attribute the device. Command history stays authoritative and alerting never executes a command. |
| 11. Kiosk mismatch | Missing | Existing timeout worker schedules observation-only reconciliation. A durable observation starts the grace window, a fresh mismatch opens an alert, and a fresh match records recovery. |
| 12. Service and database failure | Partial | Existing workers report outcomes to `OperationalHealth`. Safe process logging and existing readiness are independent of notification persistence. The existing device loop probes and reconciles recoverable global incidents. |
| 13. Retention | External approval pending | `OperationalPolicy` validates proposed windows. There is no deletion job or destructive default. |
| 14. Operational thresholds | Partial | Central validated outbox attempt/backoff/send limits, kiosk grace and probe cadence; heartbeat and command rules remain unchanged. Lead confirmation of new operational defaults pending. |
| 15. Integration contracts | External approval pending | K02, K03 and M03 handoff and verification cases prepared below. |

Opening counts: 5 already implemented, 7 partial, 1 missing and 2 external-policy/handoff areas. The eight local gaps have source changes; two policy/handoff areas remain subject to external approval. No local blocker was identified by static review. None of the fifteen areas has runtime evidence from this execution.

## D. Notification architecture and workflow

Request and review writes persist the related audit and outbox records in the same EF save. The dispatcher keeps the existing Postgres `FOR UPDATE SKIP LOCKED` transaction and stable outbox identity. A process interruption rolls back an uncommitted claim. External SignalR sends can repeat if an interruption occurs before commit. They refresh state and do not reapply business changes. Durable inbox writes reuse the unique per-event/per-recipient constraint. Failed dispatch does not change request, command or session state. Live notification refresh after commit and HTTP fallback remain available.

A send counts as accepted by the server-side transport, without a client receipt guarantee. The terminal failure status and timestamps are durable even without SignalR. The existing admin outbox view polls for changes and shows safe categories and an allowlisted related ID. Bad payloads are terminal. A final outbox failure creates an audit record without recursively enqueueing another failed-delivery notification. No manual retry endpoint was introduced.

Existing K04 event-time scope remains authoritative. Known global events are SUPER_ADMIN only. Historical unknown scope remains restricted. An infrastructure incident is independently logged. No outbox or DB-backed audit record can be written while PostgreSQL is unavailable; the live process retains bounded per-component observations and reconciles them after recovery. A process crash before reconnection can lose the queued incident detail. A stopped/unreachable service or blocked startup needs external monitoring of the existing health/readiness endpoints and safe host logs. No external monitoring platform was added.

## E. Extension request lifecycle

- `POST /api/sessions/{id}/extension-requests` and authenticated Agent hub `RequestSessionExtension` use the existing request service. The new attributed path carries the authenticated human or device identity. The service checks the device's current session again before persistence. The request and `EXTENSION_REQUESTED` audit/outbox commit together.
- `GET /api/sessions/extension-requests/pending` remains human-role and branch scoped. `POST /api/sessions/extension-requests/{requestId}/review` remains ADMIN/SUPER_ADMIN. Approval updates the request, session, invoice, event, audit and notification together. Rejection commits reviewed state, actor, time, audit and notice together.
- A failure to apply a still-pending request records a safe independent failure audit and notice when the database is available. An already-decided competing request does not get a misleading failure notice. No invented expiry/cancellation automation or status was added. A pending failure remains eligible for a later authorized review under existing rules. Financial and timing logic remain in the same service.

## F. Operational alert matrix

| Alert | Authoritative trigger | Scope and evidence | Dedup and recovery |
|---|---|---|---|
| Stale Agent | Approved device previously seen, persisted heartbeat beyond the existing timeout; exclude maintenance and reported shutdown/sleep/hibernate | Device branch; inbox plus audit, no effect on connectivity state | Device lock and most recent durable transition limit to one open per episode. Fresh heartbeat recovers; administrative exclusion closes as no longer applicable. |
| Stuck command | Existing expiry yields EXPIRED or UNKNOWN without confirmed result | Command/device scope; audit and existing command refresh plus inbox | Existing terminal state and optimistic checks prevent repeating transition. Terminal evaluation is the resolution; no automatic resend. |
| Failed command | Terminal failure in dispatch, relational Agent ACK or completion-lock handling | Device and command event scope; safe status, system or device actor | Existing concurrency/replay checks. Command history supplies authoritative outcome. |
| Kiosk mismatch | Current epoch and online/fresh observation of LOCKED/UNLOCKED differs from desired state through grace | Device scope; audit and inbox | First observation persisted; device lock serializes transitions. Fresh convergence records recovery. Loss of fresh evidence does not itself resolve an open incident. |
| Background service failure | Outbox, timeout, timer or command lifecycle loop throws | Known global; SUPER_ADMIN through existing authorization, audit and inbox when available | Process observation coalesces repeats; persisted open/resolved pair. Successful subsequent loop records recovery. |
| Database failure | Existing timeout worker's connectivity probe cannot connect | Known global; independent log/readiness, later audit/inbox | Probe transition deduplicated. Successful probe reconciles retained failure and recovery. Restart/crash limitations in Section D. |
| Final delivery failure | Attempt cap reached or malformed envelope | Existing admin diagnostics and scoped audit; raw exception omitted | One terminal state per outbox ID; no recursive notice, no automatic manual retry. |

## G. Retention and thresholds

Existing heartbeat setting `heartbeat_timeout_seconds` defaults to 15 and applies the existing 10–3600 second envelope. Existing command `ExpiresAt` and completion-lock rules remain the source of deadlines. No new command duration or money rule was introduced.

`Operational` settings are startup-validated. Defaults are kiosk mismatch grace 30 seconds (1–3600), probe interval 5 seconds (1–60), max outbox attempts 5 (1–20), send timeout 15 seconds (1–120), and retry base/max 5/300 seconds (base 1–300, max at least base and at most 3600). These operational defaults preserve the existing retry cadence and provide a transition window for fresh kiosk observations. Lead confirmation is **PENDING**. Proposed `Retention` settings are `DeliveredDays` 30, `ReadInboxDays` 90, and `ResolvedIncidentDays` 180, each 1–3650. No cleanup executes. Lead must confirm dedup replay horizon, unresolved incident retention, audit/legal requirements, archive/recovery and final-failure retention before any cleanup implementation is activated.

## H. K02, K03 and M03 integration handoff

Local evidence: `K02_Final_Owned_Defect_Corrections_Verification.md` identifies backend session lifecycle ownership; `R01_R02_K02_K03_Handoff.md` identifies K03 command state, evidence and replay compatibility; `Documentation/Integration/K01_J05_M03_API_Contracts.md` identifies M03 Agent/telemetry and freshness contracts. No owner was contacted.

- **K02 — PENDING.** “Please review one transaction for extension decision, session, invoice and dashboard outbox. Confirm concurrent approval/rejection, poisoned and retried notification delivery, and reconnect ordering against the existing session revision contract. Return controlled transaction evidence.”
- **K03 — PENDING.** “Please review command ID, authoritative status and deadline notifications on ordinary and completion-lock paths. Confirm ACK replay, late results, UNKNOWN versus physical failure, no re-execution, and failure audit actor attribution.”
- **M03 — PENDING.** “Please review the stale and kiosk predicates against authenticated heartbeat epoch, observed-state freshness, maintenance and intentional power transitions. Provide recovery and two-PC evidence, including telemetry interruption and reconnect.”

## I. Acceptance verification

All expected results only. Execution **NOT EXECUTED**, evidence **PENDING**. Use approved isolated fixtures with a SUPER_ADMIN, ADMIN and STAFF with branch A, unrelated branch B, multi-branch and unassigned identities, and approved devices with real or authorized simulated Agent telemetry. Use synthetic error markers. Check UTC through API values and persisted raw timestamps. Inspect outbox/inbox/audit in the authorized environment only.

| Scenario | Action and expected persistence/delivery | Access and audit expectation |
|---|---|---|
| AC01 delivery | Process a valid committed event; original ID and one inbox row per eligible user, status DELIVERED, UTC attempt/delivery time | Authorized branch audiences only. No raw payload secrets. |
| AC02 transient/retry | Fail transport, observe PENDING, persisted timestamps and bounded next retry; recover transport and process same ID | Admin diagnostics shows safe pending category and timing. No duplicate read reset or business write. |
| AC03 poison/exhausted | Invalid payload fails permanently; exhaust a separate transient event. Unrelated rows proceed. | Admin diagnostics and failure audit reference exact event and safe category. No recursive outbox row. |
| AC04 interrupted/concurrent | Interrupt after a send before commit, restart with competing workers and replay | Duplicate network hints may occur, one durable inbox row per recipient/event; no duplicate extension or command execution. |
| AC05 request | Human POST or device hub request on active eligible session; pending persists with notification | STAFF assigned branch sees request; cross-device or cross-branch denied. Human/device actor, request/session target and UTC recorded. |
| AC06 approval | ADMIN approves pending request while duplicate/competing review runs | Exactly one session change, charge/invoice and review outcome. Staff cannot review. Correct human actor and branch. |
| AC07 rejection | ADMIN rejects separate request and replays same review | One rejected outcome and notification, no extension charge. Competing review blocked. |
| AC08 application failure | Inject eligible pricing/state/save failure before commitment | Request remains pending, no successful application; best-effort failure audit and notice if database available and still pending. Cross-branch denied. |
| AC09 stale/recovery | Stop valid heartbeat, repeat monitor cycles and resume | One open and one recovery; excluded maintenance/expected power conditions do not open. A-only, no B-only visibility. |
| AC10 stuck/failure | Expire nonterminal command; separately return a terminal failed ACK | Existing terminal statuses, command ID and branch in evidence. System actor for deadline; authenticated device actor for failed ACK. No re-execution. |
| AC11 kiosk | Observe authenticated persistent mismatch beyond grace; refresh observation and converge | One open/recovery, unchanged desired state, no stale or transitioning false alarm. Entitled branch only. |
| AC12 service/database | Interrupt monitored loop, then DB connectivity, then recover | Safe logs and readiness 503 where process reachable. Persist recovered incidents when DB available and process state retained. Global data SUPER_ADMIN only. |
| AC13 read authorization | Fetch/search/count/mark by own and foreign branch and user IDs, then revoke assignment | Unauthorized rows do not affect inbox counts or read mutations. ADMIN audit filter cannot infer hidden branches. Reconnect refresh uses authoritative data. |
| AC14 attribution | Compare approval, failed Agent ACK and stale-agent transition | Human user ID, device ID and system without invented user. Target, event ID, action, outcome, UTC, branch and permitted audience present. |
| AC15 sensitive data | Cause failure with synthetic credential markers and inspect feeds | Diagnostic categories only, no raw exception, token, connection string or stack trace. Existing Jira 1107 historical mask remains. |

Existing source coverage references include `Tests/IntegrationTests/DeviceFlowHttpTests.cs`, `Tests/IntegrationTests/PackagedMigrationTests.cs`, `Tests/SecurityTests/K04AuthorizationMatrixTests.cs`, and `Tests/BackendTests/NotificationsAndWalletTests.cs`. This is coverage context, not evidence of this change.

## J. Exact changes

| Path | Purpose |
|---|---|
| `Deployment/Scripts/ReleasePreflight.ps1` | Include the additive migration in existing release inventory. Opening local edits preserved. |
| `backend/GamingCafeApi/BackgroundServices/NotificationOutboxDispatcher.cs` | Attempt fields, timeout/backoff, poison handling, terminal audit, infrastructure observation. |
| `backend/GamingCafeApi/BackgroundServices/DeviceTimeoutBackgroundService.cs` | Schedule device alerts and outage reconciliation in existing worker. |
| `backend/GamingCafeApi/BackgroundServices/CommandLifecycleBackgroundService.cs` | Record deadline outcomes and health transitions. |
| `backend/GamingCafeApi/BackgroundServices/SessionCompletionLockDispatcher.cs` | Record terminal lock outcomes without changing K03 lifecycle. |
| `backend/GamingCafeApi/BackgroundServices/SessionTimerBackgroundService.cs` | Report monitored loop failures and recovery. |
| `backend/GamingCafeApi/Controllers/DeviceControllers.cs` | Return branch metadata from the protected audit view. |
| `backend/GamingCafeApi/Controllers/ReportsController.cs` | Add durable outbox attempt and safe related-resource diagnostics. |
| `backend/GamingCafeApi/Controllers/SessionsController.cs` | Pass authenticated human identity to extension creation. |
| `backend/GamingCafeApi/Data/DashboardEventAttribution.cs` | Apply delivery budget and existing branch attribution to new event contracts. |
| `backend/GamingCafeApi/Data/GamingCafeDbContext.cs` | Map attempt metadata and accept existing configuration injection. |
| `backend/GamingCafeApi/Data/Migrations/20261210140000_OperationalDelivery.cs` | Add attempt metadata and transition lookup index. |
| `backend/GamingCafeApi/Hubs/AgentHub.cs` | Pass validated device actor and use durable request notification. |
| `backend/GamingCafeApi/Models/Entities.cs` | Add UTC attempt metadata and transient actor attribution fields. |
| `backend/GamingCafeApi/Program.cs` | Register validated operational policy and health observations. |
| `backend/GamingCafeApi/Repositories/Repositories.cs` | Enqueue extension lifecycle outcomes transactionally and capture command failure/deadline at existing persistence points. |
| `backend/GamingCafeApi/Services/DeviceNotifications.cs` | Reuse existing producer for extension and terminal command notifications. |
| `backend/GamingCafeApi/Services/DeviceOperationalAlerts.cs` | Transition-based stale/mismatch detection and recovery. |
| `backend/GamingCafeApi/Services/NotificationsAndWalletServices.cs` | Add existing inbox presentation and keep PostgreSQL pending processing in dispatcher. Wallet code untouched. |
| `backend/GamingCafeApi/Services/OperationalHealth.cs` | Safe independent outage observation and audit reconciliation. |
| `backend/GamingCafeApi/Services/OperationalPolicy.cs` | Validate thresholds and proposed retention settings. |
| `backend/GamingCafeApi/Services/Services.cs` | Attribute extension/device outcomes, record apply failure independently and retain device review hints. |
| `frontend/GamingCafeAdmin/src/pages/NotificationsPage.tsx` | Surface outbox timestamps, branch/resource identity and refresh without UI redesign. Opening local edits preserved. |
| `Documentation/Verification/Task_1076_Notification_Operational_Alert_Development_Report.md` | Consolidated report for both issues. |

## K. Database and configuration prerequisites

Apply existing migrations through `20261209180000_HumanSecurityRevision`, `20261210120000_BranchEntitlements`, and `20261210130000_DashboardEventBranches`, followed by `20261210140000_OperationalDelivery`. The latter adds nullable UTC fields and an audit lookup index. Historical attempts retain unknown timestamps. No backfill, cleanup, or manual retry is performed. Rollback requires the previous compatible binaries and retention of the additive schema, or review of a verified backup and rollback plan. Use existing roles and explicit branch assignments. Do not activate deletion until approved policy and dedup horizon exist.

## L. Owner verification checklist

1. Review the source diff, restore/build on the approved host, and verify migration chain and release preflight. Back up the authorized test database, then apply the required migrations under the existing procedure.
2. Confirm threshold settings and roles/branches; keep retention cleanup disabled. Start the isolated backend and supported frontend, then connect authorized physical Windows Agent PCs.
3. Execute AC01–AC15 and the Jira 1110 matrix against those versions. Correlate API responses with persisted request, outbox, inbox and audit IDs. Verify no duplicate effects, role and branch restrictions, and no credential disclosure.
4. Exercise dispatcher restart, DB outage followed by recovery, and independent health/log visibility when the process is unreachable. Collect redacted evidence of recovery, and confirm deployment-level alert coverage with the lead.
5. Obtain K02, K03, M03 and lead reviews. Attach actual evidence to both Jira issues before acceptance.

## M. Git and file protection

Only local Git inspection with optional writes disabled was used. No GitHub, Jira, remote repository, or Git write access occurred. Opening staged inventory was empty. The opening untracked Jira 1107 report and existing unstaged files were preserved. The two overlap files identified above were extended in place. Existing Jira 1103 and 1107 reports, Jira 1078 security policies, and tests were not edited.

## N. Acceptance status

Local implementation and integration handoff are complete in source. Lead, K02, K03, and M03 approvals are **PENDING**. Automated, integration, API regression, physical Agent PC tests, verification builds, and database migrations are **NOT EXECUTED**. Deployment is **NOT PERFORMED**. Original acceptance, release clearance, and Jira closure are pending. Production readiness is **NOT VERIFIED**.

## Jira 1110 K05 — Persist operational alerts, notifications and audit events

**Parent:** Jira 1076 · **Assignee:** karthik.vpjntech · **Type:** Sub-task · **Priority:** High · **Due:** 9 December 2026.

The five original requirements and their shared implementation statuses are in Section B. Sections C–J give source evidence and the exact changed files for Jira 1110 as well as 1076. The new migration, scoped access constraints and runtime steps are shared. The additional acceptance criterion is to generate representative events and verify attribution and correct role visibility. This run prepared expected results only. No events were generated and actual evidence is **PENDING**.

### Representative event matrix

For each row check durable identity (outbox ID and applicable target/audit ID), UTC timestamps, safe category and payload, current branch/role delivery and inbox eligibility, replay/dedup, and recovery where indicated. All rows are **NOT EXECUTED**.

| Event | Expected record and attribution | Visibility and outcome |
|---|---|---|
| New extension request | `EXTENSION_REQUESTED`, request/session ID, human user or Agent device | Assigned operators see pending request and inbox entry. |
| Extension approval | `EXTENSION_APPROVED` outbox, session extension audit with reviewer and request ID | One committed extension/invoice; applicable branch notice. |
| Extension rejection | `EXTENSION_REJECTED`, reviewer, request ID and rejected outcome | No change to paid time; applicable branch notice. |
| Extension application failure | `EXTENSION_APPLICATION_FAILED`, reviewer and pending target, safe failure | Pending review preserved; no success claim, durable notice if persistence remains available. |
| Successful notification delivery | DELIVERED, last attempt and delivered UTC | One eligible inbox entry per event; transport acceptance is not a read receipt. |
| Transient notification delivery failure | PENDING, first failure UTC, last attempt UTC and next due | Scoped admins see safe category and retry schedule. |
| Notification retry | Same outbox ID, bounded retry and persisted attempt number | Existing inbox read state unchanged. |
| Duplicate event processing | Same source ID and recipient unique key | No duplicate inbox, extension application or command execution. |
| Final notification delivery failure | FAILED plus system audit targeting outbox ID | Scoped diagnostics and audit; no recursive failure notice. |
| Stale Agent | `STALE_AGENT_OPENED`, system and device target | Authorized branch inbox; fresh heartbeat can generate recovery. |
| Stuck command | `COMMAND_DEADLINE_OUTCOME`, system and command target | Existing terminal lifecycle controls. No automatic command retry. |
| Failed command | `COMMAND_FAILED`, command target, authenticated device actor on ACK | Correct eligible branch, safe terminal outcome. |
| Kiosk state mismatch | `KIOSK_MISMATCH_OPENED`, system, device, observed/desired states | Fresh persistent mismatch only, recovery on convergence. |
| Background service failure | `SERVICE_FAILURE_OPENED`, system and fixed component type | Protected global alert and safe independent log. |
| Database connectivity failure | Independent health/log signal, then `DATABASE_FAILURE_OPENED` after reconnection | SUPER_ADMIN only for persisted global data; no claim of DB writes during outage. |
| Operational incident recovery | Matching target's resolved event and safe recovery status | One recovery per observed incident, previously persisted evidence preserved. |
| Human-generated audit event | Extension reviewer `UserId` and request/session target | Authorized audit read only. |
| Device-generated audit event | Authenticated Agent ID in command failure audit details | Scoped audit read, no human actor invented. |
| System-generated audit event | Null human actor, explicit SYSTEM, target component/device | Branch or global visibility follows event attribution. |

### Role and audit attribution verification

| Identity / scope | Expected access |
|---|---|
| SUPER_ADMIN | Protected audit and outbox diagnostics, scoped and known global inbox events. |
| ADMIN assigned A | Review branch A extensions and see A audit/outbox data; no branch B or unknown/global infrastructure events. Multi-branch events require every affected branch. |
| STAFF assigned A | Pending requests and own eligible inbox/operational notices for A. Admin-only review, audit and diagnostics denied. |
| Human unassigned/deactivated or branch revoked | No unauthorized branch data in list, count, direct read or reconnect. Existing JWT revocation remains authoritative. |
| Device identity | Only existing authenticated device operations; no human inbox, audit or review routes. |

For human events compare `AuditLog.UserId` with the authenticated reviewer. For device events compare the safe `actorId` with the authenticated matching device claim. For system events expect explicit SYSTEM with no human account, target IDs where available, and UTC event time. Validate legacy audit rows without manufacturing missing attribution. No role visibility or attribution scenario has been executed.

**Jira 1110 status comment (ready to copy):**

> Local development for Jira 1110 K05 was completed with Jira 1076. The shared implementation persists extension notifications, operational transitions, retry and terminal failure evidence, and scoped audit records using the existing outbox and inbox. The consolidated Jira 1076 report includes representative event, role and attribution scenarios. Lead, K02, K03 and M03 reviews, migration application in an authorized environment, runtime verification and acceptance evidence are pending. Keep this subtask open.

**JIRA 1076 AND JIRA 1110 — LOCAL DEVELOPMENT COMPLETED — AWAITING LEAD APPROVAL, INTEGRATION REVIEW, TESTING AND ACCEPTANCE**
