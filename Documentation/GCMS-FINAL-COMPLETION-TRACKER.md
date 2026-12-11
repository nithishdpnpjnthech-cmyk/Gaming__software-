# GCMS final completion tracker

Last updated 2026-12-11. Repository `Gaming__software-`, branch `Dev-roo`, base commit `cefa9e8`. The work of this pass is committed locally on `Dev-roo` in six commits (backend transfer race, Client fail-closed and ordering, installer and scripts, Admin loaders, release tooling, trackers) and is **not pushed**. The files listed under "Working-tree changes not made in this pass" are not part of those commits.

This file is the master list requested for the final completion pass. It reconciles the 25 original assignments (J01-J05, A01-A05, K01-K05, M01-M06, R01-R04) into small subtasks. Day-to-day engineering notes are in `Documentation/IMPLEMENTATION_TRACKER.md`; the two-PC physical protocol is `Documentation/Project/TWO_PC_ACCEPTANCE_CHECKLIST.md`.

## How to read this file

- **Path note.** The request names `docs/`, `Frontend/AdminDashboard/` and the repository folder `Documentation/`. The repository folder is `Documentation/`. The Admin sources are in two roots of one package, `Frontend/src` and `Frontend/AdminDashboard/src`, built and tested together from `Frontend/`.
- **Original assignment document not available.** `GCMS_Jira_Developer_Assignments_v3(1).docx` is not on this machine (searched the repository, Desktop, Downloads and Documents). Subtask IDs, owners and wording come from the request and the 2026-12-10 functional audit (`Documentation/Functional-Audit/`). Because the original acceptance criteria could not be read, **no row is marked COMPLETE**.
- **Status values:** PENDING, IN_PROGRESS, FIXED_IN_SOURCE (code changed, no covering test yet), AUTOMATED_VERIFIED (covering automated tests pass), RUNTIME_VERIFIED (exercised against a real PostgreSQL database or running process), PHYSICAL_VERIFIED (observed on a real Windows PC), BLOCKED, DEFERRED, COMPLETE.
- **PHYSICAL_VERIFIED appears nowhere.** No physical Client PC was available, so every physical item is pending. Nothing here claims physical acceptance.
- **Evidence labels.** "this pass" means the result was produced in this completion pass (counts are in the verification section). "inherited" means the audit or an earlier pass classified it and it was not re-examined in this pass; the full regression re-ran the tests, but the behaviour was not re-reviewed.
- Columns merge some of the requested fields: "Finding and change" covers the actual defect and the implementation; "Physical / blocker" covers the physical-acceptance requirement and the remaining blocker.

## Phase 1 - critical Client and kiosk repairs (Roopesh)

| ID | Owner | Description | Status | Finding and change | Files | Dep | Verification | Physical / blocker |
|---|---|---|---|---|---|---|---|---|
| R02.01 | Roopesh | Invalid kiosk enforcement state fails closed (AF01) | AUTOMATED_VERIFIED | Damaged config or identity ended or idled the Agent before IPC and the watchdog started; a missing marker meant "not enforced". Now the IPC server and watchdog start first, a degraded loop re-reads every 5 s, and an HKLM ledger written before the marker keeps a deleted marker enforced; only the deliberate disable clears both. A directory or unreadable file on the marker name still enforces. Elevated `--repair-maintenance-storage` and `--protection-state` added | `Client/Agent/Security/EnforcementState.cs` (new), `MaintenanceAccess.cs`, `Client/Agent/Program.cs`, `Agent/AgentWorkerService.cs`, `Client/Setup/Services/InstallerService.cs` | none | `EnforcementStateTests`, `FailClosedStartupTests`, `ProtectionStateReportTests` (this pass); 10 mutations caught | Delete-marker, corrupt-config and reboot proof on a PC (checklist 12-14) |
| R02.02 | Roopesh | Authorized administrator recovery | AUTOMATED_VERIFIED | No defect found. Lease authenticates once, an interrupted lease is recovered with an audit record, corrupt credentials or a non-admin ACL fail closed, authentication is throttled, recovery never resumes a paused or expired entitlement. Hardening runs only after `--check-recovery-verified`. Machine binding was not separately re-tested | `Client/Agent/Security/MaintenanceAccess.cs`, `Scripts/Deployment/Scripts/Apply-LockScreenHardening.ps1` | R02.01 | `MaintenanceAccessTests` (9), `LockScreenHardening.Tests.ps1`; this pass | Recovery on a real PC (QA39) |
| R02.03 | Roopesh | Agent to LockScreen IPC | AUTOMATED_VERIFIED | Earlier IPC repairs are still present on this branch. A command succeeds only on a correlated LockScreen result; a failed observation capture returns a correlated failure; a companion rejection keeps its reason; no companion means UNKNOWN, never assumed locked | `Client/Agent/LockScreen/LockScreenIpcServer.cs`, `Client/Agent/Commands/CommandExecutor.cs` | R02.01 | `CommandRequest_RequiresCorrelatedLockScreenResult`, `CommandRequestOutcome_*`, `Observation_WithoutCompanion_IsUnknownRatherThanAssumedLocked`, `CommandExecutor_ConfirmsLockAndUnlockWhenVerifiedOverlayObservationMatches`; this pass | Visible overlay on a PC (QA08, QA09) |
| R02.04 | Roopesh | Automatic LockScreen startup in the interactive session | AUTOMATED_VERIFIED | No defect found. Only the service watchdog launches the companion; a launcher never reports session 0 as running; IPC starts before configuration is read. Installer now verifies automatic start and crash recovery but cannot see the desktop (R03.04) | `Client/Agent/Agent/AgentWorkerService.cs` | R02.01 | `InteractiveSessionLauncher_NeverReportsSession0AsRunning`, `IpcServerStartsBeforeConfigurationIsRead_AndCompanionSupervisionRunsDespiteIt`, `UiWatchdog_RecoversAnInstalledCompanionThatNeverConnects` | Time from logon to overlay is unmeasured (watchdog polls every 5 s). QA06 |
| R02.05 | Roopesh | Restart recovery (Windows, Agent, LockScreen crash, network, Backend) | AUTOMATED_VERIFIED | No defect found. Worker failure exits non-zero so Windows restarts the service; the administrative lock is replayed after an Agent restart; decisions are persisted; command journal never repeats an interrupted command | `Client/Agent/Agent/AgentWorkerService.cs`, `Client/Agent/Commands/` | R02.01 | `WorkerFailure_SetsNonZeroExitCode_SoServiceRecoveryRestartsTheAgent`, `AdministrativeLock_AgentRestartReplaysLockDespiteActiveSnapshot`, `CommandJournalTests` (5) | Reboot, power-off, kill tests (QA28-QA33) |
| R02.06 | Roopesh | LockScreen state transitions | AUTOMATED_VERIFIED | No defect found. Pending, rejected, revoked, approved-idle, active, paused, expired, administrative lock, maintenance and offline states resolve in the dashboard view model and state machine | `Client/LockScreen/` | R02.03 | `LockScreenTests` (34), `DashboardViewModel_ResolvesLockScreenStatesCleanlyWithoutTechnicalDetails`, `LockScreenStateMachine_HandlesUpdateAndRecoveryFlags` | Visual check on a PC |
| R02.07 | Roopesh | Windows kiosk protection | FIXED_IN_SOURCE | Hardening script changes only the five values it owns, is gated on verified recovery and is reversible; PC policy records and restores the service ACL and UAC values. The installer does **not** apply it (operator step after recovery verification). Overlay alone is not claimed as kiosk protection | `Scripts/Deployment/Scripts/Apply-LockScreenHardening.ps1`, `Apply-GamingPCPolicy.ps1`, `Restore-GamingPCPolicy.ps1` | R02.02 | `LockScreenHardening.Tests.ps1`, `GamingPcPolicyReversibility.Tests.ps1` (HKCU test hive, not the machine policy) | Edition-specific behaviour and bypass attempts need a PC (QA38, QA39). Graphical activation workflow: see R03.05 |
| R02.08 | Roopesh | LockScreen watchdog | AUTOMATED_VERIFIED | No defect found. Restarts need consecutive timeouts and are rate limited; a connected pipe alone is not treated as visible protection | `Client/Agent/Agent/AgentWorkerService.cs` | R02.03 | `UiWatchdog_RequiresConsecutiveTimeoutsAndLimitsRestartRate` | Hung-overlay behaviour on a PC (QA30) |
| R01.01 | Roopesh | Reliable LOCK | AUTOMATED_VERIFIED | Success only after an observed LOCKED state; otherwise UNKNOWN or FAILED. The handler persists the administrative lock before delivering it (not changed; low risk) | `Client/Agent/Commands/CommandExecutor.cs` | R02.03 | `CommandExecutor_ConfirmsLockAndUnlockWhenVerifiedOverlayObservationMatches`, `ObservedLockAgentTests` | QA08 |
| R01.02 | Roopesh | Reliable UNLOCK | AUTOMATED_VERIFIED | Unlock needs valid gaming entitlement and an administrative lock; an idle, revoked or expired device is not unlocked; unlock creates no time | `Client/Agent/Commands/CommandExecutor.cs`, `Backend/Services/` | R01.01 | `SessionRecovery_UnlocksOnlyForActiveSessionsWithRemainingTime`, `ObservedLockAckTests` | QA09 |

