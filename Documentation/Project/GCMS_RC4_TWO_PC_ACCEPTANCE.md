# GCMS 1.0.2-rc4: two-PC acceptance procedure

**Package:** `Release\GCMS-1.0.2-rc4`.
**Client version:** 1.0.2.4 (the fourth part is the build revision). rc4 upgrades rc1, rc2 (1.0.2.0) and rc3 (1.0.2.3); an older candidate is refused as a downgrade.

**PC1** is the Admin Server and development PC; the hostname in this document is `ROOPESH`. **PC2** is the gaming PC.

**Status:** none of these steps has been executed. Record date, tester, result (PASS/FAIL) and evidence (screenshot, log line, exported file) for every step. A step without evidence counts as not run.

> **Before you start (administrator actions on PC1)**
>
> These were found by `Test-GCMSConfiguration.ps1` and need your approval:
>
> 1. **Network category.** The Wi-Fi network is *Public*. If this is the cafe LAN, run elevated: `Set-NetConnectionProfile -InterfaceAlias 'Wi-Fi' -NetworkCategory Private`
> 2. **Firewall.** Add the LAN-scoped rule (it shows the plan, asks for YES, and prints its rollback command): `.\Configure-GCMS.ps1 -Mode Lan -ConfigureFirewall` (elevated).
>    - Then disable the old Windows-created `gamingcafe.api.exe` rules, which admit the Backend on all ports from any address. Use Windows Defender Firewall > Inbound Rules, after checking that the new rule works.
>    - The rule **GCMS HTTPS 5022** (Private, LocalSubnet) may stay.
> 3. **Hostname.** `ROOPESH` also resolves to the WSL adapter 172.25.48.1 on PC1. Choose one fix:
>    - (a) Router: DHCP reservation for PC1 plus a DNS entry `ROOPESH -> <PC1 Wi-Fi IP>`.
>    - (b) PC2 hosts file: add `<PC1 Wi-Fi IP> ROOPESH` to `C:\Windows\System32\drivers\etc\hosts`.
>    - (c) An IP endpoint: Certificate Manager > Change endpoint, then migrate PC2 (step C3).

## A. PC1: server

| # | Step | Expected |
|---|---|---|
| A1 | In the repository root, run `.\Configure-GCMS.ps1 -Mode Lan`, then `.\Test-GCMSConfiguration.ps1` | No FAIL. ACTION REQUIRED appears only for items you have deliberately postponed. |
| A2 | `.\Start-LanGCMS.ps1 -VerifyLogin (Get-Credential)` (an Admin account of the real database) | `[OK]` for the Backend, dashboard proxy, login and SignalR. Note the printed **PAIRING CODE** (currently `BD97-7E18-CC86-B2BE-6556`); it is also shown by the Certificate Manager (Certificate details) and by `Configure-GCMS.ps1 -Mode Lan`. |
| A3 | Admin > Settings: `billing.tax_percent` and `billing.tax_method` are set | Sessions can be priced (otherwise start returns PRICING_CONFIGURATION_INVALID). |
| A4 | Copy to a USB stick or share (called `<USB>` below): `Release\GCMS-1.0.2-rc4\Client\GamingCafe.ClientSetup.exe`, `Release\GCMS-1.0.2-rc4\Checksums\GamingCafe.ClientSetup.exe.sha256` and the folder `Release\GCMS-1.0.2-rc4\Client\Scripts` (Setup does not leave the scripts on PC2) | No certificate file is needed any more, and no private key is ever copied. |

## B. PC2: installation, repair and upgrade

