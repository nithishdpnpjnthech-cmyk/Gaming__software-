# GCMS Known Bugs and Regressions

Audit date 10 December 2026

| ID | Previous observation | Current classification | Evidence and remaining proof |
| --- | --- | --- | --- |
| BUG 01 | Heartbeat but commands failed | Partially fixed | Durable lifecycle and automated command coverage exist; physical proof absent. |
| BUG 02 | LOCK failed | Automated verified | Correlated IPC and observed state semantics covered; physical proof absent. |
| BUG 03 | UNLOCK failed | Automated verified | Entitlement and correlated IPC tests pass; physical proof absent. |
| BUG 04 | No correlated IPC result | Automated verified | Timeout cleanup and correlated results are tested; UI responsiveness pending. |
| BUG 05 | LockScreen did not start after install | Partially fixed | Launcher and staging code exist; installed PC proof pending. |
| BUG 06 | LockScreen disappeared after restart | Partially fixed | Watchdog launcher source and tests exist; reboot proof pending. |
| BUG 07 | Kiosk unreliable | Still present | Invalid enforcement state fail closed recovery remains open P0 risk. |
| BUG 08 | Session start after re-enroll failed | Automated verified | Enrollment revision and station restoration source tests exist. |
| BUG 09 | Approved device had no station | Automated verified | Station and layout APIs source tests exist. |
| BUG 10 | Stale reservation blocked session | Partially fixed | Reconciliation code exists; full isolated and physical proof incomplete. |
| BUG 11 | Approval dialogs failed | Automated verified | Handlers conflict handling exists; authenticated browser acceptance pending. |
| BUG 12 | Re-enrollment incomplete | Automated verified | Authorize re-enrollment and identity protection exist; installed flow pending. |
| BUG 13 | Admin controls failed | Partially fixed | 272 tests and handlers exist; all mutation paths not browser accepted. |
| BUG 14 | Acknowledgements inconsistent | Partially fixed | Truthful UNKNOWN is implemented; same-session ordering open. |
| BUG 15 | Admin called dispatch success | Fixed in source | UI and lifecycle separate dispatch from observed execution. |
| BUG 16 | Gaming client UI unverified | Unverified | No interactive gaming desktop available. |
| BUG 17 | Installer claimed protection without proof | Partially fixed | Health staging markers exist; interactive protection pending. |
| BUG 18 | Recovery unreliable | Partially fixed | Watchdog recovery tests pass; physical restart outage pending. |
| BUG 19 | Membership benefits 404 | Partially fixed | Current wallet membership controllers exist; full customer workflow pending. |
| BUG 20 | Pending migrations blocked Backend | Runtime verified | 24 migrations and Ready health verified. |
## Additional findings

| ID | Priority | Finding | Status | Action |
| --- | --- | --- | --- | --- |
| AF01 | P0 | Invalid kiosk enforcement state is not proven fail closed with safe recovery. | Open | Design implement physically test. |
| AF02 | P1 | Same-session events lack authoritative durable ordering. | Open | Coordinate contract before behavior change. |
| AF03 | P1 | Release contains only gitkeep. | Blocked | Build clean current signed release. |
| AF04 | P1 | Two TLS tests require elevated certificate store. | Blocked | Run elevated controlled acceptance. |
| AF05 | P2 | Five React hook dependency warnings. | Open | Review closure and refresh behavior. |
| AF06 | P2 | Overview says live games booking unavailable although current module API routes exist. | Partial | Reconcile live adapter and approved scope. |