## Phase 2 - Backend session ordering and device integration (Karthik)

| ID | Owner | Description | Status | Finding and change | Files | Dep | Verification | Physical / blocker |
|---|---|---|---|---|---|---|---|---|
| K02.01 | Karthik | Authoritative same-session ordering (AF02) | RUNTIME_VERIFIED | Existing revision design (`13_*`, `14_*` triggers, snapshot, DPAPI ordering record) already met the rule. Contract written. Gap fixed: a transfer racing a pause, resume, extension or end returned HTTP 500; now 409 and a full rollback. A divergent unused copy of the rule in `SessionSyncService` was removed | `Backend/Services/ArenaActionsService.cs`, `Client/Agent/Agent/SessionSyncService.cs`, `Documentation/Production/SessionOrderingContract.md` | none | `SessionOrderingContractTests` (22 scenarios), `SessionTransferRaceTests` (PostgreSQL), real-SignalR ordering test; mutations caught | None for source. Restoring an older database makes Agents stay locked (documented procedure) |
| K02.02 | Karthik | Stale and duplicate session events | AUTOMATED_VERIFIED | Covered by the ordering contract scenarios (late start, late pause after resume, late extension, duplicates, stale snapshots after end or transfer) | `Client/Agent/Agent/AgentWorkerService.cs` | K02.01 | `SessionOrderingContractTests`, `AgentHubSequenceTests`, `SessionOperationIdempotencyTests` | QA15, QA16 |
| K02.03 | Karthik | Durable ordering recovery | AUTOMATED_VERIFIED | Ordering state survives Agent restart and reconnect; zero offline grace preserved | `Client/Agent/Agent/`, `Backend/Hubs/` | K02.01 | `SessionRecoveryHubTests` (6), integration ordering and restart tests | QA28-QA33 |
| K02.04 | Karthik | Full session lifecycle | RUNTIME_VERIFIED | No defect found beyond the transfer race. Duplicate active session on one PC is prevented; pause and resume keep entitlement; extension updates the PC at once; rate snapshots keep history | `Backend/Services/` | K02.01 | `SessionPricingAndLifecycleTests` (22), integration suite on PostgreSQL | Live lifecycle QA10-QA16 |
| K02.05 | Karthik | Durable expiry locking | RUNTIME_VERIFIED | Completion and observed lock are tracked separately; failed lock delivery retries without a second invoice | `Backend/Services/` | K02.04 | `SessionCompletionLockTests` (Backend and PostgreSQL), `M02FinalInvoiceTests` (rollback and retry) | QA16 |
| K01.01 | Karthik | Registration and approval | RUNTIME_VERIFIED | No defect found | `Backend/Controllers/`, `Backend/Services/` | none | `DeviceRegistrationTests`, `K01DeviceLifecycleTests`, `DeviceFlowHttpTests` (PostgreSQL) | QA03, QA04 |
| K01.02 | Karthik | Revocation and re-enrollment | RUNTIME_VERIFIED | Revoked credentials are denied; authorized re-enrollment keeps identity and audit history. `identity.bin` is never deleted to bypass revocation | `Backend/Services/` | K01.01 | `RevokeDevice_RevokesCredentials_AndLogsSecurityEvent`, `RenewDeviceCredential_And_AuthorizeReenrollment_EnforceStrictLifecycle` | QA34, QA35 |
| K01.03 | Karthik | Station assignment restoration | AUTOMATED_VERIFIED | Re-enrollment restores the recorded station for the same device. "Does not overwrite another device's assignment" was not separately re-tested | `Backend/Services/` | K01.02 | `AuthorizedReenrollment_RestoresRecordedUnassignedStation_*`, `K01LayoutTests` | QA36, QA37 |
| K01.04 | Karthik | Operational readiness | AUTOMATED_VERIFIED | Connected, approved, assigned and maintenance are separate fields in the dashboard summary. "Interactive Client responsive" is only known through a GET_STATUS observation | `Backend/Controllers/DashboardController.cs` | K01.03 | `DashboardSummary_*`, `K01TelemetryAndStateTests` | QA07, QA18 |
| K03.01 | Karthik | Command lifecycle | RUNTIME_VERIFIED | Create, dispatch, result, expiry, rejection, timeout and observation keep distinct statuses; a late success after the deadline is rejected | `Backend/Services/` | none | `BatchBCommandLifecycleTests`, `CommandDeadlineOutcomeTests` (PostgreSQL), `ObservedLockRecoveryTests`, `CommandJournalTests` | Per-command QA |
| K03.02 | Karthik | Maintenance reservation edge cases | RUNTIME_VERIFIED | Lease conflicts during active, paused or created sessions; expired or cleared leases do not block a start | `Backend/Services/` | K03.01 | `BatchEMaintenanceLeaseTests`, `CommandReservationConcurrencyTests` (PostgreSQL) | QA22, QA23 |
| K03.03 | Karthik | Disruptive power reservations | RUNTIME_VERIFIED | An expired reservation does not assume a dispatched command was not executed; an unknown power outcome reserves the device until the command deadline; active and paused sessions stay protected | `Backend/Services/` | K03.01 | `ExpiredReservation_DoesNotAssumeDispatchedCommandWasUnexecuted`, `UnknownPowerOutcome_ReservesDeviceUntilCommandDeadline` | QA24-QA27 |

