# R01 / R02 requirement traceability — partial audit

The table below is historical. The approved policy is zero offline grace; device-wide revisions, protected ordering, watchdog recovery and backend-outage handling have since been implemented. See `R01_R02_Automated_Regression_Report.md` for the current evidence and unfinished checklist. Software and physical acceptance remain incomplete.

This is a grouped engineering trace, not a claim of exhaustive Jira acceptance. Status applies to the described evidence only. No physical case has been performed in this run.

| ID and requirement | Source and changes | Automated evidence | Physical evidence | Status / blocker |
|---|---|---|---|---|
| R01 lifecycle, identity, auth, expiry and deduplication | `DeviceCommandService`, `AgentHub`, `CommandJournal`; interrupted intent now UNKNOWN | Command and security suites | None | Partially implemented; reconciliation and end-to-end cases remain |
| R01 shutdown/restart/sleep/hibernate/WOL | `CommandExecutor`, `DeviceCommandService.SendWakeAsync`; accepted power requests are not physical proof | Agent and integration suites | None | Partially implemented; Windows evidence and wake confirmation pending |
| R01 lock/unlock | `CommandExecutor`, `LockScreenIpcServer`; IPC acceptance now UNKNOWN | Agent/LockScreen suite | None | Partially implemented; independent physical confirmation missing |
| R01 paid-session protection | `SessionRepository.CreateSessionWithPowerCommandGuardAsync`, `CommandRepository`; UNKNOWN blocks until deadline | PostgreSQL race and UNKNOWN reservation tests | None | Partially implemented; scheduled/unknown physical effects after deadline remain unresolved |
| R01 admin outcomes/security events | `CommandsPage.tsx`, command acknowledgement and security event paths | Adapter and backend suites | None | Partially implemented; failure outcomes and end-to-end UI need further verification |
| R02 session lifecycle, reconciliation, paid time | `AgentWorkerService`, `AgentHub.GetCurrentSession`, `SessionTimerBackgroundService`; every received session snapshot/end now validates configured-device and tracked-session binding | Recovery/lifecycle suites, snapshot/end guard tests, isolated PostgreSQL suite | None | Partially implemented; same-session ordering/revision and durable restart recovery missing |
| R02 IPC, lock, watchdog and emergency | `LockScreenIpcServer`, `LockScreenIpcClient`, `AdministrativeLockStore`, `InteractiveSessionLauncher`, `MaintenanceAccess` | Agent and security suites | None | Partially implemented; independent desktop observation, watchdog recovery and Windows adversarial tests pending |
| R02 offline grace and network recovery | `AgentWorkerService.RecoverSessionAsync` | Existing tests only | None | Blocked by missing approved offline policy; current recovery can lock when authoritative state is unavailable |
| R02 fullscreen expiry and reboot | `LockScreenStateMachine`, `MainWindow`, watchdog | Unit tests do not prove physical display | None | Physical acceptance pending |
| Shared K02/K03 compatibility | Existing DTO/status values retained; no schema migration | Isolated PostgreSQL and tests | None | Review required; owners not contacted or claimed to have reviewed |

No supported completion percentage is asserted: the source list groups many separate acceptance criteria and there is no agreed atomic denominator. The known counts are 0 physically verified cases in this run; automated suites pass as reported separately, but passing test counts are not acceptance-criterion completion counts.
