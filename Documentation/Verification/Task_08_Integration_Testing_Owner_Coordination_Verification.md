# Task 8 — K02 backend integration verification

**GCMS · Karthik V · 8 December 2026**

This report covers Tasks 1–7 for Jira parent **1075** and K02 subtask **1095**. It also covers compatibility with the existing K03 deadline worker for **1079** and **1089**. The stack is .NET 10, ASP.NET Core Web API and Kestrel, EF Core 10 and Npgsql, PostgreSQL 17, SignalR, and JWT/RBAC.

The focused PostgreSQL cases passed for session transitions, idempotency, completion dispatch, acknowledgement rollback and replay, financial finalization, command deadlines, and Admin reconnect. The Agent build, protected-module integration and physical acceptance remain open. Production release and Jira closure require separate owner decisions.

**Status — TASK 8 — PARTIALLY COMPLETED — INTEGRATION BLOCKERS REMAIN.**

## Opening state and test workspace

`Dev-kar` opened clean with an empty index at `c17968bc407fe91d47231a04a7173c47e2f90e5a`. The Task 7 increment was committed at that HEAD, directly above the prior opening baseline `8c4155ab3e9ea9dc626838021c0d623d3a79ccb2`. The opening log was `c17968b 8c4155a d68a40d 1d879ab 2cd6846 20afe98 bd5e88e 498f295 6fc2b73 bc5cd90`. There were zero modified tracked files, nonignored untracked files, staged paths, or unrelated local edits. Both opening diff checks passed.

The opening read-only manifest `gcms-task8-c17968b-opening.sha256` under the local temporary directory records raw SHA-256 for 586 tracked paths, including 195 protected Agent, WPF, DTO, frontend and Agent test paths. Builds use a Git archive extracted under `%TEMP%/gcms-task8-c17968b/source`. Only this report is a repository deliverable. Test source, runtime source, migrations and Task 1–7 reports are preserved.

## Build, isolation and exclusion controls

- The API Debug and Release builds passed. The temporary independent integration assembly built with zero warnings and errors. The unmodified Agent project still reports four CS0103 errors in `AgentWorkerService.cs` at lines 433, 437, 439 and 440.
- The backend suite recorded **124 passed, 2 failed**, matching the committed Task 7 opening baseline and Task 7 candidate by failure identity. Failures were `AcknowledgeCommand_EnforcesWakeScheduledAndDistinctFailureRejectedUnsupportedRules` and `RemoteCommandsAndAcknowledgements_DoNotAlterActiveOrPausedSessionTimers`.
- The security suite recorded **13 passed, 3 failed**, with the same Windows PKCS#12 import failure identities as both historical source views. The failing methods are `ActualHttpsConnections_EnforceTrustedCa_IpSan_Hostname_Expiry_Eku_And_Rotation`, `EphemeralLanCertificates_RejectExpiredAndMismatchedHostnames_AndRequireServerAuthEku` and `PrivateKeyStorage_EnforcesRestrictedAcl_And_PreservesRsaKeyAccess`.
- PostgreSQL **17.11** ran in a newly initialized cluster on **127.0.0.1:51513** as **gcms_t8_owner**. Before migration or application/test writes, the verification script checked each target's actual database name, server address and port, role, version and data directory. The explicit migration connection, expected database and isolated-only guard targeted `gcms_t8_template`. Existing migrations were applied there, then the focused and regression databases were cloned from that template. The migration scratch target `gcms_branch_stage1_test_gc_ms_t8` was verified separately. The unit and security environment also received explicit verified disposable targets. `identities.log` and `migrations.log` preserve the checks and migration output.

The Agent compile blocker was reproduced before building the temporary PostgreSQL harness. It excluded exactly four source files and the Agent project reference from the archived-copy integration build. Counts are static Fact and InlineData case counts. These blocked cases were never discovered or executed by the reduced assembly.

| Excluded file | Cases | Dependency and owner review |
|---|---:|---|
| `DeviceFlowHttpTests.cs` | 63 | Agent types in device workflow and command tests. R01 build repair, K01/K03 integration review. |
| `IntegrationWorkflowTests.cs` | 2 | Agent dependency in integration workflow. R01 build repair, M01/M03 integration review. |
| `ObservedLockRecoveryTests.cs` | 6 | Agent worker, journal and simulated companion integration. R01 build repair, R02/K02 acknowledgement review. |
| `PostgreSqlIntegrationTests.cs` | 16 | Agent dependency in PostgreSQL integration flows. R01 build repair, M01/M03 integration review. |
| **Total blocked by build** | **87** | Backend-only coverage is reported from the independently executable assembly. |