## Phase 3 - remote commands (Roopesh, with Karthik and Amrutha)

Every row below has an Admin button, an API dispatch, a Backend record, SignalR delivery and an Agent handler (audit `05-GCMS-REMOTE-COMMAND-VERIFICATION.md`, re-confirmed by a route and verb cross-check: 0 Admin calls without a Backend route in 186 resolved call sites). **Result truthfulness:** a database row, a SignalR delivery or an accepted Windows operation is never reported as physical success. No disruptive command was issued in this pass.

| ID | Command | Status | Evidence (automated) | Physical / blocker |
|---|---|---|---|---|
| RC01 | LOCK | AUTOMATED_VERIFIED | see R01.01 | QA08 |
| RC02 | UNLOCK | AUTOMATED_VERIFIED | see R01.02 | QA09 |
| RC03 | GET_STATUS | AUTOMATED_VERIFIED | `Observation_WithoutCompanion_IsUnknownRatherThanAssumedLocked` | QA18 |
| RC04 | PLAYER_MESSAGE | AUTOMATED_VERIFIED | `CommandExecutor_PlayerMessageDisplaysOverNamedPipeAndConfirms`, `LockScreen_PlayerMessage_SanitizesBoundsAndNeverUnlocksOrExtendsTime` | QA17: display unobserved |
| RC05 | RESTART | AUTOMATED_VERIFIED | `BatchBCommandExecutionTests`, `BatchBCommandLifecycleTests` (reports scheduled, not physical completion) | QA24 on a disposable PC |
| RC06 | SHUTDOWN | AUTOMATED_VERIFIED | same | QA25 on a disposable PC |
| RC07 | SLEEP | AUTOMATED_VERIFIED | outcome is UNKNOWN when accepted | QA26 where supported |
| RC08 | HIBERNATE | AUTOMATED_VERIFIED | same | QA26 where supported |
| RC09 | WAKE_ON_LAN | AUTOMATED_VERIFIED | `WakeOnLanTests` (6): magic packet, directed broadcast, no MAC fails clearly, waits for the device to reconnect | QA27: packet sent is not proof of wake |
| RC10 | ENTER_MAINTENANCE | AUTOMATED_VERIFIED | `CommandExecutor_RemoteMaintenanceBlocksDuringActiveCustomerSessionAndRestoresOnExit`, `DispatchCommandAsync_BlocksMaintenanceAndUpdateDuringActiveOrReserved*` | QA22 |
| RC11 | EXIT_MAINTENANCE | AUTOMATED_VERIFIED | same | QA23 |
| RC12 | REFRESH_CONFIGURATION | AUTOMATED_VERIFIED | `CommandExecutionExtensions_RefreshConfigurationUpdatesCatalogAndBroadcasts` | QA19: needs the installed service |
| RC13 | LAUNCH_GAME | AUTOMATED_VERIFIED | `StandaloneGameLauncherTests` (7): approved executable, no shell, no caller arguments, needs an active session; `GameLaunchCatalogTests` | QA20: acceptance is not gameplay proof |
| RC14 | CLOSE_APPROVED_APPLICATION | AUTOMATED_VERIFIED | `CommandExecutionExtensions_CloseApprovedApplicationOnlyClosesCatalogEntries` | QA21 |
| RC15 | UPDATE_CLIENT | BLOCKED | `SignedUpdateVerifier_RejectsUnsignedExecutableAndHashMismatches`, `ClientUpdateCoordinator_RejectsBadDigestAndExecutesWhenVerifiedAndIdle`, `CommandExecutionExtensions_RejectsInsecureUpdateOrActiveSessionUpdate` | Cannot be exercised end to end: no code-signing certificate exists, so no validly signed update package can be produced. The verifier correctly rejects unsigned packages |
| RC16 | Bulk dispatch | AUTOMATED_VERIFIED | `BulkDeviceCommandTests` (each target has its own lifecycle), `TenAgentConcurrencyTests` | QA44: live ten-PC run |
| RC17 | Acknowledgement and Admin status | AUTOMATED_VERIFIED | `RemoteCommands.test.tsx`, `device-command-history.test.tsx`, `AckFallbackTests`; statuses stay distinct (pending, dispatched, scheduled, succeeded, failed, rejected, expired, unsupported, unknown) | Browser check QA43 |

## Phase 4 - Admin dashboard and buttons (Jagadesh, Amrutha)

No authenticated browser run was performed in this pass. "AUTOMATED_VERIFIED" means component and adapter tests plus the static route and verb cross-check; it is **not** browser verification.

