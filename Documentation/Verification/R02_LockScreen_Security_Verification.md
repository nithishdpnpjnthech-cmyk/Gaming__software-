# R02 LockScreen security verification

Source inspection: the IPC server restricts pipe access and validates the installed companion in the active console session; the client checks the production pipe owner. Message reads are bounded. Administrative lock state uses DPAPI machine protection and unlock checks live entitlement. Maintenance access has a protected audit outbox.

Automated tests cover existing IPC, administrative lock persistence and maintenance cases. The new observation test verifies an unavailable companion is reported as `UNKNOWN`. The available IPC acknowledgement means the companion processed a UI request, not independently verified physical lock or unlock.

Physical verification has not been performed. Unauthorized peer injection, multi-user session switching, watchdog crash loops, tampering, fullscreen coverage, emergency recovery with a failed service, and offline auditing require controlled Windows tests. No security control was disabled. K03 must review any future observation and acknowledgement protocol; no review is claimed.
