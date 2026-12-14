# R02 two-PC acceptance checklist — all pending

Use a controlled maintenance window and test account. Record timestamp, device/session/command IDs, Agent and LockScreen logs, backend audit/command/session records, and Admin screenshots for each case. Do not run disruptive tests without explicit approval. Recovery: stop the test, follow the approved local maintenance recovery procedure, preserve identity and configuration, and restore known-good client binaries if needed.

| ID | Preconditions / Admin action | Expected Agent and LockScreen | Expected backend / Admin and evidence | Result |
|---|---|---|---|---|
| R02-P01 | Approved idle PC; start paid session | Correct session and time; authorized unlock | One session and invoice; matching remaining time | Pending |
| R02-P02 | Active session; pause, wait, resume, extend | Locked while paused; no decrement; authorized resume and extension | Correct transitions and billing; no duplicate payments | Pending |
| R02-P03 | Active session; end / allow expiry with fullscreen game | Lock remains visible; no automatic unlock | Terminal session and matching Admin state | Pending |
| R02-P04 | Active session; apply administrative lock, wait for timer updates | Lock persists; unauthorized unlock rejected | Accurate command acknowledgement and observation | Pending |
| R02-P05 | Active and paused sessions separately; restart Agent and LockScreen | Correct identity and session recovered; no new entitlement | No duplicate sessions/commands; time preserved | Pending |
| R02-P06 | Active session; disconnect LAN, then reconnect before and after expiry | Follow approved offline policy; no extra time | Same session reconciled; logs show outage and recovery | Pending, policy required |
| R02-P07 | Approved maintenance window; restart backend / simulate database outage | No unsafe unlock; recovery per approved policy | Correct state after recovery; no duplicate billing | Pending |
| R02-P08 | Approved maintenance window; reboot Windows and switch users | Only authorized interactive console companion; correct lock | Same device and enrollment; observation truthful | Pending |
| R02-P09 | Approved local recovery; server unavailable | Authorized, expiring maintenance; relock after expiry | Protected audit reconciles on reconnect | Pending |
| R02-P10 | Approved maintenance window; send command with disconnected or failed companion | No false confirmed success; stale retry cannot reverse latest state | Failure or unknown visible in Admin and logs | Pending |