| ID | Owner | Description | Status | Finding and change | Files | Verification | Blocker |
|---|---|---|---|---|---|---|---|
| J01.01 | Jagadesh | One primary Admin application, guards, redirects | PENDING | Not re-reviewed in this pass | `Frontend/AdminDashboard/src/App.tsx`, `main.tsx` | route cross-check only | Browser run |
| J01.02 | Jagadesh | Shared API client, auth and SignalR subscriptions | PENDING | Not re-reviewed. All HTTP in `src/` goes through `apiClient` | `Frontend/src/services/` | none new | Browser run |
| J02.01 | Jagadesh | Real PC-only Gaming Floor | AUTOMATED_VERIFIED | inherited | `Frontend/AdminDashboard/src/features/floor/` | `PcOnlyFloor.test.tsx`, `ServerArenaPlan.test.tsx` | Browser run |
| J02.02 | Jagadesh | No fabricated production data | AUTOMATED_VERIFIED | The live snapshot never mixes browser-local demo records; empty lists and failed reads stay distinct | `Frontend/AdminDashboard/src/services/live.ts` | `live.test.ts` ("does not expose locally seeded games, bookings and notices as live server data") | API-failure floor state not separately exercised |
| J02.03 | Jagadesh | Overview live-data inconsistency (AF06) | AUTOMATED_VERIFIED | Present in the working tree as uncommitted edits that this pass did NOT make (nine `Frontend/AdminDashboard/src` files, modified 2026-12-11 01:05-01:18, author not confirmed): games and bookings are mapped from `/games` and `/bookings`; a failed read shows "unavailable" and an empty list shows "no games". Preserved untouched; this pass only ran and read them | `Frontend/AdminDashboard/src/services/live.ts`, `features/overview/pages/Overview.tsx` | `live.test.ts` (4 cases), `OverviewWidgets.test.tsx`; this pass | Browser run |
| J03.01 | Jagadesh | Timer synchronisation from authoritative timestamps | PENDING | Not re-reviewed | `Frontend/AdminDashboard/src/services/live.ts` | `live.events.test.ts` exists | Browser run |
| J03.02 | Jagadesh | Reload and reconnect restore session state | PENDING | Not re-reviewed | same | none new | Browser run |
| J04.01 | Jagadesh | React hook dependency warnings (AF05) | AUTOMATED_VERIFIED | Loaders were recreated every render and hid four real defects (stale answers could replace newer ones; stale finance error banner; double request on Refresh from page 2; settings re-read on role change). New `useLatestRequest` hook, loaders in `useCallback`, no suppression | `Frontend/src/hooks/useLatestRequest.ts`, five pages | `LoaderOrdering.test.tsx` (12), `useLatestRequest.test.tsx` (4); 15 mutations caught; ESLint 0 warnings; this pass | none |
| J04.02 | Jagadesh | Responsive Admin UI (desktop and 393 x 852) | RUNTIME_VERIFIED | inherited: earlier screenshots `Documentation/Verification/screenshots/J-responsive/` | `Frontend/src/`, CSS | earlier evidence, not repeated; the AF05 change did not touch layout | Re-check after any later UI change |
| J04.03 | Jagadesh | Frontend regression (keyboard, validation, states, console) | PENDING | Not re-run in a browser | | Admin suite passes (count below) | Browser run |
| J05.01 | Jagadesh | Persistent floor layout | AUTOMATED_VERIFIED | inherited | `Frontend/AdminDashboard/src/features/floor/` | `FloorLayoutPersistence.test.tsx`, `ServerLayoutEditor.test.tsx`, `K01LayoutTests` | Browser run |
| J05.02 | Jagadesh | Concurrent layout updates | AUTOMATED_VERIFIED | inherited | `Backend/Controllers/` | `J05LayoutTwoBrowserTests`, `K01LayoutTests` | Restart persistence in a browser |
| A01.01 | Amrutha | Approve and reject buttons | AUTOMATED_VERIFIED | inherited (audit BUG 11) | `Frontend/src/pages/DevicesPage.tsx` | `OperationsModules.test.tsx`; route cross-check | Authenticated browser acceptance (QA43) |
| A01.02 | Amrutha | Re-enrollment and station assignment UI | AUTOMATED_VERIFIED | inherited | `Frontend/AdminDashboard/src/features/` | route cross-check; `Connection.test.tsx` | QA35-QA37 |
| A02.01 | Amrutha | Session buttons (start, pause, resume, extend, end, cancel, transfer) | AUTOMATED_VERIFIED | Every URL and verb the Admin can call has a Backend route (0 mismatches in 186 call sites) | `Frontend/AdminDashboard/src/features/sessions/` | `StartForm.test.tsx`, `BillingAndSessions.test.tsx` | QA10-QA15 in a browser |
| A02.02 | Amrutha | Remote command buttons | AUTOMATED_VERIFIED | same cross-check | `Frontend/AdminDashboard/src/features/device-operations.tsx` | `RemoteCommands.test.tsx` | QA43 |
| A02.03 | Amrutha | Command-result presentation | AUTOMATED_VERIFIED | Dispatch and observed execution are shown separately (audit BUG 15) | same | `device-command-history.test.tsx` | QA43 |
| A02.04 | Amrutha | Maintenance controls | AUTOMATED_VERIFIED | inherited | same | `BatchEMaintenanceLeaseTests` (Backend) | QA22, QA23 |
| A03.01 | Amrutha | Pricing, quote, invoice and payment interfaces | AUTOMATED_VERIFIED | inherited | `Frontend/src/pages/BillingPage.tsx` | `BillingAndSessions.test.tsx`, Backend pricing tests | QA42 |
| A04.01 | Amrutha | Customer and staff management | AUTOMATED_VERIFIED | inherited | `Frontend/src/pages/customerPage.tsx`, `UsersPage.tsx` | `CustomerStaffRoleTests`, `UsersPage` loader tests | Browser run |
| A04.02 | Amrutha | Settings, roles, notifications | AUTOMATED_VERIFIED | Settings role-change reload defect fixed (J04.01). Restricted accounts: see K04.01 | `Frontend/src/pages/SettingsPage.tsx`, `RolesPage.tsx` | `LoaderOrdering.test.tsx`, `K04AuthorizationMatrixTests` | Browser run |

## Phase 5 - database, pricing and finance (Manjunath)

| ID | Owner | Description | Status | Finding and change | Verification | Blocker |
|---|---|---|---|---|---|---|
| M03.01 | Manjunath | Current schema | RUNTIME_VERIFIED | 24 migrations apply on a scratch database; the real database `gamingcafe_gcms` was only read, never migrated or written. `DatabaseSchemaStartupGuard` untouched | `PackagedMigrationTests` (13), `ModelSnapshotTests`; integration run below | none |
| M03.02 | Manjunath | Isolated PostgreSQL integration suite | RUNTIME_VERIFIED | Run against a fresh scratch database on a throwaway cluster, including the M03 drift tests | result in the verification section | none |
| M03.03 | Manjunath | Concurrency and constraints | RUNTIME_VERIFIED | One final invoice under concurrent finalization; one active session per PC; transaction rollback on invoice failure; command reservation concurrency | `M02FinalInvoiceTests`, `CommandReservationConcurrencyTests`, `PostgreSqlIntegrationTests` | none |
| M03.04 | Manjunath | Database recovery | RUNTIME_VERIFIED | Backup and restore rehearsed only on scratch copies (`Documentation/Production/DatabaseUpgradeRunbook.md`); `Backup-Database.ps1` had an unassigned-variable defect that made every backup fail; fixed | `ScriptVariableHygiene.Tests.ps1`, restore scripts tests | Restore into production not attempted |
| M01.01 | Manjunath | Authoritative pricing | AUTOMATED_VERIFIED | inherited | `PricingAndTaxRulesTests` (25), `SessionPricingAndLifecycleTests` | none |
| M01.02 | Manjunath | Tax and snapshots | AUTOMATED_VERIFIED | Missing or invalid tax configuration fails with an actionable error and no fallback | `MissingTaxConfiguration_FailsWithActionableError_AndNoFallback`, `Rounding_IsTwoDecimalsMidpointToEven_AndRecorded` | none |
| M02.01 | Manjunath | One final invoice per session | RUNTIME_VERIFIED | inherited | `M02FinalInvoiceTests` (8, PostgreSQL), `FinalInvoiceComposerTests` | none |
| M02.02 | Manjunath | Payment recording | AUTOMATED_VERIFIED | Explicit, idempotent, audited cash confirmation; mismatched idempotency keys rejected; gateway settlement is not claimed | `BillingServiceTests` | none |
| M02.03 | Manjunath | Financial reconciliation | AUTOMATED_VERIFIED | Void and refund keep history and enforce guards | `VoidInvoice_And_RefundWithReason_PreserveHistoryAndEnforceGuards` | cash-drawer totals not re-checked |
| A03.02 | Amrutha | Billing UI reconciles with the Backend | PENDING | Not re-verified | | Browser run (QA42) |
| M04.01 | Manjunath | Customer APIs | AUTOMATED_VERIFIED | inherited | `CustomerStaffRoleTests`, `PaymentHistory_And_InvoiceFilters_*` | none |
| M04.02 | Manjunath | Reporting APIs | AUTOMATED_VERIFIED | inherited | `ReportsController_ReturnsBranches_FilteredSummary_*` | totals vs persisted records not re-reconciled |
| M04.03 | Manjunath | Exports (CSV and PDF) | PENDING | Not re-verified; timezone boundaries unchecked | `Frontend/AdminDashboard/src/utils/exports.ts` | Missing approved formats are not recorded as complete |

