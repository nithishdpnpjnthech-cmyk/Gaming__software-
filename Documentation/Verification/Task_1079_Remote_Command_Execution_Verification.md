# Task 1079 remote command execution verification

Task 1079 requires validated remote execution, durable lifecycle history, safe expiry and retries, and Admin visibility. The implemented increment publishes a durable Admin history refresh when an ordinary command expires or reaches its deadline with an unknown outcome. Full execution confirmation remains dependent on command-specific evidence contracts.

## Requirement traceability

| Requirement | Existing implementation and limits | Task 1079 disposition |
|---|---|---|
| Validate command, target, permission, expiry and identity | `DeviceCommandService.DispatchCommandAsync` validates the allowlist, approved device and a 1–3600 second expiry, then allocates a durable command ID. `DeviceCommandsController` restricts submission to Admin and Super Admin and history to those roles plus Staff. The allowlist includes legacy session commands with no Agent execution handler. | Partially implemented. Approval is required for changes to the allowlist, branch or station scope, capability enforcement and request-level idempotency. A server-generated ID deduplicates neither a repeated HTTP submission nor a new operator request. |
| Persist queued, delivered, acknowledged, applied, failed and expired outcomes | `DeviceCommand`, `DeviceCommandLog` and `CommandLifecycleBackgroundService` persist command state and timestamps. A dispatch timestamp is a server attempt. There is no authoritative receipt or execution-start timestamp. | Partially implemented. This increment persists the deadline result, its command-history entry and the refresh outbox entry in one EF save. Receipt and execution-start events need R01 and A02 approval. |
| Reconnect, duplicate delivery, timeout and retry | `CommandJournal.ExecuteOnceAsync` persists intent and result, deduplicates by command ID and retains pending results. Reconnect uses `AgentHub` and Agent journal replay. Task 5 completion locks have a separate durable five-attempt policy. | Partially implemented. Keep power actions with ambiguous results out of automatic re-execution. Current-generation retirement and completion evidence remain R02 dependencies. |
| Expose history and publish results for A02 | The existing device command history API exposes persisted state and `live.ts` treats `CommandAcknowledged` as a history invalidation hint. | Implemented for ordinary deadline outcomes. Current client payload shape and event name are preserved. A versioned result event, log timeline and sanitized evidence projection need A02 review. |
| Test shutdown and reboot on authorized hardware and assess wake separately | `CommandExecutor` differentiates an accepted OS request from a confirmed transition. Backend wake sends a packet and reconnection alone remains unconfirmed. | Physical work pending separate authorization. Automated tests use simulated handlers. |
| Coordinate R01 and K01 and attach evidence | Existing JWT, enrollment, heartbeat, maintenance and outbox integrations are reusable. Local verification does not establish external owner review. | R01, K01 and A02 review pending. R02 applies to kiosk evidence and current-generation security. M02 applies if session or financial behavior changes. |

## Persisted lifecycle

| Stored status or evidence | Meaning |
|---|---|
| `PENDING` with `RequestedAt` and a creation log | Server accepted and queued the command. |
| `DISPATCHED` with `DispatchedAt` | Server attempted delivery. SignalR send completion gives no Agent receipt proof. |
| `SCHEDULED` | Agent reported OS acceptance of a power request. The physical result remains unconfirmed. |
| `SUCCEEDED` | Existing Agent result classification. Evidence strength depends on the operation and current validation. |
| `FAILED`, `UNSUPPORTED`, `REJECTED` | Existing negative outcomes. History carries a reason where available. |
| `EXPIRED` | Queued command passed its deadline before dispatch. |
| `UNKNOWN` | Delivery or execution outcome could not be established, including an attempted or scheduled command reaching its deadline. |

`ExpiresAt` is the deadline. `CompletedAt` and the command log record when the server settled the outcome. Completion-lock attempt count and next attempt are tracked independently. There is no separate ordinary-command receipt, execution-start, applied or timeout timestamp. Preserve absent evidence rather than assigning historical timestamps.

