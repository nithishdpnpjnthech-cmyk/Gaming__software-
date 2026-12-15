# GCMS 1.0.2-rc13: regression protection matrix

What protects each working feature from breaking again. "Physical" means it still has to be seen on two real PCs; automated tests cannot show it.

## Fixed in RC13

| Area | What was broken | Test that would catch it | Physical check |
|---|---|---|---|
| Seven remote commands | Database rejected them (server error) | `RemoteCommandStorageTests` (PostgreSQL: every command sent, received, completed) | 15, 18 to 21, 25 |
| "Received" notice | Refused for 7 commands, false security events | `RemoteCommandStorageTests` | 32 |
| Command slowdown over time | Agent history never cleared | `CommandJournalRetentionTests` | 12, 13 |
| Reconnect delay | Up to 30 s | `ServerReconnectDelayTests` | 26, 27 |
| Agent keep-alive | Depended on the heartbeat setting | `ServerReconnectDelayTests` | 27 |
| Restart shown as done | Without proof of a reboot | `PowerEvidenceAndAgentVersionTests` | 22 |
| Conflicting commands | Could overlap | `CommandConflictTests`, `RemoteCommands.test.tsx` | 22 |
| Maintenance during a paid session | Accepted | `BatchBCommandLifecycleTests`, `BatchEMaintenanceLeaseTests` | 16 |
| Remote maintenance expiry and confirmation | Unreliable | `RemoteMaintenanceTests` | 17, 18 |
| Lock Screen message deadlock | Could stop reading | `RemoteMaintenanceTests` | 15 |
| Remote Launch game | Always rejected | `RemoteLaunchPayloadTests` | 20 |
| Password focus and keys | Focus lost | `CounterMessageAndFocusTests`, `SafePreviewTests` | 29, 30 |
| Counter message and extension notices | Missed or short | `CounterMessageAndFocusTests` | 10, 15 |
| Lock Screen layout | Wrapped or clipped | `SafePreviewTests` (1024x768 to 3840x2160) | 31 |
| Extension requests on the dashboard | Little detail | `BillingAndSessions.test.tsx` | 9 |
| Locked PC not visible | Start session gave no warning | `BatchEMaintenanceLeaseTests`, `StartForm.test.tsx`, `live.test.ts` | 14 |

## Previously working, protected

| Area | Tests | Physical check |
|---|---|---|
| Install, repair, maintenance storage | `MaintenanceStorageDirectoryTests`, `InstallCompletionTests`, `MaintenanceAccessTests`, `InstallerScriptRunnerTests`, `Scripts/Tests` | 3 |
| Lock Screen autostart and companion | Client tests | 4 |
| Certificate trust and TLS checks | `Scripts/Tests` (certificate lifecycle), security tests | 4 |
| Enrollment and device identity | `DeviceFlowHttpTests`, `K01DeviceLifecycleTests` | 3, 5 |
| Heartbeat and reconnect | Integration and client tests, `signalrKeepAlive.test.ts` | 27 |
| Sessions, billing, extension | `SessionPricingAndLifecycleTests`, `SessionManagerHttpTests`, `M02FinalInvoiceTests`, `CustomerSessionPostgreSqlTests` | 6 to 11, 28 |
| Sign-in and permissions | Security tests, `ApiEndpointSweepTests` | 2 |
| Database upgrade | `PackagedMigrationTests`, `MigrationIdentityTests`, `ReleaseMigrationList.Tests.ps1` | 1 |

Physical check numbers refer to `GCMS_TWO_PC_PHYSICAL_TEST_CHECKLIST.md`.