## Phase 6 - Gaming Client (Roopesh)

The gaming client UI lives in the LockScreen project (`Client/LockScreen`). No interactive gaming desktop was available.

| ID | Description | Status | Evidence | Physical / blocker |
|---|---|---|---|---|
| GC01 | Opens during an authorized session and returns to LockScreen | PENDING | state machine tests only | QA10, QA16 |
| GC02 | Dashboard, navigation, command bindings | AUTOMATED_VERIFIED | `DashboardViewModel_*` (3) | visual check |
| GC03 | Game catalog, search, favourites, recent, station availability | AUTOMATED_VERIFIED | `DashboardViewModel_FiltersSearchCategoryFavoritesRecentAndInstalledStatus`, `InteractiveLibraryExposesOnlyLocallyValidAuthenticatedCatalogEntries` | visual check |
| GC04 | Approved launch only | AUTOMATED_VERIFIED | `StandaloneGameLauncherTests` (7): no shell, no caller arguments, approved executable forms only | QA20 |
| GC05 | Player messages | AUTOMATED_VERIFIED | see RC04 | QA17 |
| GC06 | Authoritative session information | AUTOMATED_VERIFIED | `LockScreenTests`, ordering tests | visual check |
| GC07 | Timer notifications (none above 15 min; 15 and 10 min temporary; 5 min persistent; zero locks) | AUTOMATED_VERIFIED | `SessionNotificationPolicyTests` (5): thresholds, no repeats after reconnect, re-arm only crossed thresholds | focus behaviour in a game: physical |
| GC08 | Extension requests | AUTOMATED_VERIFIED | `ExtensionRequestWorkflow_RequestsAndApprovesCorrectly`, `ExtensionApproval_WhenSessionEnded_LeavesRequestPendingAndCreatesNo*` | Client-side request UI not re-checked |
| GC09 | Recovery Center | AUTOMATED_VERIFIED | `BatchDRecoveryTests` (6): endpoint change keeps identity, private keys and PFX rejected, diagnostics redact secrets | QA39 |
| GC10 | Multiple monitors and fullscreen games | AUTOMATED_VERIFIED | `MultiMonitorOverlayManager_TargetsSecondaryMonitorsOnlyWhenLocked` | QA38; fullscreen games need a PC |

## Phase 7 - security, notifications and installer (Karthik, Roopesh)

| ID | Description | Status | Finding and change | Verification | Blocker |
|---|---|---|---|---|---|
| K04.01 | API authorization, branch isolation, revocation | AUTOMATED_VERIFIED | inherited; latest `HumanSecurityRevision` migration untouched | `K04AuthorizationMatrixTests`, `HumanAuthorizationTests`, `HumanJwtRevocationTests`, `BranchRealtimeIsolationTests` | none |
| K04.02 | Sensitive logging | AUTOMATED_VERIFIED | inherited | `ExceptionHandlingMiddlewareLoggingTests`, Recovery Center diagnostics redaction test | not re-reviewed line by line |
| K04.03 | CORS, rate limits, replay, device credential isolation | AUTOMATED_VERIFIED | inherited | `SecurityEnforcementTests`, `HardeningAndAntiTamperSecurityTests` | not re-reviewed |
| K04.04 | Dependency security checks (NU1900) | FIXED_IN_SOURCE | **Defect:** the API resolved transitive `Microsoft.Bcl.Cryptography` 10.0.2 (High, GHSA-jhxf-6qff-p2jg, CVE-2026-128145, JSON/CBOR validation denial of service, patched in 10.0.16), and `Directory.Build.props` suppressed NU1901-NU1904, so builds never showed it. **Fix:** pin `Microsoft.Bcl.Cryptography` and `System.Text.Json` 10.0.16 in the API, stop suppressing the warnings. NU1900 appeared once when the advisory feed could not be loaded; the repeat run retrieved it | `dotnet list package --vulnerable --include-transitive`: 9 of 9 projects clean after the change (4 flagged before); `npm audit`: 0 of 477 packages. This pass | **Runtime-level exposure remains:** the self-contained release embeds the .NET 10.0.15 runtime; 10.0.16 is the patched runtime. Install the 10.0.16 SDK on the build host and rebuild before any wider use |
| K04.05 | RSA signature policy | AUTOMATED_VERIFIED | Algorithm not changed | `SignedUpdateVerifier_*` | none |
| K05.01 | Notifications and outbox | AUTOMATED_VERIFIED | inherited | `NotificationOutboxDispatcher_DeliversAndRetriesWithBackoffOnFailure`, `NotificationService_IsolatesUsers_IdempotentlyFansOutOutbox_*`, `NotificationInboxConcurrencyTests` | none |
| K05.02 | Operational alerts (stale Agents, stuck commands, kiosk mismatch, service failure) | PENDING | **Gap, not implemented.** The Backend has no alert generation for these conditions. The only related feature is the Overview "Needs attention" widget, which derives pending approvals, offline PCs, maintenance and security failures from live data in the browser. Stuck commands and kiosk mismatch raise no alert. Recorded as missing, not as complete | `Frontend/AdminDashboard/src/features/overview/pages/OverviewWidgets.tsx` | Needs an approved alert list and delivery channel, then Backend work |
| K05.03 | Extension requests and audit events | AUTOMATED_VERIFIED | inherited | `ExtensionReview_NotifiesOnlyAfterStateIsSaved_*` | none |
| R03.01 | TLS security verification | AUTOMATED_VERIFIED | The audit reported two security tests failing for want of an elevated certificate store (AF04). In this pass, without elevation, all 21 security tests passed. The certificate tests use the CurrentUser store and removed what they created (checked: no GCMS certificate remains in CurrentUser or LocalMachine stores). Why the audit run failed was not established. TLS validation was not weakened | `LanTlsTests`, `TlsCertificateValidationTests`, `Test-LanCertificate.Tests.ps1`, security project 21/21 (this pass) | Trust of the server certificate from a second PC, hostname and IP SAN checks on real hosts (QA02) |
| R03.02 | Device credentials | AUTOMATED_VERIFIED | inherited | `AtomicConfigurationWriterTests`, `DeviceFlowHttpTests` (PostgreSQL) | none |
| R03.03 | Installer component packaging | AUTOMATED_VERIFIED (packaging); PENDING on hardware | Setup embeds the Agent, a payload archive (LockScreen with the Recovery Center, scripts, configuration) and an optional public `.cer`; the content check rejects keys. The gaming client UI is part of the LockScreen | `InstallerService_ExtractZipSafelyBlocksTraversalAndRejectsPfxPublicImport`; `GCMS-Client-Setup.exe` built and hash-verified in the release below | install on a second PC (QA01) |
| R03.04 | Installation startup sequence | AUTOMATED_VERIFIED | The script now verifies automatic start, crash recovery (restart after 5, 10 and 30 s, reset 1 day), installed Agent and Lock Screen, and identity, rolls back on failure, and reports protection only from the Agent's own state. It does not claim the overlay works | `ClientInstallVerification.Tests.ps1` (55 checks, 12 mutations caught), `ClientInstallRollback.Tests.ps1`; this pass | Overlay after install and after restart (QA06, QA28) |
| R03.05 | Graphical workflow for kiosk activation and recovery verification | PENDING | **Not implemented in this pass.** The wizard reports a verified protection state and refuses to claim protection otherwise, but activating the restrictive Windows policy is still an operator script step after recovery verification | `SetupProvisioningStagedLaunchAndEnforcement_RequireVerifiedRecoveryFirst` | Needs a product decision on where the activation lives, then WPF work |
| R03.06 | Installer and maintenance lease release | DEFERRED | The installer never acquires a server-side maintenance lease, so installation creates nothing to release. Backend lease expiry and reconciliation are covered (K03.02) | `BatchEMaintenanceLeaseTests` | Confirm what the original assignment intended (document unavailable) |
| R03.07 | Upgrade and rollback | AUTOMATED_VERIFIED | Rollback restores the previous state when verification fails; identity is preserved | `ClientInstallRollback.Tests.ps1` | QA40, QA41 on a disposable PC |
| R03.08 | Repair and uninstall | PENDING | Not re-verified | | QA40 |
| R03.09 | Signed updates | AUTOMATED_VERIFIED | Authenticode and SHA-256 verification kept; unsigned or mismatching packages rejected | `SignedUpdateVerifier_*`, `ClientUpdateCoordinator_*` | no certificate to test a valid package (RC15) |

