# Multi-PC acceptance test report

**BLOCKED.** The workspace had one Windows host and no separate authorized test VMs or PCs, deployed enterprise CA, or accessible disposable elevated workstations. Local trusted HTTPS/WSS and API protocol checks are recorded in the readiness report. They do not establish multi-host acceptance.

| Acceptance case | Status |
| --- | --- |
| Independent trust and hostname validation on PC-01, PC-02 and PC-03 | BLOCKED |
| Installed Agent and Lock Screen, unique identities, approvals and simultaneous heartbeats | BLOCKED |
| Single-device disconnect, hub reconnect, token expiry, restart, duplicate connections and correct device targeting | BLOCKED |
| Session 0 to console IPC, lock/unlock, timers and extension approval | BLOCKED |
| Billing assignment, unattended server startup, device restart, install/uninstall and upgrade | BLOCKED |

## Run on the deployment lab

1. Stage the release on the admin PC and three separately provisioned Windows stations. Use a disposable database, DNS, approved CA-issued certificate, and the [LAN deployment guide](LANDeploymentGuide.md). Capture the server DNS, cert fingerprint, IP and build ID.
2. At each station run `Resolve-DnsName $ServerName`, `Test-NetConnection $ServerName -Port 5022` and `Invoke-RestMethod "https://${ServerName}:5022/api/health"`. Confirm `Test-NetConnection $ServerName -Port 5432` fails from the station. Run the connectivity diagnostic and record the result.
3. Follow the [Client Agent installation guide](ClientAgentInstallationGuide.md). Verify services using `Get-Service GamingCafeClientAgent`. Approve each independently after comparing its local device code and certificate fingerprint. Record three distinct backend IDs. Reboot one station and verify its identity remains stable.
4. Sign in to the dashboard and confirm WSS and all three heartbeats. Disconnect PC-01's test adapter, verify it goes offline while the other two remain online, then reconnect it. Repeat after a server restart, with an expired token, and during a bounded lab firewall interruption. Check startup/reconnect timestamps and server logs without capturing bearer tokens.
5. Start one session from the dashboard for PC-02. Identify the Agent and Lock Screen sessions using `Get-Process GamingCafe.ClientAgent,GamingCafe.LockScreen | Select-Object Name,Id,SessionId`. At PC-02 verify timer and lock state, request and approve an extension, then end and verify billing. Confirm PC-01 and PC-03 are unaffected. Repeat with expiry and a backend restart mid-session.
6. Verify that a connection from a different logged-in standard account does not receive pipe state. Sign the gaming user out, sign back in and terminate only the lab Lock Screen process to verify recovery. Verify the approved companion is in the interactive session after restart.
7. Run install, restart, uninstall and reinstall on snapshots. Test in-place upgrade and the supervised device key cutover on a legacy snapshot. Reconcile both old and replacement IDs and financial records against the isolated database.
