# GCMS Core Agent Fix Queue

Scope: Windows Client Agent control stabilization only. No unrelated business-module work.

## Batch A — Agent connection and device lifecycle

| ID | Task | Status | Evidence / next action |
| --- | --- | --- | --- |
| AG01 | Verify installed Agent version and package compatibility | Pending physical evidence | Read-only PC-02 diagnostic required. |
| AG02 | Fix authenticated Backend connection | Existing connectivity observed | Preserve unless diagnostics show a defect. |
| AG03 | Fix SignalR command delivery | Pending | Trace dispatch through acknowledgement. |
| AG04 | Fix automatic reconnection | Pending | Inspect Agent retry and service recovery. |
| AG05 | Synchronize heartbeat and operational status | Pending | Compare observed Client state with Admin readiness. |
| AG06 | Fix device registration and approval | Pending | Verify with PC-02 identity and credential history. |
| AG07 | Fix rejection and revocation | Pending | Preserve station/history and protection. |
| AG08 | Fix authorized re-enrollment | Pending | Verify replacement credential and same backend device identity. |
| AG09 | Fix station assignment and restoration | In progress | Revocation clears the station link; restore recorded station only if still safely unassigned. Existing PC-02 needs authenticated Admin reconciliation after Backend is available. |
| AG10 | Fix stale maintenance and power reservations | In progress | Session creation calls `ExpireDeviceReservationsAsync` inside the device transaction, then checks only unexpired power reservations and scheduled leases. Existing focused tests cover expired/cleared lease recovery; PC-02 state still needs read-only runtime evidence before closure. |

## Batch B — LockScreen and kiosk

| ID | Task | Status |
| --- | --- | --- |
| LS01 | LockScreen automatic startup after installation | In progress — repaired in source | Provisioning a protected recovery credential now writes a setup-companion marker, which the Agent watchdog uses to launch the interactive companion. Physical installation remains unverified. |
| LS02 | LockScreen startup after Windows restart | In progress — repaired in source | The setup-companion marker survives service/Windows restart until either verified enforcement is enabled or staging is deliberately cleared. Physical reboot remains unverified. |
| LS03 | Secure Agent-to-LockScreen IPC | Pending |
| LS04 | LockScreen crash recovery | Pending |
| LS05 | Initial protection enforcement | Pending |
| LS06 | Actual Windows kiosk protection | Pending |
| LS07 | Multiple-monitor protection | Pending |

## Batch C — Session controls

SS01–SS09 pending. Start with station assignment and stale reservation evidence; do not bypass station or authorization checks.

## Batch D — Remote commands

RC01–RC17 pending. Prioritize LOCK and UNLOCK observed-state acknowledgements after IPC and interactive-session startup are verified.

## Batch E — Client interface

UI01–UI04 pending.

## Batch F — Installer and release

IN01–IN04 and QA01 pending. No Client rebuild until the integrated fixes require it.
