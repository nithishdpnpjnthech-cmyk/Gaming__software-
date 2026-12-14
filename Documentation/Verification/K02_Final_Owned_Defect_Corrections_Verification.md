# K02 final owned defect corrections

GCMS · K02 Backend Session Lifecycle · Jira 1075 and 1095 · 8 December 2026

**Both owned corrections verified and ready for manual commit review.**

## Opening repository state

`Dev-kar` opened at `c17968bc407fe91d47231a04a7173c47e2f90e5a`, the committed Task 7 increment. The index was empty. The only existing untracked file was `Task_08_Integration_Testing_Owner_Coordination_Verification.md`. The opening tracked and staged diffs were empty and both diff checks passed. The read-only opening SHA-256 manifest under `%TEMP%/gcms-k02-final-c17968b/opening.sha256` includes 587 paths, including the untracked Task 8 report.

## K02-F01 snapshot isolation

The test used the integration suite's PostgreSQL database with a per-test application host. The previous full run failed at the initial global-empty assertion before the test created its own sessions. The combined database contained five active and one paused session left by other cases. The same test passed alone.

The test validates the explicitly configured suite target and verifies loopback server identity and ownership before provisioning. It creates a uniquely named database from PostgreSQL's empty template, applies the existing migration chain to that child, and uses the same child connection for both hosts, worker services, and assertions. Both global-empty assertions and the lifecycle, transfer, membership and UTC checks remain in place. Host disposal precedes removal of the child database.

Early verification encountered disposable-server timeouts during database creation or drop. A subsequent run reached the lifecycle assertions and timed out while waiting for a reconnect snapshot after ending the first session. Provisioning, teardown and the scenario now have separate time budgets. No assertion was removed or changed. The uncontended and contaminated-parent runs are recorded separately from these early harness timings.

The final focused snapshot test passed with a fresh parent and passed again after the concurrent-start tests left two live sessions in the other parent. Both runs used separately provisioned children. The two live rows remained in the parent. Evidence is `f01-final-fresh.log`, `f01-final-contaminated.log`, `f01-shared-live-before.log` and `f01-shared-final-after.log`.

## K02-F02 retry accounting

The deterministic test uses an EF transaction-commit interceptor in the existing test fixture. It runs the selected readiness change after the durable claim commits and before the dispatcher resumes. Before any runtime edit, both readiness loss and replacement generation cases failed at the retry-count assertion with expected zero and actual one, after passing the zero-transport-invocation assertion. Evidence is `f02-red.log` and `results/f02-red.trx` under `%TEMP%/gcms-k02-final-c17968b`.

The dispatcher now captures the PostgreSQL tuple version of the claim within the claim transaction. If the final guard rejects a send for a still-current completion intent, one conditional UPDATE matches the exact row version, command, session, device watermark, dispatched status and positive attempt count. It restores prior dispatch status and time, returns one consumed attempt and records a known-unsent diagnostic. The existing next-attempt time and expiry remain intact. A second refund for the same tuple, acknowledgement, newer claim or concurrent terminal write cannot match that guard. Superseded intents still follow the existing cancellation path. A thrown or ambiguous send keeps its attempt under the existing retry policy.

A process crash after claim commit still leaves a durable attempt. On restart the backend lacks evidence that the old process never invoked transport, so it does not refund that claim. These checks govern backend accounting. Previously dispatched work can still reach the kiosk after a session changes, and physical execution still requires Agent/WPF mutation-boundary enforcement.

The corrected focused run passed all six cases. Both original scenarios now maintain zero sends and zero charged attempts across six skips, then consume one attempt on eventual delivery with competing workers. The PostgreSQL cases also preserve an accepted success and a newer attempt, leave supersession to cancellation, and suppress delivery in maintenance. The row-version predicate prevents reapplying an already committed refund. The conditional statement is atomic, and the existing acknowledgement rollback scenario still covers command, observed state and financial invariants. There is no new database-crash or injected refund-rollback scenario. Evidence is `f02-green.log` and `results/f02-green.trx`.