## Phase 8 - integrated release (Roopesh)

| ID | Description | Status | Finding and change |
|---|---|---|---|
| R04.01 | Reconcile paths | AUTOMATED_VERIFIED | Release scripts already use the current folders. The builder gains `-ReleaseLabel`; the unsigned heading is now "UNSIGNED INTERNAL TESTING CANDIDATE" and `Complete-Pc1Deployment.ps1` recognises both headings (renaming it alone would have switched its acknowledgement prompt off) |
| R04.02 | Build matching components | AUTOMATED_VERIFIED | Server, Agent, LockScreen (with Recovery Center and the gaming client UI), Setup Wizard, `GCMS-Client-Setup.exe`, migration bundle and Admin build all produced by one `Build-ProductionRelease.ps1 -ReleaseLabel 1.0.1-rc1` run from one working tree; the script's fingerprint check would have aborted the run if the tree changed during it. Package: see release result |
| R04.03 | Integrated verification | AUTOMATED_VERIFIED | one sequential regression after the repairs (see the verification section); the release build then found AF11 and the affected PowerShell tests were re-run after its fix |
| R04.04 | Generate release | AUTOMATED_VERIFIED | `Release/GCMS-1.0.1-rc1-20261211-101631` (unsigned internal testing candidate). The first attempt failed at the migration-SQL check (defect AF11, fixed, see below) and its partial folder was deleted; the second run passed |
| R04.05 | Provenance | FIXED_IN_SOURCE | New `RELEASE-MANIFEST.json` (source commit, working-tree fingerprint, tool versions, component versions, SHA-256, Authenticode status, Admin and database digests, migration order, physical acceptance PENDING). `ReleaseManifest.Tests.ps1`; 21 mutations caught |
| R04.06 | Release security scan | AUTOMATED_VERIFIED | `Assert-ReleaseContent` (backups, seeds, identity and credential files, keys, loopback endpoints, connection strings) passed inside the build, and `verify_release.py`, written independently of the build scripts, found no forbidden names and no absolute paths or account names in the manifest | none |

## Phase 9 - physical and end-to-end acceptance

All QA01-QA45 are **PENDING**: no authorized disposable Client PC or Windows VM was available. `Documentation/Project/TWO_PC_ACCEPTANCE_CHECKLIST.md` (shipped in the release) lists 24 consolidated checks with expected results and the automated evidence that does not substitute for them. The QA numbers referenced above map onto those checks; for each executed test the record must hold environment, expected and actual result, pass or fail, command or session ID, sanitized logs, screenshots and any related bug. Nothing has been executed, so nothing is recorded as passed.

## Phase 10 - deferred commercial functionality

| ID | Owner | Status | Note |
|---|---|---|---|
| A05 | Amrutha | DEFERRED | Existing implementation preserved (membership, wallet, loyalty, reservations, booking, POS, food, inventory, remaining reports). Not modified; not marked complete |
| M05 | Manjunath | DEFERRED | same |
| M06 | Manjunath | DEFERRED | same. Exact scope of A05, M05 and M06 comes from the original assignment document, which is unavailable |

## Phase 11 - final production hardening

All DEFERRED until core acceptance: production PostgreSQL TLS (not modified), Backend Windows service (not installed; the Backend keeps running from a terminal), certificate lifecycle and rotation, signed release packages and signed Client updates (no certificate), production database recovery, monitoring, performance, Windows and game compatibility, final production acceptance and lead approval.

## Developer-wise completion

Derived from the lowest child status. Nothing is COMPLETE or PHYSICAL_VERIFIED.

| Developer | Task | Status | Why |
|---|---|---|---|
| Jagadesh | J01 | PENDING | navigation parity and shared subscriptions not re-reviewed |
| Jagadesh | J02 | AUTOMATED_VERIFIED | AF06 fix is in the working tree (made outside this pass, uncommitted); adapter tests pass |
| Jagadesh | J03 | PENDING | timer sync and reload not re-reviewed |
| Jagadesh | J04 | PENDING | hook warnings fixed (AUTOMATED_VERIFIED); frontend regression needs a browser |
| Jagadesh | J05 | AUTOMATED_VERIFIED | layout tests |
| Amrutha | A01 | AUTOMATED_VERIFIED | handlers and routes; browser pending |
| Amrutha | A02 | AUTOMATED_VERIFIED | handlers and routes; browser pending |
| Amrutha | A03 | PENDING | billing UI reconciliation not re-verified |
| Amrutha | A04 | AUTOMATED_VERIFIED | inherited |
| Amrutha | A05 | DEFERRED | commercial |
| Karthik | K01 | RUNTIME_VERIFIED | PostgreSQL device flow |
| Karthik | K02 | RUNTIME_VERIFIED | AF02 fix and ordering contract |
| Karthik | K03 | RUNTIME_VERIFIED | lifecycle and reservations on PostgreSQL |
| Karthik | K04 | FIXED_IN_SOURCE | dependency advisory fixed in source; runtime patch (10.0.16) still needed on the build host |
| Karthik | K05 | PENDING | operational alerts not re-verified |
| Manjunath | M01 | AUTOMATED_VERIFIED | pricing |
| Manjunath | M02 | AUTOMATED_VERIFIED | invoices (PostgreSQL) and payments |
| Manjunath | M03 | RUNTIME_VERIFIED | scratch PostgreSQL |
| Manjunath | M04 | PENDING | exports not re-verified |
| Manjunath | M05, M06 | DEFERRED | commercial |
| Roopesh | R01 | AUTOMATED_VERIFIED | LOCK, UNLOCK; physical pending |
| Roopesh | R02 | AUTOMATED_VERIFIED | AF01 fixed; physical pending |
| Roopesh | R03 | PENDING | R03.05 graphical activation not implemented; R03.06 needs a scope decision |
| Roopesh | R04 | AUTOMATED_VERIFIED | unsigned internal testing candidate built, hash-verified and scanned; signing and hardware acceptance remain |

