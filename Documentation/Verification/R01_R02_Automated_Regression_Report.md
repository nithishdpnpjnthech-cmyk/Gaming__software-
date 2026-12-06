# R01 / R02 automated regression report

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
