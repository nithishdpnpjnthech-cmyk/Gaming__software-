# GCMS-1061 two-PC Windows acceptance procedure

**Execution status** BLOCKED pending authorized Windows devices and assigned operators. This procedure records evidence to collect during acceptance.

## Setup

- Use two authorized Windows test PCs on the same test network. PC A runs the staging Admin browser and a second browser profile. PC B runs the version-matched GCMS Client Agent and LockScreen. Use an isolated staging backend and PostgreSQL database with the reviewed schema.
- Enroll PC B, approve its staging device identity, and confirm online presence and Agent connectivity. Use test-only profiles and an Owner or Manager account plus a Cashier account for the permission check. Use an unused test station and approved short test-session durations.
- Synchronize PC clocks and record browser, server, Agent and LockScreen versions, test environment, station ID, and time zone. Keep any clocks or network logs free of tokens and customer data.

## J03 timer sequence

| Step | Operator action | Expected result and evidence |
|---|---|---|
| 1 | Start one short test session on PC B. Open Session Manager in both profiles and open Gaming Floor for the same station. | Capture session ID, active API `endTimeUtc`, local clock, and all three displays. Active countdown equals the server deadline minus the observation time, within one display tick once updates settle. |
| 2 | Pause from one profile. Wait at least ten seconds. | Both profiles and Floor settle on PAUSED and display the same frozen server `remainingSeconds`. Record the response and LockScreen observation. |
| 3 | Reload one profile and interrupt/reconnect its staging network briefly. Keep the second profile open. | Reload and reconnect recover the same server session. A paused timer stays frozen and an active timer continues from the persisted UTC deadline. Record timing and reconnect evidence. |
| 4 | Resume and then Extend by the configured test increment. | The server returns ACTIVE and a recalculated deadline. All displays converge on that deadline. Capture the resume and extension responses, remaining time, and resulting invoice once. |
| 5 | Let the session expire. Attempt to use a change-time dialog that was opened before expiry. | Countdown stops at zero. Pause/Resume/Extend are unavailable or rejected by fresh verification. The row leaves the active view after server completion. Verify End is still allowed while staging reports ACTIVE/PAUSED. Capture final history and observed lock. |
| 6 | Repeat with a second session. Open End in one browser, finalize it from the other, then confirm the original dialog. | Fresh validation reports the changed state and prevents a redundant End. Capture the session ID and sanitized HTTP evidence. |
| 7 | Open the session and command routes as Cashier, including direct legacy links. | Start and dispatch are restricted. Authorized session controls and command history are accessible. Record expected UI and API outcomes. |

## K03/R01 command sequence

Use PC B after all test sessions have ended. For each authorized command (Lock, Unlock, Refresh Status, Restart, Shutdown, Sleep, Hibernate, and Wake if supported), capture the requested ID, dispatch response, history timestamps, final Agent-reported status, and actual PC B behavior. Require observed device evidence before reporting physical application. For Wake, record packet dispatch and separately observe whether the PC wakes.

- Start with PC B offline and send a test status request. Capture PENDING. Reconnect before expiry and record dispatch and authenticated receipt when visible. Verify the result uses the same command ID.
- Run a separate offline status request past its expiry. Confirm EXPIRED and verify that reconnect does not run the expired request.
- For a pre-approved failure test, use an unsupported power capability or an unavailable LockScreen after confirming there are no paid sessions. Record the server error, final state, and actual device state. Repeat query refresh and verify no extra command POST.
- If Windows schedules a restart or shutdown, capture scheduling separately from physical execution. An unobserved outcome remains SCHEDULED or UNKNOWN according to the server lifecycle. Reconnect and refresh history to verify the latest persisted state. Keep accepted, dispatched, acknowledged, and applied observations separate.

For each case record **PASS**, **FAIL**, or **BLOCKED**, with UTC timestamps, observed result, a sanitized screenshot or log, and operator initials. Attach reviewed evidence only after owner approval.
