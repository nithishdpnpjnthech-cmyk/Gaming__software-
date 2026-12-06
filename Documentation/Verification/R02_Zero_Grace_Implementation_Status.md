# R02 zero-grace policy — engineering status

Current source remains incomplete and is not approved for production. Physical results for every item are pending. See `R02_Zero_Grace_Physical_Acceptance.md`. The active solution and frontend suites passed on 2026-12-06: 100 API, 57 Agent, 12 security, 49 isolated PostgreSQL integration, 71 Vitest and 10 Node adapter tests, with zero failures and skips. The Agent suite was rerun after the last test edit. These counts are not evidence for all policy requirements.

| Policy | Status | Evidence and outstanding work |
|---|---|---|
| 1 Continue existing session offline | Partially implemented | `LockScreenIpcServer.HasTrustedSessionAsync` and in-memory deadline retain active entitlement; real network recovery pending. |
| 2 Zero grace | Partially implemented | monotonic deadlines and duplicate timer clamp; notification transport delay and stale transitions still need authoritative ordering. |
| 3 Protected persistence | Partially implemented | `SessionRecoveryStore` uses machine DPAPI and atomic replacement; identity and context persisted, but trusted elapsed time is not established by DPAPI. |
| 4 Restart only when verifiable | Partially implemented | restart locks and waits for backend; no independent trusted clock/boot attestation supports offline continuation even after a same-boot Agent restart. |
| 5 Fail closed | Partially implemented | startup locks with recovery context; corrupt/missing context defaults to locked. Physical recovery pending. |
| 6 No billing changes from lock | Partially verified | local IPC lock has no billing call; no dedicated end-to-end outage/billing regression has been added. |
| 7 Preserve pause | Partially implemented | PAUSE keeps in-memory context and snapshot; restart remains locked pending backend. Offline pause/resume ordering not proven. |
| 8 Offline expiry | Partially implemented | Agent deadline monitor, monotonic UI fallback and dispatcher-probe watchdog; visible enforcement and recovery timing require physical verification. |
| 9 Authoritative reconciliation | Partially implemented | `GetCurrentSession` recovery and session gate; no durable ordering revision and stale in-flight events can still race recovery. |
| 10 Clock/corruption/staleness | Partially implemented | DPAPI corruption fails closed and live timers use monotonic time. Suspicious clock changes are not independently detected; all persisted restart snapshots fail closed. |
| 11 Emergency recovery | Partially verified | `MaintenanceAccess` uses protected credential, rate limit, monotonic lease and local audit outbox; complete replay, outage, expiry and synchronization scenarios require additional tests. |
| 12 Identity, approval and admin lock | Partially verified | identity handling unchanged; `AdministrativeLockStore` persists lock, with existing unit coverage. Physical restart and precedence still pending. |

Ordinary `TIMESYNC` events with unchanged allocation are bounded by the existing monotonic deadline, and recently ended session IDs are retained in a bounded in-memory set. Neither is a substitute for a server-issued durable session revision, especially across process restart or for delayed events with increased allocation. `ReportKioskState` sends the current observation (`UNKNOWN` until independently confirmed) with accepted heartbeats. The watchdog now sends a correlated probe handled on the WPF dispatcher and, after three consecutive timeouts, can stop only the validated connected installed LockScreen process in the active console session. Restarts are limited to three per 15 minutes with a one-minute minimum interval. A legacy companion that rejects the probe is not restarted. These probes do not prove visible enforcement; actual Windows watchdog recovery remains physically unverified. No release package has been built for these latest edits.

K02 review is needed for a durable ordering/revision contract and rolling-upgrade behavior. K03 review is needed for command and observation reconciliation. No owner review is claimed.

## Partial revision foundation — 2026-12-06

Migration `20261206160000_SessionRevision` and `Database/Scripts/13_session_revision.sql` add a per-session `session_revision` initialized to 1 and increment it in the same database transaction as changes to device binding or entitlement/lifecycle fields. The isolated `SessionRevision_UpgradePreservesRowsAndRollsBackWithTransition` integration test exercises upgrade, row and monetary-value preservation, revision increment, unrelated updates and transaction rollback. The migration was applied only to the isolated `gcms_integration_test` database and to test-created scratch schemas.

Fresh verification for this source: solution build passed with zero warnings and errors; API 100, Agent 57, security 12, isolated PostgreSQL integration 50, frontend 71, Node adapters 10; total 300 passed, zero failed and zero skipped. Frontend production build passed with a bundle-size warning. These test counts do not imply that all twelve policy requirements or R01 physical acceptance are complete.

This is **not a complete ordering contract**: revision is not yet included in the Agent messages, persisted by the Agent, or used to compare sessions on a device. No replay-safe same-boot recovery is enabled. A device-wide ordering scheme must handle transfer, concurrent transactions, disconnected delivery, null snapshots and rolling upgrades before these values can be relied upon. Do not apply this migration to an operational database or treat it as a release-ready feature.
