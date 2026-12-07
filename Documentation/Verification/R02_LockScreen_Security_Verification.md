# R02 LockScreen security verification

Source inspection: the IPC server restricts pipe access and validates the installed companion in the active console session; the client checks the production pipe owner. Message reads are bounded. Administrative lock state uses DPAPI machine protection and unlock checks live entitlement. Maintenance access has a protected audit outbox.

Automated tests cover existing IPC, administrative lock persistence and maintenance cases. The new observation test verifies an unavailable companion is reported as `UNKNOWN`. The available IPC acknowledgement means the companion processed a UI request, not independently verified physical lock or unlock.

Physical verification has not been performed. Unauthorized peer injection, multi-user session switching, watchdog crash loops, tampering, fullscreen coverage, emergency recovery with a failed service, and offline auditing require controlled Windows tests. No security control was disabled. K03 must review any future observation and acknowledgement protocol; no review is claimed.

Later verification: LockScreen `UNLOCK` and `RESUME` now require a non-empty session ID, positive remaining entitlement, and an ACTIVE snapshot. Missing and malformed payloads are rejected by automated tests. On heartbeat timeout the backend changes an old observed kiosk state to `UNKNOWN` and publishes the change; the real device lifecycle integration test checks the Admin API result. Neither an IPC acknowledgement nor a responsive dispatcher establishes physical enforcement.

Emergency credential verification now has isolated tests for correct and incorrect synthetic secrets, minimum length and corrupt DPAPI data. Existing tests cover expired UI leases, disconnect relock and idempotent backend audit ingestion. This is not full evidence for replay prevention, local credential provisioning, service failure or physical emergency access.