## Known bugs and regressions (updated from audit 06)

| ID | Previous observation | Status now |
|---|---|---|
| BUG 01-06 | heartbeat without commands; LOCK, UNLOCK and IPC results; LockScreen start and restart | AUTOMATED_VERIFIED (correlated results, watchdog); installed-PC proof PENDING |
| BUG 07 / AF01 | invalid enforcement state unsafe | FIXED_IN_SOURCE, AUTOMATED_VERIFIED; physical PENDING |
| BUG 08-09, 12 | re-enrolment and station | AUTOMATED_VERIFIED and RUNTIME_VERIFIED (PostgreSQL) |
| BUG 10 | stale reservation blocked sessions | RUNTIME_VERIFIED (lease and reservation tests); physical PENDING |
| BUG 11, 13 | approval dialogs, Admin controls | AUTOMATED_VERIFIED; authenticated browser acceptance PENDING |
| BUG 14 / AF02 | acknowledgements and ordering | contract documented; transfer race fixed; RUNTIME_VERIFIED |
| BUG 15 | dispatch shown as success | fixed in source (earlier), AUTOMATED_VERIFIED |
| BUG 16 | Gaming Client UI unverified | still unverified (no interactive desktop) |
| BUG 17 | installer claimed protection | fixed: Setup believes only the Agent's own report |
| BUG 18 | recovery unreliable | AUTOMATED_VERIFIED; reboot proof PENDING |
| BUG 19 | membership 404 | not re-verified (deferred commercial) |
| BUG 20 | pending migrations blocked the Backend | RUNTIME_VERIFIED |
| AF03 | release folder empty | a release now exists (unsigned internal testing candidate); see release result. Building it exposed AF11 |
| AF04 | two TLS tests need elevation | not reproduced in this pass: 21 of 21 security tests passed without elevation (the untracked note `Documentation/GCMS-CURRENT-KNOWN-BUGS-AND-REGRESSIONS.md`, written elsewhere at 01:18, recorded 19 passed and 2 blocked; the cause of the difference is unknown); LAN trust on a second PC is still PENDING |
| AF05 | five hook warnings | fixed, 0 warnings |
| AF06 | Overview games and bookings | fixed in the working tree by uncommitted edits not made in this pass (author not confirmed; see "Working-tree changes not made in this pass"); covered by `live.test.ts` and `OverviewWidgets.test.tsx`, which pass; browser proof PENDING |
| NEW AF07 | vulnerable `Microsoft.Bcl.Cryptography` 10.0.2 hidden by suppressed warnings | pinned to 10.0.16; warnings visible (K04.04) |
| NEW AF08 | `Backup-Database.ps1` read an unassigned variable on its first check, so no backup could be taken | fixed; a script lint now guards every script |
| NEW AF09 | Setup accepted a protection reason with a trailing newline | fixed (`\z`) |
| NEW AF10 | Setup printed "protection active" because a marker file existed | fixed (AF01) |
| NEW AF11 | `ReleasePreflight.ps1` required exactly 18 migrations while the source compiles 24, so every release build stopped after minutes of publishing with "must contain exactly 18 migration history entries. Found 24" | fixed: the list is now a function holding all 24 in EF order; `Scripts/Tests/ReleaseMigrationList.Tests.ps1` (17 checks) compares it with the `[Migration]` attributes in the sources, so a new migration without a list update fails a fast test instead of a release build; 6 deliberate breakages were all caught |

## Remaining production blockers

1. No code-signing certificate: every binary and script is unsigned, so the release is an unsigned internal testing candidate and the signed-update path cannot be exercised.
2. All physical acceptance (QA01-QA45) is PENDING: no disposable Client PC or VM.
3. The self-contained release embeds the .NET 10.0.15 runtime (`System.Private.CoreLib` and `System.Text.Json` are 10.0.15 in the package); the patched runtime is 10.0.16. Only `Microsoft.Bcl.Cryptography` shipped at the patched 10.0.16. Install the 10.0.16 SDK on the build host and rebuild.
4. Restrictive Windows hardening is not applied by the installer and has no graphical workflow (R03.05).
5. Production PostgreSQL TLS and the Backend Windows service are deliberately not done (internal testing phase).
6. Decisions for the owner: commit and push approval; the SESSION_TRANSFERRED pricing amendment (patch prepared, not applied); applying anything to the real database; `Backend/wwwroot/index.html`; untracked `.docx` files and extra dumps in `Scripts/Database/Backup/`; 35 leftover test customers in the real database (untouched).

## Current test and verification report (run on 2026-12-11, after all source repairs)

One integrated regression, run once, sequentially, from a working tree containing every change in this pass except one: the release build that followed found AF11 (stale migration list), so `ReleasePreflight.ps1` and the new `ReleaseMigrationList.Tests.ps1` were changed after this run. That change touches only PowerShell, so the .NET and Admin results are unaffected; the PowerShell tests marked below were re-run after it. Nothing below is reused from an earlier run. All steps exited 0.

