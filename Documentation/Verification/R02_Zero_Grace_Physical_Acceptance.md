# R02 zero-grace physical acceptance — pending

Use an authorized test PC, synthetic paid session, and approved maintenance window. Capture device and session IDs, backend session and billing state, Agent and LockScreen logs, timestamps and screenshots for each case. Do not perform power, service, network, clock or emergency-recovery tests without separate approval. Record actual results and pass/fail beside each case.

| ID | Procedure | Expected result |
|---|---|---|
| OG-01 | Disconnect the network during an active session; observe through the last trusted expiry. | Play continues only through the trusted entitlement; lock appears at expiry. No extra grace. |
| OG-02 | Pause a session, disconnect, wait, and reconnect. | PC stays locked; paused paid time is preserved; no offline resume or duplicate session/billing record. |
| OG-03 | Disconnect and restart the Agent, then reconnect. | If time cannot be reliably verified, lock until backend reconciliation; preserve identity, session and billing. |
| OG-04 | Disconnect and restart Windows, then reconnect. | Lock until trusted entitlement is verified; preserve identity, enrollment and session. |
| OG-05 | Change the local clock forward and backward while disconnected. | No additional playing time; untrusted restart state remains locked. |
| OG-06 | On a disposable test installation, corrupt the protected recovery snapshot and restart the Agent. | Lock and wait for authoritative recovery; no session termination or invoice caused by the lock. |
| OG-07 | Apply administrative lock during an active session, disconnect and reconnect. | Administrative lock persists across session updates and process restart until authorized unlock. |
| OG-08 | Under approved outage conditions use an authorized emergency recovery and allow its lease to expire. | Access is time-limited, relocks, creates auditable events that sync after reconnect, and does not extend paid entitlement. |
| OG-09 | Run a fullscreen game across offline expiry and repeat with delayed or restarted LockScreen. | LockScreen visibly enforces expiry; applications are not forcibly terminated. |
| OG-10 | In an isolated test installation, deliberately block the LockScreen WPF dispatcher while leaving its IPC process alive; allow the watchdog recovery window. | Three timed-out UI probes trigger bounded recovery of only the installed companion in the active console session. The recovered UI receives current lock and entitlement state, no additional time is granted, and unrelated applications remain running. Record PIDs, IPC/Agent logs, timestamps and visible state. Repeat with a legacy companion that rejects the probe; it must not be terminated. |
| OG-11 | On two approved test devices, transfer a paid session and deliver or replay delayed start, pause, resume and end notifications after the transfer. | Each Agent reconciles to its own ordered backend snapshot; source remains locked, destination reflects only current entitlement, and neither gets extra paid time. Record both device watermarks, session revision, command IDs, UI state and billing records. |
| OG-12 | On a disposable test client, save an earlier protected ordering file, finish the session and restart the Agent with the earlier file under an authorized recovery exercise. | The Agent remains locked until it obtains the current authenticated backend snapshot; the earlier local file alone never unlocks the PC. Capture before/after ordering values and verify session and billing records. |

Recovery: restore network and backend, reconcile the existing session, use the approved maintenance procedure if required, and preserve device identity and protected records. Actual result: pending for every case.
