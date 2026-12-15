# GCMS Client Server Integration Audit

Audit date 10 December 2026

| Flow | Admin | Backend | Database | SignalR | Agent | IPC LockScreen | Contract | Status |
| --- | --- | --- | --- | --- | --- | --- | --- | --- |
| Register | Setup Agent | devices register | devices credentials | enrollment event | enrollment service | N A | device ID enrollment revision | Automated physical pending |
| Approve | Admin review | devices approvals | approved credential | enrollment notice | renew connect | N A | device ID certificate revision | Automated physical pending |
| Assign station | Layout UI | layouts stations | station relationship | dashboard event | status | N A | device station branch IDs | Automated physical pending |
| Lock | Command UI | commands dispatch | command lifecycle | ReceiveCommand | CommandExecutor | LOCK correlated IPC | command correlation observation | Automated physical pending |
| Unlock | Session command | commands or session sync | session command | event | executor sync | UNLOCK entitlement gate | session device revision | Automated physical pending |
| Start session | StartForm | sessions start | session invoice events | session event | SessionSync | entitlement overlay | session ID revision | Automated physical pending |
| Pause resume extend | Session controls | session actions | events pricing | session event | SessionSync | timer HUD | deadline revision | Automated physical pending |
| End expiry | Timer or Admin | end timer | invoice completion | session event | completion lock | completion request | session ordering | Automated physical pending |
| Transfer | Floor session | transfer | source destination | session event | SessionSync | state broadcast | source destination IDs | Ordering gap |
| Power | Command UI | dispatch | reservation | ReceiveCommand | CommandExecutor | usually none | command ID reservation | Automated physical pending |
| Maintenance | Device UI | maintenance lease | lease audit | event | maintenance | enter exit IPC | lease ID expiry | Automated physical pending |
## Material risks

1. Same-session authoritative ordering remains open. 2. A pipe connection is not proof of a visible secured desktop. 3. Full registration, session and command flows require a disposable installed Agent. 4. Heartbeat and dispatch are not execution proof.