| # | Step | Expected |
|---|---|---|
| B1 | Run `Get-FileHash .\GamingCafe.ClientSetup.exe -Algorithm SHA256` and compare it with the `.sha256` file | Equal. |
| B2 | From PC2: `Resolve-DnsName ROOPESH`, then `Test-NetConnection ROOPESH -Port 5022` | Resolves to PC1's Wi-Fi/Ethernet IP; TcpTestSucceeded True. |
| B3 | Run Setup as administrator. On the **first screen**, read System Prerequisites. | Windows version, edition, x64, administrator, disk space, runtime, pending restart, existing installation and rollback each show PASS or WARNING; Next is enabled only without FAIL. Record any WARNING (Home edition warns about kiosk limits). |
| B4 | **Fresh install.** Server `ROOPESH`, port 5022. Choose **1. Get certificate from server**, check the shown name and validity, type the **pairing code** from A2, choose **2. Trust server** (HTTPS is then tested automatically). Register, enter or generate the maintenance password (record it securely), Install. | The certificate is trusted only after the code matches. The health summary shows the service installed, running and Automatic; the server reachable; the certificate valid; the device registered. The setup log has no errors. |
| B5 | In Admin > Device Approval, approve the PC | The device turns Online within about 10 s. |
| B6 | Wait 10 minutes and watch Admin | Stays Online. The Agent log `%ProgramData%\GamingCafe\logs\agent-*.log` contains no "rejected heartbeat". |
| B7 | **Repair:** run the same Setup again | The plan says "Repair". Afterwards the same device ID is in Admin and still approved; the maintenance password still works. The install log contains `[OK] Installed Agent and Lock Screen files match the package (SHA-256).` |
| B8 | **Upgrade** (on a PC that has rc1, rc2 or rc3): run the rc4 Setup | The plan says "Upgrade: Client 1.0.2.0 (or 1.0.2.3) ... to 1.0.2.4". The identity, approval and configuration are kept, and the SHA-256 line is as in B7. |
| B9 | **Downgrade:** run the rc2 Setup on the rc3 PC | Refused (FAIL "newer ... installed"); nothing changes. |
| B10 | Run `& 'C:\Program Files\GamingCafe\Agent\GamingCafe.ClientAgent.exe' --help` and also `--version` | Help is printed, and 1.0.2.4. No second Agent starts (Task Manager shows one GamingCafe.ClientAgent). |

## C. Certificate trust and endpoint migration

| # | Step | Expected |
|---|---|---|
| C1 | In Setup, Get certificate from server, then type a wrong pairing code (change one character) and choose Trust server | Refused ("does not match the pairing code"); nothing is trusted and Install stays blocked. |
| C2 | Enter the server's IP address instead of `ROOPESH` and fetch: the certificate does not name that IP | Trust is refused ("SAN does not match") even with the right code. |
| C3 | **Endpoint migration** (only if you change host or port). On PC1: Certificate Manager > Change endpoint (it prints the new PAIRING CODE). On PC2, elevated: `<USB>\Client\Scripts\Set-AgentEndpoint.ps1 -ServerHost <new> -ServerPort <port> -FetchFromServer -PairingCode <code>` (or rerun Setup with the new values) | `ENDPOINT-MIGRATION: OK` / `[OK] This PC now uses ...`. The **same device ID** is online; no new approval is needed. |
| C4 | Failed migration: (a) a wrong `-PairingCode`; (b) the right code while the server is stopped | (a) Refused before anything changes. (b) "No HTTPS certificate could be read" or Agent exit code 5. In both cases the PC keeps its old endpoint and stays online. |
| C5 | Renewal: PC1 Certificate Manager > Renew (new PAIRING CODE), restart the Backend, then on PC2 run `Set-AgentEndpoint.ps1 -ServerHost ROOPESH -ServerPort 5022 -FetchFromServer -PairingCode <new code>` | PC2 reconnects with the same device ID. |
| C6 | Certificate lifecycle on a **disposable** Windows machine (never PC1): `Server\AcceptanceTests\Invoke-CertificateLifecycleAcceptance.ps1 -ServerDirectory <copied Server folder> -ConfirmDisposableTestMachine`, then `-Cleanup` | 8 PASS (generate, validate and key access, export, renew, roll back, change endpoint, import, failed change). Keep the JSON evidence. |

## D. Lock Screen, companion, maintenance and kiosk

