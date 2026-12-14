# R02 implementation audit — incomplete

Source inspection is not physical acceptance. The current branch is `Dev-roo`, at `103c14e` before R02 edits.

| Requirement | Status and evidence |
|---|---|
| Server session state and reconnect | Partially implemented: `AgentWorkerService.RecoverSessionAsync` calls `AgentHub.GetCurrentSession` and protects the response against locally received events. Events themselves have no authoritative revision, so duplicates and out-of-order events can overwrite newer state. |
| Paid time and pause | Partially implemented: `LockScreenStateMachine.TickOneSecond` decrements only Active; backend owns the authoritative session. Dispatcher ticks are not a monotonic elapsed-time measurement and can drift when the UI is delayed. |
| Offline/restart | Partially implemented: in-memory entitlement and a monotonic deadline exist in `LockScreenIpcServer`; Agent restart and failed server recovery do not preserve a durable paid-session snapshot. An approved offline grace policy was not supplied. |
| Administrative lock | Implemented with DPAPI persistence and entitlement-checked command unlock in `AdministrativeLockStore` and `LockScreenIpcServer`; automated coverage exists in `Tests/ClientTests/LockScreenTests.cs`. Physical enforcement is unverified. |
| Actual lock observation | Defective/partial: IPC command acknowledgement follows UI state-machine application, not independent physical desktop verification. This change makes `GetObservation` report `UNKNOWN` instead of inferring physical state from desired entitlement. |
| IPC security | Partially implemented: pipe ACL, active-console peer executable checks, server-owner validation, bounded reads and retries exist in `LockScreenIpcServer` and `LockScreenIpcClient`. Real Windows multi-session and adversarial tests remain pending. |
| Watchdog | Partially implemented: `InteractiveSessionLauncher` uses the active console and `CreateProcessAsUser`; `AgentWorkerService.RunCompanionWatchdogAsync` retries. Duplicate-process, bounded restart-loop and session-switch behavior require further evidence. |
| Emergency access | Implemented in `MaintenanceAccess` with protected state and audit outbox; recovery under service failure, replay, and physical offline recovery are not fully verified. Do not infer a new recovery policy. |
| Command journal | Partially implemented: `CommandJournal` durably records intent and avoids re-execution; interrupted execution currently produces `FAILED` even when physical outcome is unknown. Requires K03 coordination. |
| Database, billing and release | Existing session and command migrations remain unchanged; PostgreSQL isolated integration tests cover current behavior. Release packaging is not certified for R02. |

K02 and K03 owners have not reviewed or approved any changes. No physical PC, Windows restart, fullscreen, service failure, or network outage acceptance test was executed.