## Repository change inventory

- `Tests/IntegrationTests/AdminSessionSnapshotTests.cs` — F01 independent database provisioning and cleanup.
- `Tests/IntegrationTests/SessionCompletionLockTests.cs` — deterministic F02 known-unsent and concurrent outcome scenarios.
- `backend/GamingCafeApi/BackgroundServices/SessionCompletionLockDispatcher.cs` — exact-claim compensation.
- `Documentation/Verification/K02_Final_Owned_Defect_Corrections_Verification.md` — this report.

## Regression and baseline comparison

| Verification | Before correction | Final result |
|---|---|---|
| Backend API Debug and Release | Passed in Task 8 | Both passed with zero errors |
| Backend unit suite | 124 passed, 2 failed | 124 passed, 2 failed. Both ordinary receipt failure identities match Task 8. |
| Security suite | 13 passed, 3 failed | 13 passed, 3 failed. All three Windows PKCS#12 failure identities match Task 8. |
| Snapshot test | Global-empty assertion failed in Task 8's combined run, and the test passed alone | Passed on fresh and contaminated parents and within the parallel focused and regression assemblies. |
| F02 deterministic post-claim tests | 0 passed, 2 failed before the runtime edit | All six targeted cases passed, including both original red cases. |
| Completion-lock class | 13 passed in Task 8 | 19 passed on a fresh isolated target. |
| Parallel focused PostgreSQL | Task 8 used separate focused targets | 33 passed, 1 failed. The sole error was the known shared `system_settings_pkey` setup race. The same completion test passed in the isolated 19-case run. |
| Full independently executable PostgreSQL regression | Task 8 recorded 55 passed, 2 failed | 62 passed, 1 failed. The snapshot case passed, six new F02 cases passed, and the historical station HTTP 500 remained. |

The parallel focused run includes four HTTP lifecycle, six idempotency, one invoice finalization migration, three Task 1079 deadline and one snapshot case, all passing. The remaining focused cases are completion-lock tests. The independent PostgreSQL build reused the Task 8 archived-copy exclusions for `DeviceFlowHttpTests.cs`, `IntegrationWorkflowTests.cs`, `ObservedLockRecoveryTests.cs` and `PostgreSqlIntegrationTests.cs` (87 Agent-dependent cases). Existing failing tests and project files in the working tree were preserved.

The full Debug solution build still failed with the four R01-owned `AgentWorkerService.cs` CS0103 errors at 433:17, 437:88, 439:13 and 440:47.

## Isolation and review gate

PostgreSQL 17.11 ran in a disposable cluster at `127.0.0.1:65468` under `gcms_final_owner`. Database name, loopback address, port, role, data directory, version and ownership were verified for the provisioned targets. Only existing repository migrations ran inside the disposable cluster. The contaminated-parent run retained its two live rows and completed child teardown. The cluster was stopped and its verified data directory removed, including the child left by the early timed-out drop. The cleanup identity and result are saved in `cleanup-identity.log` and `cleanup.log`.

The closing SHA-256 audit compared 587 opening paths, including all 195 protected Agent, WPF, DTO, frontend and Agent test paths. Only the three approved tracked files differed. The existing Task 8 report and migrations matched. HEAD and the empty index were preserved, and both Git diff checks passed.

**Manual review recommendation:** `fix(k02): isolate snapshot tests and refund unsent lock attempts`

## External acceptance dependencies

K03 and the ordinary-command test owner retain the `ACKNOWLEDGED` receipt contract issue. M01/M03 and the database owner retain the station migration fixture gap. The security test and Windows runner owners retain the PKCS#12 fixture import failures. R01 retains the protected Agent compilation errors and their dependent tests. R01/R02/K01 and the database owner still need to approve authenticated attempt binding, mandatory observation evidence and durable readiness. Agent/WPF fencing, M02 commercial-policy approval, physical two-PC testing and Project Head release approval remain pending. Jira 1075 and 1095 remain open for cross-module acceptance.