| Suite | Result |
|---|---|
| Backend unit (`GamingCafe.Api.Tests`) | 285 passed, 0 failed (audit baseline 282) |
| Client Agent, LockScreen, Setup logic (`GamingCafe.Agent.Tests`) | 302 passed, 0 failed (audit baseline 170) |
| Security (`GamingCafe.SecurityTests`), not elevated | 21 passed, 0 failed (audit: 19 of 21) |
| PostgreSQL integration (`GamingCafe.IntegrationTests`), fresh scratch database with 24 migrations and the development seed on a throwaway cluster at 127.0.0.1:55432, includes the M03 drift tests | 215 passed, 0 failed, 0 skipped (2 m 53 s) |
| Admin lint (`eslint .`) | 0 errors, 0 warnings (audit: 5 warnings) |
| Admin type check (`tsc --noEmit`) | clean |
| Admin tests (`vitest run`) | 34 files, 292 tests passed (audit baseline 272; this pass's own additions brought it to 288, the other four come from the AF06 edits described below) |
| Admin adapter contract test (`node --test`) | 10 of 10 |
| PowerShell: ApplicationRoleGrant / DatabaseTargetGuard / GamingPcPolicyReversibility / LockScreenHardening | 38 / 10 / 18 / 31 checks passed |
| PowerShell: ReleaseManifest / ScriptVariableHygiene (46 scripts) / Test-LanCertificate | 61 / 4 / 13 checks passed (the first two re-run after the AF11 fix: still 61 and 4 with 47 scripts) |
| PowerShell: ReleaseMigrationList (new, after the AF11 fix found by the build) | 17 checks passed; 6 of 6 mutations of the list caught |
| PowerShell: ClientInstallVerification / ClientInstallRollback | 55 checks / pass |
| NuGet vulnerability scan (`dotnet list package --vulnerable --include-transitive`), 9 projects | clean after the pin (4 projects flagged one High advisory before it) |
| `npm audit` | 0 vulnerabilities in 477 packages |

Mutation checks (a deliberately broken copy of the code must fail the new tests): AF01 Agent code 10, installer and ordering 12, hardening script 5, AF02 2, frontend 15, installer verification 12, release manifest 21. All were caught.

What this does **not** show: no authenticated browser run, no physical Client PC, no ten-PC soak, no disruptive command, no signed-update flow. The real database `gamingcafe_gcms` was never migrated, written or tested against; `gamingcafe` and `gamingcafe1` were not touched (unreviewed, not modified). A build warning `NU1510` for the pinned `System.Text.Json` is expected and informational.

## Checkpoints (concise)

- **R02.01 / AF01:** FIXED_IN_SOURCE then AUTOMATED_VERIFIED. Defect: invalid or missing enforcement state could leave the desktop open. Files: Agent security, Program, worker, installer service, hardening scripts. Verification: 34 + 8 + 10 new Client tests, 22 mutations caught. Blocker: physical proof. Next: K02.01.
- **K02.01 / AF02:** RUNTIME_VERIFIED. Defect: transfer race returned HTTP 500; unused weaker copy of the ordering rule. Files: `ArenaActionsService.cs`, `SessionSyncService.cs`, contract document. Verification: 27 contract tests, 2 PostgreSQL race tests. Blocker: none for source.
- **J04.01 / AF05:** AUTOMATED_VERIFIED. Defect: five loaders hid four real stale-response bugs. Files: `useLatestRequest.ts`, five pages. Verification: 16 new tests, lint clean, 15 mutations caught.
- **R03.04:** AUTOMATED_VERIFIED. Defect: install could report success on service start alone. Files: `Install-ClientSuite.ps1`, `InstallerService.cs`. Verification: 55 checks, 12 mutations caught, trailing-newline parser bug fixed. Blocker: overlay after install is physical.
- **R02.01 documentation (TASK 08):** the shipped acceptance checklist was rewritten as 24 items, all PENDING.
- **K04.04:** FIXED_IN_SOURCE. Defect: vulnerable transitive package hidden by suppressed warnings. Files: `Backend/GamingCafe.Api.csproj`, `Directory.Build.props`. Verification: scan clean, 285 + 215 tests pass after the change. Blocker: the .NET 10.0.16 runtime on the build host.
- **R04.02 / R04.04 / R04.06 / R03.03:** AUTOMATED_VERIFIED. Defect found by building: AF11 (stale 18-migration list). Files: `Scripts/Deployment/Scripts/ReleasePreflight.ps1`, new `Scripts/Tests/ReleaseMigrationList.Tests.ps1`. Verification: second build exit 0; independent verifier found no problems; 941 files, 941 checksum lines, 0 mismatches. Blocker: no signing certificate; no hardware run.
- **R04.05:** FIXED_IN_SOURCE. Defect: no single provenance record, and the unsigned heading did not say "internal testing". Files: `ReleasePreflight.ps1`, `Build-ProductionRelease.ps1`, `Complete-Pc1Deployment.ps1`. Verification: `ReleaseManifest.Tests.ps1`, 21 mutations caught.
- **K05.02:** PENDING. Gap: no alert generation for stuck commands or kiosk mismatch.
- **R03.05:** PENDING. Gap: no graphical workflow to activate kiosk hardening.

## Working-tree changes not made in this pass

These were found in the working tree while preparing the build. They are preserved untouched, were included in the release's working-tree digest, and are not part of this pass's commits.

- Nine modified files under `Frontend/AdminDashboard/src` (`features/__tests__/BusinessModules.test.tsx`, `features/floor/pages/Floor.test.tsx`, `StationDetailsKeyboard.test.tsx`, `features/overview/pages/Overview.tsx`, `OverviewWidgets.tsx`, `OverviewWidgets.test.tsx`, `services/live.ts`, `services/live.test.ts`, `types/index.ts`); they implement the AF06 "unavailable" handling and add four tests.
- Untracked `Documentation/GCMS-CURRENT-KNOWN-BUGS-AND-REGRESSIONS.md` and `Documentation/GCMS-PHYSICAL-ACCEPTANCE-CHECKLIST.md` (01:05-01:18). Their AF numbers overlap this file; where they disagree (AF03 "no release generated", AF04 "19 passed, 2 blocked", SEC-NU1900 "feed unreachable") this file reflects what was run in this pass.
- Untracked `Backend/GamingCafeApi/GamingCafe.Api.csproj` (created 10:04:18 on 2026-12-11, source unknown). It uses the old folder layout (`..\..\client\GamingCafeClientShared`), is not in the solution, contains no source files and is not used by the release script (which publishes `Backend/GamingCafe.Api.csproj`). Left in place; it should be deleted or ignored by its owner.
- Other tools were running on this machine during the pass (an editor and a second coding assistant), so attribution of the above is unconfirmed. Branch at the time of writing: `Dev-roo`, HEAD `cefa9e8`.

## Release result

Built on 2026-12-11 10:16-10:19 (IST) by `Scripts\Deployment\Scripts\Build-ProductionRelease.ps1 -ReleaseLabel 1.0.1-rc1` on the .NET 10.0.404 SDK, exit code 0. Source: base commit `cefa9e8b3536` plus uncommitted changes (`hasUncommittedChanges: true`, working-tree digest `56FCBDD08F5F4AFF...`, taken when the build started; edits made to the trackers after the build are not covered by it).

- **Release folder:** `Release\GCMS-1.0.1-rc1-20261211-101631` (inside the repository, git-ignored; 941 files, about 939 MB).
- **Client installer:** `Release\GCMS-1.0.1-rc1-20261211-101631\Client\Setup\GCMS-Client-Setup.exe` (236,321,502 bytes, SHA-256 `190383e60de027433dc4d583a176f6d07634f60b7add7d84db6c3b35071d9978`; byte-identical to `GamingCafeAgentSetup-x64.exe` in the same folder).
- **Classification:** UNSIGNED INTERNAL TESTING CANDIDATE. 26 executables and scripts are unsigned; there is no signing certificate. Physical two-PC acceptance is PENDING. This package must not be described as commercially approved.
- **Contents:** `Server\` (API, `GamingCafe.Migrations.exe`, Admin build in `wwwroot`, deployment scripts, database scripts), `Client\Agent`, `Client\LockScreen` (Lock Screen, Recovery Center, gaming client UI), `Client\Setup`, `Documentation\`, `INSTALLATION_GUIDE.md`, `RELEASE_STATUS.md`, `RELEASE-MANIFEST.json`, `SOURCE-MANIFEST.json`, `AUTHENTICODE-VERIFICATION.json`, `SHA256SUMS.txt`.
- **Checks on the finished folder:** 941 files, 941 checksum lines, 0 mismatched, 0 unlisted, 0 missing; every component digest in the manifest matches the file; 24 migrations in EF order in the manifest; 46 Admin files; no backups, seeds, identity files, keys or credentials; no absolute path or account name in the manifest. `verify_release.py` reports "no problems found".
- **Not verified here:** that the installer runs on a clean Windows PC, that the Lock Screen appears, anything on the signed-update path. `GamingCafe.Migrations.exe` reports a product version with an unrelated commit suffix because the EF bundle template stamps its own; the manifest and checksums are the provenance record.
- **Failed first attempt:** the same command failed at the migration-SQL check (AF11) before packaging. Its partial folder was removed; nothing from it was shipped.
- **Database:** no migration was applied anywhere by the build. `gamingcafe_gcms`, `gamingcafe` and `gamingcafe1` were not touched.