## Regression comparison and failed inventory

| Suite | Historical committed baseline `8c4155a` | Historical Task 7 candidate | Fresh Task 8 at `c17968b` |
|---|---:|---:|---:|
| Backend | 124 passed, 2 failed | 124 passed, 2 failed | 124 passed, 2 failed |
| Security | 13 passed, 3 failed | 13 passed, 3 failed | 13 passed, 3 failed |
| Independently executable PostgreSQL regression | 55 passed, 1 failed | 56 passed, 1 failed | 55 passed, 2 failed |

The historical comparison uses `%TEMP%/gcms-k02-8c4155a` logs. The five Task 7 code/test files in the current commit match the historical tested candidate contents after line-ending normalization. The fresh run executed 199 cases across the three suites, with 192 passes, seven failures and zero skips. The 87 compile-blocked cases are additional to that count. The seven focused groups overlap the regression assembly.

The station workflow failed in all three comparisons. The fresh PostgreSQL run also failed `AdminReconnectReceivesCurrentMembershipAndUtcTimersAcrossLifecycleAndTransfer` at its initial global-empty assertion (line 84), before starting its own sessions. A read-only post-run query found five active and one paused session in the combined database, all belonging to other cases. The same current test passed alone on the fresh snapshot database, which had no live sessions after the run. The earlier checkpoint's baseline comparison also recorded the same nonempty-membership assertion. This is an additional failure relative to the last matched Task 7 run. The evidence points to an order-sensitive shared fixture. J03/M01/M03 should arrange independent initial database state for the global-empty scenario and rerun the broad suite.

The full Debug solution build was attempted after the integration runs and failed on the four existing Agent CS0103 errors. The API Debug and Release builds succeeded independently. The affected Agent and Agent-dependent tests remain blocked.

## Jira requirement traceability

The test names below are lookup fragments. Saved run evidence is under `%TEMP%/gcms-task8-c17968b`. Test cases that supply observations or use an in-process SignalR caller exercise the backend contract using simulated device behavior.

