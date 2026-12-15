# GCMS physical and end-to-end acceptance checklist

Use only an authorized disposable Client PC or supported Windows test VM. Never record a pass from source inspection, an automated test, or packet dispatch alone.

For every executed row, append: environment/Windows edition, Backend and Client version, test date/time, expected result, actual result, PASS/FAIL, command ID or session ID, sanitized logs, screenshots where relevant, related bug, and repair/retest reference.

| ID | Acceptance test | Minimum observed result | Status | Evidence / blocker |
| --- | --- | --- | --- | --- |
| QA01 | Fresh Client installation | Setup completes with current Agent, LockScreen, Gaming Client, Recovery Center and public trust material only. | PENDING | |
| QA02 | Trusted HTTPS connection | Certificate chain, SAN, expiry and hostname/IP validation succeed. | PENDING | |
| QA03 | Agent registration | Agent enrolls with its preserved device identity. | PENDING | |
| QA04 | Approval and rejection | Both outcomes appear correctly on the interactive Client and Admin. | PENDING | |
| QA05 | Station assignment | Approved device binds to one valid station with no overwrite. | PENDING | |
| QA06 | Automatic LockScreen startup | Interactive-session LockScreen appears after approved install. | PENDING | |
| QA07 | Agent connection and heartbeat | Backend shows current connected responsive Client. | PENDING | |
| QA08 | LOCK | Correlated observed LockScreen result and Backend command outcome agree. | PENDING | |
| QA09 | Authorized UNLOCK | Unlock occurs only for a valid entitlement; no extra time is created. | PENDING | |
| QA10 | Start Session | Session creates one entitlement/invoice path and Client unlocks. | PENDING | |
| QA11 | Pause Session | Time stops and the correct paused Client state is observed. | PENDING | |
| QA12 | Resume Session | Latest revision resumes once; stale pause cannot win. | PENDING | |
| QA13 | Extend Session | Server time/revision update reaches the Client without duplicate billing. | PENDING | |
| QA14 | End Session | Completion locks the Client; billing is finalized once. | PENDING | |
| QA15 | Session transfer | Source locks, destination receives current entitlement, and stale source state cannot return. | PENDING | |
| QA16 | Automatic expiry | Expiry locks the Client and does not duplicate financial finalization. | PENDING | |
| QA17 | Player Message | Correct interactive Client displays the message. | PENDING | |
| QA18 | Refresh Status | Admin shows a current observed Client state, not dispatch success. | PENDING | |
| QA19 | Refresh Configuration | Config refresh reaches the intended Client and reports outcome. | PENDING | |
| QA20 | Approved game launch | Only approved catalog entry launches; arbitrary execution is refused. | PENDING | |
| QA21 | Close approved application | Only an approved target closes; result is observed. | PENDING | |
| QA22 | Maintenance entry | Authorized lease enters maintenance without an abandoned reservation. | PENDING | |
| QA23 | Maintenance exit | Lease releases and normal protection/session eligibility returns. | PENDING | |
| QA24 | Restart | Authorized disruptive command protects paid sessions and reports truthful outcome. | PENDING | |
| QA25 | Shutdown | Authorized disruptive command protects paid sessions and reports truthful outcome. | PENDING | |
| QA26 | Sleep and Hibernate | Supported hardware behavior is observed; unsupported capability is reported as such. | PENDING | |
| QA27 | Wake-on-LAN | Packet send and actual machine wake are recorded separately. | PENDING | |
| QA28 | Windows restart and login | Device identity, enforcement and LockScreen recover after restart/login. | PENDING | |
| QA29 | Agent restart recovery | Service restart restores authoritative state without extra offline time. | PENDING | |
| QA30 | LockScreen crash recovery | Watchdog replaces unhealthy/crashed companion without duplicates. | PENDING | |
| QA31 | Network interruption/reconnect | Current server snapshot wins on reconnect; zero extra grace after restart. | PENDING | |
| QA32 | Backend restart recovery | Client stays protected until authoritative state is restored. | PENDING | |
| QA33 | Offline expiry | Expiry locks locally with no additional gaming entitlement. | PENDING | |
| QA34 | Device revocation | Revoked credentials cannot receive session access. | PENDING | |
| QA35 | Authorized re-enrollment | Identity/audit history are preserved through approved recovery. | PENDING | |
| QA36 | Previous station restoration | Valid prior station is restored only when it is still available. | PENDING | |
| QA37 | Session after re-enrollment | Start succeeds with valid station/device state. | PENDING | |
| QA38 | Multiple-monitor protection | Supported displays remain correctly protected without game/anti-cheat bypasses. | PENDING | |
| QA39 | Administrator recovery | Recovery Center auth, expiry, audit, and re-lock are all observed. | PENDING | |
| QA40 | Installer upgrade | Upgrade retains identity/config/protection and releases maintenance safely. | PENDING | |
| QA41 | Installer rollback | Interrupted/late failure restores a usable protected prior installation. | PENDING | |
| QA42 | Invoice/payment reconciliation | Admin totals, invoice, payment, receipt and cash records agree. | PENDING | |
| QA43 | Authenticated Admin workflows | Approved roles can act; restricted roles are denied on direct routes and actions. | PENDING | |
| QA44 | Ten-PC stability/concurrency | Ten supported Clients sustain concurrent sessions, commands and reconnects. | PENDING | |
| QA45 | Final security acceptance | Elevated certificate checks, update signatures, logs and authorization requirements pass. | PENDING | |
