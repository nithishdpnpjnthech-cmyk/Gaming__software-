# GCMS Remote Command Verification

Audit date 10 December 2026

| Command | Admin button | API | Executor | Truthful result | Automated | Physical | Finding |
| --- | --- | --- | --- | --- | --- | --- | --- |
| LOCK | Yes | devices commands dispatch | Agent then IPC LOCK | Observed LOCKED only; else UNKNOWN or FAILED | Automated | No | Responsive overlay required |
| UNLOCK | Yes | devices commands dispatch | Agent then IPC UNLOCK | Observed UNLOCKED only with entitlement and admin lock | Automated | No | Responsive overlay required |
| GET STATUS | Yes | devices commands dispatch | Agent IPC UI PING | Companion observation or UNKNOWN | Automated | No | No physical observation proof |
| PLAYER MESSAGE | Yes | devices commands dispatch | Agent IPC PLAYER MESSAGE | Success only after companion accepts | Automated | No | Display unobserved |
| RESTART | Yes | devices commands dispatch | shutdown.exe restart | Scheduled not physical success | Automated | No | Approved PC only |
| SHUTDOWN | Yes | devices commands dispatch | shutdown.exe shutdown | Scheduled not physical success | Automated | No | Approved PC only |
| SLEEP | Yes | devices commands dispatch | Windows suspend | Unknown when accepted | Automated | No | Power state unobserved |
| HIBERNATE | Yes | devices commands dispatch | Windows suspend | Unknown when accepted | Automated | No | Power state unobserved |
| WAKE | Yes | devices commands dispatch | Backend Wake on LAN | Packet transmission not wake success | Automated | No | Network proof needed |
| ENTER MAINTENANCE | Yes | devices commands dispatch | Agent IPC | Accepted transition only | Automated | No | Policy state needed |
| EXIT MAINTENANCE | Yes | devices commands dispatch | Agent IPC relock | Accepted exit only | Automated | No | Policy state needed |
| REFRESH CONFIGURATION | Yes | devices commands dispatch | Agent extension | Extension result | Automated | No | Installed service needed |
| LAUNCH GAME | Yes | devices commands dispatch | Agent IPC launch | Companion acceptance not gameplay proof | Automated | No | Game desktop needed |
| CLOSE APPROVED APPLICATION | Yes | devices commands dispatch | Agent extension | Extension result | Automated | No | Allowlist process needed |
| UPDATE CLIENT | Yes | devices commands dispatch | Signed updater | Verifier updater result | Automated | No | Signed package rollback needed |
| BULK DISPATCH | Yes | commands dispatch bulk | Per device dispatch | Each target still has separate lifecycle | Automated | No | Live 50 target acceptance |
## Lifecycle

Command rows can be created, pending, dispatched, scheduled, succeeded, failed, expired, rejected, unsupported or unknown. A database row or SignalR delivery is not execution success.

## Safety

No disruptive command was issued. Wake reachability, visible LockScreen, power completion, game launch and update rollback need a controlled PC2 protocol.