| 1075 / 1095 requirement | Source and method | Test and evidence | Acceptance coverage and limit |
|---|---|---|---|
| Supported session transitions | `Services.cs`, `GamingSessionService.StartSessionAsync`, `PauseSessionAsync`, `ResumeSessionAsync`, `ExtendSessionAsync`, `EndSessionAsync`, `CancelSessionAsync` | `SessionManagerHttpTests`, `CompetingExpiryEndAndCancellationFinalizeOnceAndExhaustionIsVisible`, `FailedIntentInsertRollsBackCommercialCancellation`, `lifecycle.log` | Transition, authorization, terminal-state and rollback coverage. Separate deterministic pause/resume, extension/expiry, and start/completion race schedules remain outside this evidence. |
| Single live session per device and station | `Repositories.cs`, `CreateSessionWithPowerCommandGuardAsync` and `SaveSessionAsync`. `04_business_session_schema.sql` and `07_stations.sql` | `ConflictingConcurrentStartsHaveOneWinner`, `StationIndex_RejectsConcurrentStartsWithDifferentDevices`, `idempotency.log`, `regression.log` | Real PostgreSQL concurrent cases. The separate legacy/station HTTP workflow is tracked with the regression failures. |
| Durable session operation idempotency | `SessionIdempotencyAttribute.cs`, `SessionIdempotencyFilter.OnActionExecutionAsync` | `SessionOperationIdempotencyTests`, `idempotency.log` | Six operation types, conflict, authorization, independent and recreated hosts, lost response, concurrent starts and rollback. |
| Authoritative UTC timestamps and snapshot ordering | `Services.cs`, timing methods above; `AgentHub.cs`, `GetOrderedSessionSnapshot` | `AdminReconnectReceivesCurrentMembershipAndUtcTimersAcrossLifecycleAndTransfer`, `OrderedSnapshot_ReadsSessionAndIdleWithCommittedWatermark`, `snapshot.log`, `regression.log` | Backend membership and clocks. Agent-side rejection of older events needs the J03/R01 end-to-end contract. |
| Empty active-session snapshot | `AgentHub.cs`, `GetOrderedSessionSnapshot`; `Services.cs`, `GetActiveSessionsAsync` | `AdminReconnectReceivesCurrentMembershipAndUtcTimersAcrossLifecycleAndTransfer`, `RecreatedRealtimeHostDeliversCompletionLockAfterAgentConnects`, `snapshot.log`, `completion.log` | Empty membership and an idle ordered session snapshot. |
| Durable completion-lock intent | `Repositories.cs`, `SaveLifecycleChangesAsync`; `SessionCompletionLockDispatcher.cs`, `DispatchDueAsync` | `SessionCompletionLockTests`, `completion.log` | Manual end, cancellation and expiry, offline intent, eligibility, revision and maintenance checks, bounded attempts and supersession. |
| Recoverable dispatch failure | `SessionCompletionLockDispatcher.cs`, `DispatchAsync` | `OfflineAndFailedDispatchSurviveWorkerRecreationAndReplaySameCommandId`, `completion.log` | Injected transport failure and same-command retry. |
| Restart and reconnect | `SessionCompletionLockDispatcher.cs`, `DispatchDueAsync`; `AgentHub.cs`, `OnConnectedAsync` | `OfflineAndFailedDispatchSurviveWorkerRecreationAndReplaySameCommandId`, `RecreatedRealtimeHostDeliversCompletionLockAfterAgentConnects`, `completion.log` | Worker and test-host recreation against durable PostgreSQL state. Agent journal replay and companion recovery remain external. |
| Single invoice finalization | `Repositories.cs`, `SaveLifecycleChangesAsync`; `Services.cs`, `EndSessionAsync` and expiry processing | `CompetingExpiryEndAndCancellationFinalizeOnceAndExhaustionIsVisible`, `EarlyEndPreservesStartAndExtensionInvoicesAndConfirmedLedger`, `CompletionCanRaceAuthorizedCashSettlementWithoutRepeatingIt`, `FinalizationMigrationPreservesLedgerAndEnforcesUniqueness`, `completion.log`, `billing.log` | Repeated and concurrent closeout, settlement races and rollback. Reservation and entitlement policy remains with M02. |
| Observed lock acknowledgement | `Services.cs`, `AcknowledgeCommandRelationalAsync` and `ValidateCorrelation`; `DeviceState.cs`, `TryApplyObservedKioskState` | `ObservedLockAckTests`, `ObservedSuccessRequiresCurrentEvidenceAndRollsBackWithItsTransaction`, `backend.log`, `observation.log` | Negative identity/correlation and malformed evidence unit cases, first success, epoch/revision/timestamp rejection, rollback, concurrent duplicate, conflicting terminal result and one kiosk outbox record. Agent-backed HTTP and SignalR recovery and commit-to-publication evidence remain partial. |
| Physical kiosk execution | Agent IPC and WPF mutation boundary | **NOT EXECUTED**. Authorized two-PC checklist below. | Simulated evidence establishes backend behavior. R01/R02 must verify actual UI application and prevent old delivered work from applying after a newer session starts. |
| Owner coordination and reviewed evidence | This report and Task 7 approval package | **EXTERNAL OWNER DEPENDENCY**. Coordination matrix below. | Decisions and review pending. No Jira transition or owner notification occurred. |

## Focused automated results

The counts below are from fresh, separate test databases and overlap the regression suite. Tests supplied device observations or used an in-process hub where applicable.

| Run | Passed | Failed | Evidence |
|---|---:|---:|---|
| Session lifecycle HTTP, terminal races and rollback | 6 | 0 | `lifecycle.log` |
| Durable operation idempotency | 6 | 0 | `idempotency.log` |
| Completion-lock dispatch, retries, and recovery | 13 | 0 | `completion.log` |
| Observed acknowledgement transaction and duplicate acceptance | 1 | 0 | `observation.log` |
| Invoice finalization, migration, ledger and settlement races | 7 | 0 | `billing.log` |
| Task 1079 command deadlines | 3 | 0 | `deadline.log` |
| Admin UTC membership and reconnect snapshot | 1 | 0 | `snapshot.log` |