The ordinary deadline scan considers only expired pending, dispatched or scheduled rows and excludes session-completion locks. It writes a command log and a sanitized outbox payload containing the command and device IDs. The existing Admin audience and `CommandAcknowledged` history-refresh event are reused. The result stays in the history API. Consumers should tolerate duplicate or delayed refreshes. The command status concurrency token and the single relational save provide rollback of the dependent rows if another writer wins. The PostgreSQL test checks repeat reconciliation and savepoint rollback of state, history and outbox together. The existing outbox dispatcher is responsible for sending after persistence.

## Command evidence and retry policy

| Command | Current proof and remaining decision |
|---|---|
| GET_STATUS | The connected Agent takes a status snapshot and reports a heartbeat with its acknowledgement. R01 and K01 must approve evidence correlation and freshness expectations. Any future safe retry should use the same command ID and stop at expiry. |
| LOCK / UNLOCK | IPC acceptance is unconfirmed. R02 must approve current companion evidence and entitlement checks. Completion locks retain the Task 5 maximum of five attempts and exponential backoff. |
| SHUTDOWN / RESTART | OS acceptance is scheduled. Disconnect is ambiguous. Confirm shutdown independently and require a changed boot identity for reboot. Ambiguous execution is never a reason to automatically repeat the action. |
| SLEEP / HIBERNATE | The Windows API result can establish rejection or return from the request. Independent transition and resume evidence is still needed. Keep ambiguous results unknown. |
| WAKE | Existing transmission is evidence of packet emission. Authenticated readiness is a separate observation and does not establish causality. No wake packets were sent for this task. |
| Legacy session command values | Agent has no execution handler and reports failure. Change the server allowlist only under the agreed R01 contract. |

## Integration contract proposal

R01 should retain the server-issued command ID, authenticated target and original UTC expiry across delivery, receipt, execution and result. Persist a journal intent before side effects, a result after execution, and replay only the result after an ambiguous destructive action. A versioned receipt or execution-start event needs an attempt identity and authoritative generation before it can advance durable state. Older Agents remain on existing behavior and cannot assert the new milestones.

K01 should define the eligible current enrollment and operational readiness separately from heartbeat presence, maintenance and kiosk state. Delivery, result and reconnect must each recheck the relevant eligibility. Existing protected Task 7 paths own the current-generation and completion-lock gaps.

A02 should continue reading persisted history after reconnect. The existing notification payload is `{"commandId":"<uuid>","deviceId":"<uuid>"}`. A future version may add event ID, phase, execution outcome, attempt, server occurrence time, sanitized failure code, and per-command ordering. Approve that contract before changing the wire shape. The existing routes are `POST /api/devices/commands/dispatch`, `GET /api/devices/commands/{deviceId}` and the device-authenticated fallback `POST /api/devices/commands/ack`.

The existing command and log tables can represent additional milestones if the versioned contract defines source and correlation. Review event uniqueness and attempt ordering under concurrent acceptance before proposing a migration. No schema change is required for the deadline increment. Do not put bindings, credentials or raw exception details in history or result events.

## Physical acceptance and Wake-on-LAN

Use an explicitly authorized disposable Windows Agent PC and a separate Admin PC during a maintenance window with trusted HTTPS/WSS, current enrollment, no active customer session and verified manual recovery. Check authenticated readiness, GET_STATUS evidence, permission rejection, duplicate delivery, expiry, history, failure and timeout. Exercise disconnect, reconnect and lost-result recovery. Where R02 permits, verify actual desktop lock and unlock. For separately approved shutdown and restart, capture the physical power transition and compare boot identity before and after reboot. Verify no duplicated destructive action, preserve maintenance, and reconcile audit, A02 events and financial records.