| # | Step | Expected |
|---|---|---|
| D1 | Finish page: Launch Lock Screen and verify. Enter a wrong password, then the right one, then Close & Relock. | Wrong password: stays locked. Right password: unlocks. Relock works. `--check-recovery-verified` reports verified. |
| D2 | Activate protection | `--protection-state` reports `"healthy":true`. |
| D3 | Sign in as the customer account (a standard user) | The Lock Screen covers every monitor and the desktop is unreachable. |
| D4 | Kill `GamingCafe.LockScreen.exe` with an administrator's Task Manager | The Agent restarts it within seconds (companion supervision). |
| D5 | Optional kiosk, elevated: `<USB>\Client\Scripts\Apply-LockScreenHardening.ps1` and `<USB>\Client\Scripts\Apply-GamingPCPolicy.ps1 -GamingUserGroup Users` | As the customer: no Task Manager, no Win+L, no switch user, no sign out. |
| D6 | **Shell restrictions**, elevated: `<USB>\Client\Scripts\Set-GcmsCustomerShellRestrictions.ps1 -CustomerAccount <customer>`. Sign the customer out and in again. | From Start, the Run box or Explorer, `cmd`, `powershell`, `pwsh` and Windows Terminal do not start for the customer; an administrator is not affected. `-Status` says APPLIED. |
| D7 | Revert check: `Set-GcmsCustomerShellRestrictions.ps1 -CustomerAccount <customer> -Revert`, `Apply-LockScreenHardening.ps1 -Revert` and `Restore-GamingPCPolicy.ps1` | All restrictions are gone at the next sign-in; reapply afterwards. |
| D8 | Admin: Enter maintenance, then Exit maintenance | The device stays online. Entering is refused during an active session. |

## E. Sessions, timer and billing

| # | Step | Expected |
|---|---|---|
| E1 | Admin > Start Session, 60 min, cash. Double-click Start. | Exactly one session. PC2 unlocks within seconds, and the timer popup shows about 60:00. |
| E2 | After a few minutes, extend by +30 min | The timer grows immediately; Admin and PC2 show the same remaining time; one extension charge. |
| E3 | On PC2, request an extension in the timer popup | "Sent to the counter". The request appears in Admin (pending extension requests); approve or decline it and the PC shows the result. |
| E4 | Pause, then Resume, in Admin | PC2 locks while paused; the remaining time is unchanged after Resume. |
| E5 | End the session | PC2 locks. The invoice and payment are recorded once; the receipt is correct. |
| E6 | Start a short session and let it expire | PC2 re-locks at expiry, without Admin action. |
| E7 | Pull the network cable or turn off Wi-Fi during a session, then reconnect | The session continues to its deadline; on reconnect the state reconciles and the device is Online. |
| E8 | During a session: `Restart-Service GamingCafeClientAgent`, then restart Windows | After the service restart, the session is restored. After the Windows restart, the PC is locked at sign-in until the server confirms the session, then unlocks with the correct remaining time. |

## F. Remote commands (Admin > device actions)

Record the final state shown in Admin and on PC2 for each command:

| Command | Expected |
|---|---|
| LOCK / UNLOCK | Overlay appears or disappears; SUCCEEDED |
| GET_STATUS | Status refreshed; SUCCEEDED |
| PLAYER_MESSAGE | Message shown on PC2 |
| LAUNCH_GAME / CLOSE_APPROVED_APPLICATION | Only catalogue titles; started or closed |
| REFRESH_CONFIGURATION | SUCCEEDED |
| ENTER_MAINTENANCE / EXIT_MAINTENANCE | As in D8 |
| RESTART / SHUTDOWN | Refused during a session. Otherwise SCHEDULED, then SUCCEEDED after the PC reconnects. Not executed twice after reboot. |
| SLEEP / HIBERNATE | Only if GET_STATUS reports the capability |
| WAKE | UNKNOWN until PC2 reconnects (needs Wake-on-LAN enabled in the BIOS/NIC) |
| UPDATE_CLIENT | Refused during a session; HTTPS, SHA-256 and signer checks |

Session start, pause, resume, extend and end are **not** device commands. If sent as commands they are refused with "use the Sessions API".

## G. Sign-off

Production use requires every row of B to F to PASS with evidence. A signed package (Authenticode) is also required before commercial distribution.