**VERIFIED** for the focused durable idempotency, backend UTC membership and idle snapshot cases, durable intent and retry, and single invoice finalization. **PARTIALLY VERIFIED** for the broader transition/concurrency matrix, restart and reconnect across all components, and observed acknowledgement across both transports. Physical execution remains **NOT EXECUTED** and owner decisions remain an **EXTERNAL OWNER DEPENDENCY**.

## Task 1079 and subtask 1089 compatibility

`CommandDeadlineOutcomeTests` exercises `CommandLifecycleBackgroundService` and acknowledgement ordering against PostgreSQL. Its deadline-first and acknowledgement-first cases cover terminal conflict, transaction rollback, command history and outbox behavior. Reconciliation exercises queued expiration, dispatched and scheduled timeout outcomes, repeated processing and honest `UNKNOWN` status. The K02 backend unit suite includes device identity checks. The Agent-dependent HTTP acknowledgement/history path and physical command execution remain outside this evidence. K03 should review the full history, transport and notification evidence before recommending closure of 1079 or 1089.

## PostgreSQL concurrency, financial consistency and recovery

The focused lifecycle and completion suites exercised simultaneous expiry, manual end and cancellation against real PostgreSQL, including a persistence failure that rolled back cancellation. The idempotency suite raced same-device starts with shared and distinct keys. The station regression includes independent PostgreSQL connections competing for the same station on different devices. The catalog query in `indexes.log` verified both partial unique indexes. `uq_single_active_session_per_device` covers CREATED, ACTIVE and PAUSED rows, and `uq_single_active_session_per_station` covers ACTIVE and PAUSED rows. Separate barrier-driven races for activation versus completion, extension versus expiry, and pause versus resume were not executed as dedicated scenarios.

The completion suite compared invoice/payment/session outcomes across concurrent finalization, repeated dispatch and duplicate acknowledgement. The rollback fixture checked the terminal write and ledger together. The ledger cases retained start and extension invoice membership and confirmed payment records. Recreated-host evidence exercised durable intent or cached request results against the same database. Agent/WPF restart and journal replay remain outside this result.

**Station HTTP workflow — FAILED.** `StationMigrationTests.LegacyAndStationStart_UseSameRoute_AndAdminCanReviewAndAssign` returned HTTP 500 when ending the first session at line 307. The preceding legacy start succeeded and the occupied-station reassignment was rejected. The same failure appeared in both historical source views. The disposable PostgreSQL log recorded a missing `device_session_revisions` relation at the terminal write, and the fixture's scratch schema setup omits the device session revision migration. It also omits later completion-lock and invoice-finalization schema stages required by closeout. M01/M03 and the database owner should align the fixture with the existing migration chain and rerun the HTTP workflow. The current evidence points to fixture provisioning, so it provides no basis for a runtime source change.

## Security and compatibility boundaries

- HTTP authenticates the device, while its observation epoch is caller supplied and compared with the persisted epoch. Authenticated execution-attempt binding, credential generation and durable readiness still require R01/K01 and database-owner decisions.
- Positive companion/overlay evidence is validated when present under the current legacy-compatible contract. Mandatory evidence, freshness bounds, and the reconnect evidence protocol require approval. The existing monotonic timestamp check and future timestamp clamp provide ordering with limited freshness guarantees.
- Terminal replay uses status and correlation checks with no reapplication of accepted side effects. Immutable evidence-fingerprint replay and attempt-level deduplication for recoverable failures remain open.
- PostgreSQL dispatch checks suppress obsolete intents detected before sending. They leave a race after the check, and a previously delivered lock may still run after a new session begins. Strict stale-lock prevention requires enforcement at the Agent/WPF mutation boundary.
- Simulated observations and transactional rollback assertions establish backend state transitions. Real lock application, transport/security acceptance and physical behavior remain separate release evidence.

## Owner coordination and pending approvals