Wake feasibility is conditional on wired NIC and firmware support, the Windows-supported power state, residual NIC power, an accurate MAC address, and permitted broadcast delivery on the target segment. Treat wireless, Fast Startup, shutdown wake, and cross-VLAN forwarding as separately verified cases. Restrict operators and target segments through existing authorization. In a separately approved test, record pre-test power state, packet emission, physical wake, boot evidence and authenticated readiness as separate facts. No settings changes are part of this task. [Microsoft Windows system power states](https://learn.microsoft.com/en-us/windows/win32/power/system-power-states) · [Microsoft NDIS power policy](https://learn.microsoft.com/en-us/windows-hardware/drivers/network/how-ndis-sets-the-power-policy-for-a-network-adapter)

## Source and commit separation

- Task 1079 changes `backend/GamingCafeApi/BackgroundServices/CommandLifecycleBackgroundService.cs`, adds `Tests/IntegrationTests/CommandDeadlineOutcomeTests.cs`, and adds this report. The existing service file was clean at the Task 1079 baseline. Its edit applies independently to committed Task 5.
- Task 6 remains a separate nine-file M02 change. Its persistence, billing and tests are protected.
- Task 7 remains a separate 22-file R02 change. The command service, controller, hub, Agent, journal, companion and Admin changes are protected. A broader Task 1079 change there needs an exact overlap review first.
- `ArenaDetails.tsx` is an unrelated working-tree fix and is excluded from each task.

The Task 1079 increment can be reviewed independently of Tasks 6 and 7. Any later Task 1079 scope that relies on R02 must follow approval and integration of that dependency. No staging or commit is part of verification.

## Verification evidence

### Conditional review — deadline and acknowledgement ordering

The ordinary deadline sweep reads eligible commands and saves with the existing status concurrency token. The committed Task 5 acknowledgement path independently attempts a guarded transition from `DISPATCHED`. The new PostgreSQL tests pause the sweep after it has selected the command and before it writes, then control which writer commits. They exercise the real Task 5 service and repository. The proposed Task 7 relational acknowledgement path remains a separate dependency.

| Order or evidence | Existing outcome | Proposed owner decision |
|---|---|---|
| Acknowledgement commits first | The stale sweep loses its optimistic update. Its deadline log and outbox save roll back. An identical acknowledgement is idempotent. | Keep the accepted outcome when current evidence and correlation are valid. |
| Deadline commits first | The command, deadline log and outbox commit as `UNKNOWN`. The later `SUCCEEDED` acknowledgement is rejected, even with a pre-deadline Agent timestamp. | Decide whether verifiable evidence of timely execution can reconcile an unknown outcome. An Agent timestamp alone is insufficient. |
| Agent establishes execution never began | The Agent journal returns `EXPIRED` without invoking the handler. If the server already settled `UNKNOWN`, it currently rejects the distinct late result. | Decide whether a verified non-execution result can reconcile the unknown state. |
| Execution begins after expiry | The Agent must refuse execution. Receipt or delivery creates no execution entitlement. | Retain this invariant under every retry and reconnect. |
| Duplicate or conflicting late result | The existing committed status governs. A duplicate can return the stored classification without a new log. A conflicting terminal result is rejected. | Require approved attempt and current-generation correlation for any later reconciliation. |
| Restart or interrupted save | An uncommitted sweep has no durable effects. A new context skips terminal rows already persisted. The test recreates the context; it does not simulate a process crash. | Preserve only durable milestones and never replay a destructive action based on an absent result. |

`SCHEDULED` in the existing acknowledgement path is valid only for `SHUTDOWN` and `RESTART`, where it means Windows accepted a request. A retry schedule is separate state and does not establish OS acceptance. The conditional increment changes tests and this report only. Changing the late transition would reach protected `Services.cs`, or the shared repository, and requires an agreed policy before implementation.

### Execution evidence review

For every command, queuing proves server acceptance and a dispatch timestamp proves a send attempt. Neither proves Agent receipt. The Agent journal records local intent and results, but the current result protocol does not furnish a separately authenticated execution-start milestone. On timeout after dispatch, persist `UNKNOWN` where the result cannot be established. Treat a verified Agent refusal before execution as distinct evidence.

| Type | Handler-level evidence today | Required before stronger classification |
|---|---|---|
| `GET_STATUS` | Connected Agent builds a status payload and sends a heartbeat. | Current authorized generation and command-correlated status samples. |
| `LOCK`, `UNLOCK` | Agent IPC result establishes a companion response. Ordinary commands can remain `UNKNOWN`. | Approved R02 observation evidence, entitlement and execution correlation. |
| `SHUTDOWN` | The OS process can reject or accept the request. Successful process exit yields `SCHEDULED`. | Independent shutdown evidence. Loss of connectivity is insufficient. |
| `RESTART` | Same request acceptance semantics as shutdown. | Trusted boot-generation change correlated with the command. |
| `SLEEP`, `HIBERNATE` | Windows suspend API reports rejection or returns from the request. | Command-specific transition or resume evidence. |
| `WAKE` | Server packet emission, then possible independent reconnection. | Approved target-side power and boot evidence. |
| `START_SESSION`, `PAUSE_SESSION`, `RESUME_SESSION`, `END_SESSION`, `UPDATE_SESSION_TIMER` | Legacy allowlist entries without a remote-command execution handler. Agent returns failure. | R01 review to align the allowlist and capabilities. Session notifications remain separate. |

### Owner review package

- **R01:** Approve receipt and execution-start milestones, authenticated attempt correlation and the late-result decisions above. Confirm that ambiguous destructive actions retain their command ID, and that restart and reconnect replay evidence without repeating the action.
- **K01:** Approve how current enrollment, credential revocation, application readiness, maintenance and power eligibility interact with a late result. Use the existing authorized device identity and readiness infrastructure. Do not treat a connection ID alone as proof of current authorization.
- **A02:** Keep the existing Admin history refresh and display `EXPIRED` separately from `UNKNOWN`, including command ID, device, deadline, completion time and sanitized failure reason. Approve any future versioned event with attempt, stage, occurrence time and ordering. Refresh history after reconnect and tolerate duplicate refresh events.
- **R02:** The protected Task 7 evidence, execution binding, atomic success acceptance, authoritative generation and stale-lock fencing remain prerequisites for stronger kiosk claims.

No formal owner approval is recorded for these proposals.

### Previous 14 PostgreSQL failures

The table compares the previously reported failures with fresh, independently migrated databases for pure Task 5 and Task 5 plus Task 1079. Full-suite outcomes share a database within each run. Where a clean single-test database changed the result, that evidence is noted separately. The names below are relative to the `GamingCafe.IntegrationTests` namespace.

| Test | Expected and observed | Task 5 / Task 1079 reproduction | Classification and correction |
|---|---|---|---|
| `StationMigrationTests.LegacyAndStationStart_UseSameRoute_AndAdminCanReviewAndAssign` | Legacy start expected 200 and produced 500. PostgreSQL rejected the `device_commands` insert because `completion_device_revision` is absent. | Fails in both full runs and both clean isolated runs. | Baseline scratch-schema fixture issue. Bring the fixture in line with committed completion-lock schema under the station owner. |
| `StationMigrationTests.UpAndDown_PreserveSessionsAndBackfillOnlyApprovedDeviceLinks` | After rollback, expected `to_regclass('stations') IS NULL`, got false. | Fails on both. | Baseline fixture issue. The scratch search path includes migrated `public`, so the unqualified lookup can resolve `public.stations`. Qualify the assertion to the scratch schema. |
| `AdminSessionSnapshotTests.AdminReconnectReceivesCurrentMembershipAndUtcTimersAcrossLifecycleAndTransfer` | Expected only the test's active sessions. The full run saw other active sessions. | Fails on both full runs and passes on separate fresh databases with both source versions. | Shared-database fixture contamination. Isolate its fixtures or scope membership assertions to the relevant operational scope under the session integration owner. |
| `PostgreSqlIntegrationTests.RealSignalR_AgentReconcilesStaleEventsAndReplayedOrderingWithCurrentSession` | Expected transfer and reconciliation. Transfer reached persistence and failed with `23503 audit_logs_user_id_fkey`. | Fails on both full and clean isolated runs before actor seeding. | Baseline audit actor fixture dependency. This error occurs after destination eligibility in those runs. It does not resolve LongPolling timing, readiness or authoritative replacement. |
| `PostgreSqlIntegrationTests.ConcurrentPauseAndTermination_UseLifecycleServicesAndPreserveLedger` | Expected a valid lifecycle outcome and preserved ledger. Audit insert failed with `23503 audit_logs_user_id_fkey`. | Fails on both. | Baseline fixture uses an audit actor absent from the migrated target. Seed a fixture-local actor and re-run the concurrency assertion. No ledger rule change. |
| `PostgreSqlIntegrationTests.PostgreSql_MaintenanceMode_BlocksNewSession_WithoutDestroyingActiveSession` | Expected maintenance eligibility and preservation of active play. Audit insert failed with `23503 audit_logs_user_id_fkey`. | Fails on both. | Same baseline actor fixture issue. Re-run with a persisted actor before inferring K01 maintenance state behavior. |
| `PostgreSqlIntegrationTests.PostgreSql_NetworkTypes_SessionLifecycle_InvoicePayment_And_TransactionRollback` | Expected lifecycle and billing invariants. Audit insert failed with `23503 audit_logs_user_id_fkey`. | Fails on both. | Baseline actor fixture issue. Persist the test actor before checking transaction and financial behavior. M02 rules are outside Task 1079. |
| `PostgreSqlIntegrationTests.PostgreSql_SessionTransitionsPreserveTimersAndRejectStaleWrites` | Expected session transition, timer and stale-write assertions. Audit insert failed with `23503 audit_logs_user_id_fkey`. | Fails on both. | Baseline actor fixture issue. Fix test setup under the session integration owner. |
| `PostgreSqlIntegrationTests.Customers_AdminCanCreateSearchAndDeactivate_StaffCanOnlyRead` | Authorized create expected 201, got 500. The test uses an unpersisted fixed audit actor. | Fails on both before actor seeding. | Baseline fixture dependency. Persist the actor before assessing customer authorization and audit behavior. |
| `PostgreSqlIntegrationTests.PostgreSql_ConcurrentCashConfirmation_WithSeparateTransactions_PreventsDoublePayment` | Expected one success and one rejection, counted zero successes. The fixture supplies a fixed staff ID without inserting that user. | Fails on both before actor seeding. | Baseline billing fixture dependency. Seed the audit and payment actor, then recheck one-winner behavior. |
| `K01LayoutTests.AssignmentsAreUniquePersistedMovableAndRevocationAware` | Authorized layout create expected 201, got 500. The issued Admin token uses a fixed actor missing from the migrated database. | Fails on both before actor seeding. | Baseline K01 fixture dependency. Persist the actor to reach assignment contention and revocation assertions. |
| `K01DeviceLifecycleTests.ConcurrentApprovalAndRejectionCommitExactlyOneTransition` | Expected one 200 and one 409, received two 500 responses. The fixed Admin actor is missing from the migrated target. | Fails on both before actor seeding. | Baseline K01 fixture dependency. Persist the actor before diagnosing the approval transaction. |
| `K01DeviceLifecycleTests.RegistrationHeartbeatTimeoutAndRevocationUsePersistedState` | Previously timed out awaiting a lifecycle observation. | Passes on both current comparison runs. | Historical intermittent result. Exact prior cause remains unproven. Observe under isolated K01 lifecycle testing before changing timing or readiness. |
| `SchemaCompatibilityTests.GuardRejectsPendingAndMissingObjectsAndAcceptsMigratedSchema` | Expected a migration diagnostic. The guard reported a missing customers column first. | Fails on both. | Baseline fixture and guard-validation precedence mismatch. Establish the approved check order or adjust the fixture to isolate one missing prerequisite. The compatibility implementation is protected Task 6 work. |

The separate actor diagnostic seeded only the fixed test user in a fresh disposable database. The K01 approval, K01 layout, customer authorization, and concurrent payment tests all passed there. The separate SignalR test also passed with that actor present. These runs establish the fixture dependency without changing the tests or establishing a readiness guarantee. No global settings were pre-seeded.

### Conditional verification results

| Verification | Current result |
|---|---|
| Independent solution builds | Debug and Release passed with zero warnings and errors against committed Task 5 plus Task 1079 only. The first build attempt used a constructor argument from pending Task 7. The test now uses the committed Task 5 constructor and real repositories. |
| Release Backend, Agent and Security | 115, 74 and 12 passed respectively, zero failed or skipped. |
| Focused authenticated and deadline integration | 5 passed. This includes both controlled commit orderings, rollback and repeated reconciliation, the existing HTTP acknowledgement test, and the expired-delivery test. Command-service tests also check repeat and conflicting results and cross-device rejection. |
| Pure committed Task 5 integration | 67 passed, 13 failed, 0 skipped of 80. |
| Final Task 5 plus Task 1079 integration | 70 passed, 13 failed, 0 skipped of 83. All three Task 1079 cases passed. An intermediate shared run had an extra race fixture failure. The deadline tests now use a nonparallel xUnit collection to keep other test hosts' sweepers out of the deliberately expired fixtures. The two competing writers inside the race test still run concurrently. |
| NuGet scan | Inconclusive because the NuGet service index was unreachable. |

The fresh PostgreSQL 17.11 cluster used a unique authenticated role, `gcms_1079_reg_owner`, and loopback port `57965`. The template and each clone were verified by database name, role, address and port. Only committed Task 5 migrations were applied. Baseline, final, focused and diagnostic fixtures used separate databases cloned from the pristine migrated template. The primary database was never contacted. No pending migration was applied.

The repeated frontend comparison with the same protected ArenaDetails fix showed 116 passed and 42 failed on Task 5, and 118 passed and 42 failed on Task 7 plus Task 1079. The failing test identities matched, as did the three TS2304 diagnostics for `refresh` and `notify`. The focused command and device-operations run reported four passed and 41 failed. No frontend source changed. This run did not perform physical acceptance. The disposable PostgreSQL cluster and test credential file were removed after verification.

### Preservation and incremental review

The working tree opened and closed on `Dev-kar` at `4d15cda5b781d03e79936343f5e16930cffe4460`, with 28 modified tracked paths, 7 untracked paths and an empty index. The nine Task 6 paths, 22 Task 7 paths and ArenaDetails.tsx were compared against the prior checkpoint and verified byte-for-byte after the work. Exact Git blobs and raw SHA-256 values are recorded in the external checkpoint opening and closing manifests.

**INDEPENDENT DEADLINE INCREMENT READY FOR LOCAL REVIEW — FULL TASK 1079 REMAINS OPEN.** The incremental candidate list is the three paths under Source and commit separation. The production hunks are the pre-existing deadline extraction and outbox enqueue. The new hunks are integration tests and verification documentation. Candidate message: `fix(commands): persist deadline outcomes and publish history refresh`. Full Task 1079 remains blocked by approved late-result policy, verifiable execution and current-generation evidence, and formal owner coordination. No staging or commit is authorized.

The isolated source copy started at `4d15cda5b781d03e79936343f5e16930cffe4460` and contained only Task 1079 code and tests. Debug and Release solution builds passed with zero warnings and errors. Release suites passed with 115 backend, 74 Agent and 12 security tests, all with zero failures or skips. The final deadline test passed against PostgreSQL, including repeat reconciliation, matching event field names and rollback. The existing HTTP acknowledgement test also passed in isolation.

The initial deadline fixture omitted the required requesting user. The PostgreSQL constraint rejected it before reconciliation. The fixture now supplies a valid user, and the targeted rerun passed. Intermediate full-suite runs reported 64 passed and 17 failed before that fixture correction, then 66 passed and 15 failed after it. The final full-suite run on the corrected implementation reported 67 passed, 14 failed and zero skipped, including a passing deadline test. Failures include schema and station fixtures, device lifecycle and layout cases, session snapshot interference, and transfer and billing tests. Their causes are not all established.

The three historical tests were rerun against pure committed Task 5 and all failed. Station start returned HTTP 500. The Admin snapshot assertion failed in the shared run. The SignalR test reached a transfer audit foreign-key failure. The latter confirms a baseline failure and leaves the separately reported destination-readiness error unclassified. The existing expired-delivery test passed alone on Task 5 and has failed within the Task 1079 full run when the deadline sweep won before the Agent acknowledgement. Late-result precedence requires contract review.

PostgreSQL 17.11 ran in a disposable loopback-only cluster at `127.0.0.1:55660` under `gcms_1079_owner`. The final database was `gcms_branch_stage1_test_1079_verified`. Target identities were checked before applying only committed Task 5 migrations. The cluster was stopped and removed. The pending Task 6 migration and the primary database were outside verification. The NuGet vulnerability scan was inconclusive because the feed was unreachable.

On pure Task 5, Vitest passed the 42 tests that could load and five suites failed before collection. TypeScript reported the existing ArenaDetails syntax error. With the preserved ArenaDetails fix, Task 5 reported 116 passed and 42 failed. The preserved Task 7 frontend with that same fix reported 118 passed and the same 42 failure identities, including the STAFF Start Session failure. Both corrected-source views had the three existing TS2304 diagnostics for `refresh` and `notify`. Task 1079 has no frontend changes, so the Task 7 and Task 7 plus Task 1079 frontend source views are identical.
