# GCMS Next Development Tasks

Audit date 10 December 2026

| Order | Task | Why now | Scope | Done when |
| --- | --- | --- | --- | --- |
| 1 | Kiosk fail closed recovery design | Highest unaddressed security risk | Maintenance access policy recovery tests | Invalid state cannot silently disable protection and admins recover safely |
| 2 | Physical IPC observed overlay acceptance | Lock unlock truth not physically established | One disposable PC2 Agent LockScreen logs | History observed state and visible overlay agree |
| 3 | Same-session ordering contract | Integrity gap | Shared DTO Backend Agent compatibility tests | Replay cannot regress session state |
| 4 | Current release build signing gate | No deployable current artifact | Clean worktree release manifest checksum signing | Package contains current components and passes preflight |
| 5 | Two PC LAN lifecycle acceptance | Proves integration not source presence | PC1 PC2 TLS enrollment station session controlled commands | Signed checklist and recovery evidence |
## Deferred

Commercial financial rules, loyalty, reports, inventory, customer portal, WhatsApp UPI and multi-branch acceptance remain deferred until core Agent control is stable.