| Owner | Current implementation and evidence | Decision or blocker | Required integration test and acceptance impact |
|---|---|---|---|
| J03 | Backend UTC and snapshot tests, including idle membership | Confirm snapshot/event ordering and reconnect contract | Delay an older snapshot across pause, resume, extension and reconnect. Blocks end-to-end timer and stale event acceptance. |
| M01 | K02 HTTP lifecycle, idempotency and restart test evidence | Review combined session contract and failed station workflow | Confirm all operations and transfer across independent hosts. Blocks shared lifecycle sign-off. |
| M02 | Closeout and ledger tests for approved commercial behavior | Approve any pending activation, reservation and entitlement changes | Compare ledger, payment, duration and remaining entitlement after rollback, expiry and repeated result. Blocks new commercial semantics. |
| M03 | Existing integration tests and separate snapshot/transfer evidence | Agree supported station workflow and ownership of its HTTP failure | Rerun station launch, transfer and recovery with audited fixtures. Blocks complete station workflow acceptance. |
| R01 | Simulated SignalR reconnect and persisted backend command | Repair Agent compilation and approve authenticated attempt/reconnect protocol | Run real Agent API tests and lost-response replay for both transports. Blocks complete integration regression and execution binding. |
| R02 | Simulated observed result validation and post-commit backend state | Approve mandatory positive evidence, freshness and WPF mutation-boundary fence | Hold old work before UI mutation, install newer fence, release old work, and repeat across restart. Blocks physical stale-lock prevention. |
| K01 | Registration/maintenance checks and persisted epoch plus local readiness | Approve durable authorized connection generation, replacement and retirement | Race reconnect, revocation and replacement over two backend hosts. Blocks authoritative readiness. |
| K03 | Dedicated deadline, rollback, history and outbox tests | Review Task 1079 and 1089 compatibility and transport gaps | Repeat both terminal race outcomes and verify Admin command history and outbox delivery. Blocks K03 acceptance closure. |
| A02 | Existing Admin snapshot and command outcome events | Approve desired versus observed state and strict/pending outcome presentation | Verify pending, failed, retrying, superseded and verified states with authorized dashboard. Blocks Admin presentation acceptance. |
| Database owner | Existing PostgreSQL constraints and migrations used for testing | Approve readiness/fence schema and transaction ordering | Verify migration, rolling replacement, rollback and cleanup across multiple hosts. Blocks strict durability rollout. |
| Project Head | Backend evidence, known failures and excluded test inventory | Review owner sign-offs and physical acceptance evidence | Review full regression, authorized physical checklist and release gate. Blocks final acceptance. |

## Authorized two-PC acceptance checklist

1. Obtain separate approval, schedule the maintenance window and identify the Admin PC and disposable Agent PC. Confirm operator identities, current credentials, trusted HTTPS/WSS, recovery access and expected session/billing records.
2. Verify start, pause, resume, extension, end, cancellation and natural expiry. Capture UTC timestamps and revisions, command/attempt identity, expected time and actual UI state on the Agent PC.
3. Verify offline recovery, Backend/Agent/WPF restart, delayed and duplicate results, acknowledgement loss and connection replacement. Confirm the Admin view reports observed state accurately while evidence is unavailable.
4. Hold an old LOCK before the WPF mutation boundary, activate and acknowledge a newer fence, then release the old work. Confirm physical UI state stays consistent with the newer session. Verify that maintenance and revoked enrollment suppress delivery and acceptance as specified.
5. Compare invoices, payments and session duration before and after failure, retries and recovery. Record expected and actual transitions, collect owner sign-offs, and use the authorized recovery procedure.

## Jira recommendations

Keep **1075** and **1095** open for cross-module acceptance. Keep **1079** and **1089** with K03 review pending full transport and command-history acceptance. Next, route this report for owner review, resolve the Agent build and failing station workflow, then rerun the complete regression and separately authorized two-PC acceptance.

## Closing integrity and cleanup

The disposable PostgreSQL cluster was stopped and its verified data directory removed. `cleanup.log`, `preservation.log`, the test logs and TRX results were retained under the temporary evidence directory. Database activity stayed within the disposable cluster. Only the 14 existing migrations were applied.

Raw SHA-256 matched for all **586 opening files**, including **195 protected files**, every existing migration and runtime source file, and all six Task 7 paths. `Dev-kar` remained at `c17968bc407fe91d47231a04a7173c47e2f90e5a` with an empty index. Both Git diff checks exited successfully. This untracked report is the sole Task 8 repository change. No Git mutation, physical device command, or owner notification occurred.
