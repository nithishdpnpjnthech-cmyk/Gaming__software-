# Two-PC physical acceptance checklist

Status: **NOT VERIFIED. Every item is PENDING until it is run on physical PC 1 (server) and PC 2 (gaming PC).**
Automated tests prove the code paths; none of them proves the Lock Screen is on a real desktop, or that Windows
restarts, crashes or power loss leave a PC protected. A local simulator is not physical acceptance. Mark an item
PASS only with a timestamp and a redacted log or screenshot; a failed or skipped item stays FAIL or PENDING.

Run it against an **unsigned internal testing candidate** only on test PCs and a disposable or backed-up database.
Never run items 11 to 14 or 23 on a PC that serves customers.

| # | Check | Expected result | Automated evidence (not a substitute) | Status |
|---|---|---|---|---|
| 1 | Release integrity: verify every `SHA256SUMS.txt` entry, read `RELEASE_STATUS.md`, `RELEASE-MANIFEST.json` and `SOURCE-MANIFEST.json` | All hashes match; status says unsigned internal testing candidate; commit and working-tree digest are recorded | release build checks | PENDING |
| 2 | PC 1: back up, then apply the migration bundle to an isolated PostgreSQL target with `SSL Mode=VerifyFull` | 24 migrations in order; `GET /api/health/ready` is `Ready`; the application role is least-privilege | `PackagedMigrationTests`, `M03*Tests` | PENDING |
| 3 | PC 1: create the first administrator with the elevated interactive command; sign in over HTTPS | Sign-in works; no default or seeded account exists | `DeviceFlowHttpTests` | PENDING |
| 4 | PC 1: generate a SAN certificate (DNS name and IPv4), set the Private/Domain firewall rule, run the 2 elevated TLS tests | Certificate validates for both names; both elevated tests pass | `Test-LanCertificate.Tests.ps1`; 2 security tests need elevation | PENDING |
| 5 | PC 2: trust the server certificate; try an untrusted and a wrong-host certificate | The valid one connects; both others are rejected | `SecurityTests` | PENDING |
| 6 | PC 2: run `GCMS-Client-Setup.exe` elevated | Output says "Deployment verified: automatic start at boot, crash recovery ..."; service is Automatic (not delayed) with restart after 5/10/30 s; on a fresh install protection is reported NOT ACTIVE (staged off), never active | `ClientInstallVerification.Tests.ps1`, `ProtectionStateReportTests` | PENDING |
| 7 | Enrol: device shows PENDING with its identity; approve it; then cut PC 2's network for longer than `heartbeat_timeout_seconds` and restore it | Agent connects over `wss`, heartbeats are accepted, dashboard shows Online with a recent `LastSeenAt`; it shows Offline during the cut and Online again afterwards without re-enrolling | `DeviceFlowHttpTests`, `AgentBackendContractE2ETests` | PENDING |
| 8 | PC 2: provision the maintenance credential (16+ characters), pass the recovery test, enable enforcement; run `GamingCafe.ClientAgent.exe --protection-state` | Report shows `enforced` and `healthy` true; the installer or wizard now says protection is ACTIVE | `EnforcementStateTests`, `SetupProvisioningStagedLaunchAndEnforcement_RequireVerifiedRecoveryFirst` | PENDING |
| 9 | PC 2: restart Windows, sign in, do not touch anything. Record seconds from the desktop appearing to the overlay covering it | The Lock Screen covers the desktop without a manual start; record the seconds (the owner sets the accepted limit) | `UiWatchdog_*`, `InteractiveSessionLauncher_*` | PENDING |
| 10 | PC 2: power off hard (no shutdown) and start again | Same as 9; service started before sign-in; no session or ordering state lost | `Decision_IsPersistedState_*`, `AdministrativeLock_AgentRestartReplaysLockDespiteActiveSnapshot` | PENDING |
| 11 | PC 2: end the Lock Screen process (by PID) while a user is signed in | The service relaunches it, the desktop is covered again; record the seconds | `UiWatchdog_RecoversAnInstalledCompanionThatNeverConnects` | PENDING |
| 12 | PC 2: end the Agent service process (by PID), no paid session | Windows restarts it within about 5 s; the overlay stays; an administrative lock is still in force | `WorkerFailure_SetsNonZeroExitCode_*` | PENDING |
| 13 | PC 2 (test PC): as a standard user try to stop the service, edit the install folders, delete `enforcement.json`; then restart the service as administrator | Access is denied; after the marker is deleted and the service restarted, the PC is still enforced and `--protection-state` names the cause | `EnforcementStateTests`, `FailClosedStartupTests` | PENDING |
| 14 | PC 2 (test PC): corrupt `agent_config.json`, restart the service; then repair the file | Desktop stays covered with a recovery notice while corrupt; repairing resumes normal work without a restart | `FailClosedStartupTests` | PENDING |
| 15 | Admin LOCK then UNLOCK on PC 2, with and without a paid session | LOCKED is reported only after the overlay was observed, otherwise UNKNOWN; UNLOCK works only with entitlement; history shows each state truthfully | `CommandRequest_RequiresCorrelatedLockScreenResult`, `ObservedLockRecoveryTests` | PENDING |
| 16 | Send a player message; run GET STATUS | The message appears on PC 2 and the result says the companion accepted it; status returns what the companion observed | `CommandRequestOutcome_PreservesCompanionRejectionReason` | PENDING |
| 17 | Session on PC 2: start, pause, resume, extend, end | PC unlocks on start, covers on pause and end, time and INR totals match the invoice, nothing is billed twice | `SessionManagerHttpTests`, `SessionCompletionLockTests` | PENDING |
| 18 | Transfer a session PC 2 to another PC; try it while the session is being paused | The source locks and the target unlocks; the racing attempt gives a conflict message and moves nothing | `SessionTransferRaceTests` | PENDING |
| 19 | Stop the server during a paid session for longer than the heartbeat timeout, then start it | The session keeps running locally and time keeps counting; after reconnecting the server and PC agree and billing is not duplicated | `PostgreSql_PausedSession_RealIpcRestart_BackendOutage_*` | PENDING |
| 20 | Disposable database only: restore a backup older than the PC's ordering record | Every PC refuses the older state and stays locked until `session-ordering.bin` is moved aside (see `SessionOrderingContract.md`) | `SessionOrderingContractTests` | PENDING |
| 21 | Revoke a device; authorise re-enrolment; reject another | A revoked device is disconnected, rejected on its next sign-in and locked; re-enrolment keeps one device identity | `DeviceFlowHttpTests`, `K01DeviceLifecycleTests` | PENDING |
| 22 | Enter maintenance with an active, paused and created session, then with none; exit | Refused while any of those sessions exists; allowed when idle; exit relocks; an expired lease no longer blocks new sessions | `AcquireMaintenanceLease_*`, `PostgreSql_MaintenanceMode_*` | PENDING |
| 23 | PC 2 (test PC): RESTART, SHUTDOWN, SLEEP and WAKE (Wake-on-LAN) from the dashboard | Results read scheduled or unknown, never succeeded on their own; a sent magic packet is not a wake; confirm on the PC | `UnknownPowerOutcome_ReservesDeviceUntilCommandDeadline` | PENDING |
| 24 | Upgrade: run the installer again over a working PC 2, then once more with a locked file to force a failure; then the Recovery Center diagnostic bundle | Upgrade keeps the device identity and approval; the forced failure rolls back to the previous binaries; the bundle contains no secrets | `ClientInstallRollback.Tests.ps1`, `RecoveryCenterService_*` | PENDING |

Not covered here because it cannot be tested yet: a signed client update and its rollback (needs an organisational
signing certificate), and signature validity of any artifact (this candidate is unsigned).

Attach timestamps and redacted logs for each completed check. Results go in the status column as PASS, FAIL or
PENDING, with the evidence path; never write PASS from the automated column.
