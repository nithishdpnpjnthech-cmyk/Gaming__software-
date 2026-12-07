# R01 / R02 automated regression report

## Continuation checklist — current uncommitted source

The earlier 316-test run and release predate the current changes. Targeted integration checks passed for maintenance-audit retry including enrollment denial (1), command dispatch/acknowledgement and authorization including failed Wake-on-LAN (9), expired delivery through the Agent journal and Admin history (1), and real SignalR reconciliation with concurrent snapshots, service-driven transfer, stale post-expiry notifications, restart replay and real invoice/payment comparisons (1). Fresh-install and supported-upgrade migration checks also passed. SignalR uses mocked IPC; expiry is arranged by SQL. Synthetic paid test records remain in the isolated PostgreSQL test database because ledger deletion is prohibited.

The service-driven transfer exposed a schema defect: `SESSION_TRANSFERRED` was rejected by the session event constraint. Migration `20261206180000_SessionTransferEvent` adds that existing service event while retaining the prior allowed values. It was applied only to `gcms_integration_test` at `127.0.0.1:55439`; operational migration and release packaging remain pending.

- [ ] Emergency: isolated durable outbox persistence and recovery across restart/outage; unauthorized, expired, replayed and device-mismatched credentials; active, paused and expired paid sessions; automatic lease expiration and audit synchronization after reconnect. Existing tests cover rejected credentials, administrative/enrollment precedence and idempotent server audit insertion, but not the complete matrix.
- [ ] Billing: real before/after comparisons for outage, service restart, failed recovery, emergency recovery and each concurrent reconciliation path; legitimate expiry/completion behavior. Current comparisons cover duplicate notifications, restart/replay, service-driven transfer and reconciliation; a local administrative lock intent also leaves paid records unchanged without an attached companion.
- [ ] SignalR: extension versus expiry using actual lifecycle services; delayed start/resume ordering; explicitly staged reconnect versus termination and old responses. Transfer now exercises the business service, but the concurrent requests and eventual termination test is not exhaustive.
- [ ] R01: full controlled execution and end-to-end authorization, expiry, device binding, timeout, security audit and outcome coverage for each command. Existing checks cover seven controlled failure acknowledgements, denial without command creation, failed Wake-on-LAN audit, journal replay and timeout cleanup. A simulated successful Wake-on-LAN send is followed by authenticated reconnection and truthful UNKNOWN reconciliation; physical power causation remains unverified.
- [ ] Once these are addressed, run the complete regression, build and independently verify one fresh release, and update traceability. Physical two-PC acceptance and K02/K03 owner reviews remain pending.

Latest targeted additions: real background timeout reconciliation and rejection of a late acknowledgement (1 passed); cross-device acknowledgement rejection without changing the command (1 passed); disruptive power-command protection for both active and paused sessions (8 passed); and idempotent synchronization of a failed emergency-authentication audit while comparing real paid session, invoice and payment rows (1 passed). The latter does not exercise an actual emergency lease or offline outbox. The prior full regression and release do not include these changes.

Most recent targeted additions: successful simulated Wake-on-LAN dispatch followed by authenticated reconnection now becomes UNKNOWN with an explicit unverified-causation message, and repeated connections produce one reconciliation log; invalid maintenance audit batches are rejected before any entry is written (2 integration cases passed). An active trusted session rejects maintenance authentication without losing entitlement (1 Agent case passed). Real lifecycle services concurrently pause and terminate a paid PostgreSQL session while preserving complete invoice and payment rows (1 integration case passed). These do not complete the outstanding matrices above. A fresh full suite and release remain pending.

## Latest full regression — 2026-12-06

This run supersedes the earlier counts below. The complete solution test run passed 101 backend, 65 Agent/LockScreen, 12 security, and 55 PostgreSQL integration tests. The Admin suite passed 73 tests and the Node service-adapter suite passed 10: **316 passed, zero failed, zero skipped**. PostgreSQL tests used the isolated local instance and test databases described below; no operational database was targeted.

The solution build succeeded with no warnings or errors. The Admin production build was checked separately. NuGet's vulnerable-package audit reported no vulnerable packages across the solution, and npm audit reported zero vulnerabilities. Deployment PowerShell scripts parsed successfully and `git diff --check` found no whitespace errors.

The real SignalR integration exercises current-session reconciliation, stale notifications and replay of an older protected ordering record with mocked IPC. It does not establish all concurrent ordering races or physical Windows enforcement. Billing invariance has not been proven for every outage, restart and emergency path; emergency authorization, replay and audit scenarios also require further automated coverage. Physical two-PC acceptance and K02/K03 owner reviews remain pending.

## Current source run — 2026-12-06

All database-writing integration checks were run only against the workspace-isolated PostgreSQL 18 instance bound to `127.0.0.1:55439`. The guard variables named `gcms_integration_test` and `gcms_branch_stage1_test_local`; no operational database was targeted.

| Verification | Passed | Failed | Skipped | Evidence |
|---|---:|---:|---:|---|
| Backend/API unit tests | 100 | 0 | 0 | `Tests/BackendTests` |
| Agent and LockScreen tests | 52 | 0 | 0 | `Tests/ClientTests` |
| Security tests | 12 | 0 | 0 | `Tests/SecurityTests` |
| PostgreSQL integration tests | 49 | 0 | 0 | `Tests/IntegrationTests` |
| Admin frontend Vitest | 71 | 0 | 0 | `npm.cmd test` |
| Node service-adapter tests | 10 | 0 | 0 | `node --test tests/service-adapters.test.mjs` |
| **Total automated tests** | **294** | **0** | **0** |  |

The .NET solution compiled as part of these test runs. `npm.cmd run build` completed successfully. The Vite build emits only a bundle-size warning (main JS is 1.30 MB minified); this is a performance follow-up, not an R01/R02 functional failure.

Targeted R01/R02 cases include durable `UNKNOWN` command results, invalid JSON acknowledgement rejection, unconfirmed power reservation protection, expired dispatch classification, trusted offline entitlement expiry, administrative lock handling, recovery-store fail-closed behavior, and device/session binding for every Agent session notification.

These results do not prove physical shutdown, reboot, sleep, hibernate, wake, LockScreen display, Windows restart, fullscreen expiry, or a real two-PC network recovery. Those remain pending in `R02_Two_PC_Acceptance_Checklist.md`.
