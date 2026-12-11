# Admin LAN TLS verification

**Status: PARTIALLY VERIFIED.** Project Head review and physical Admin/Agent acceptance are pending.

## Findings on PJN2026017

The active WiFi interface has IPv4 address `192.168.1.16`. Hostname lookup on this PC also returned local VMware addresses `192.168.57.1` and `192.168.248.1`. Confirm resolution from the Agent network, where only the reachable WiFi or office LAN address should be advertised. The old `192.168.29.56` address is unsuitable for the current subnet.

The source HTTPS launch profile binds localhost on 7071 and includes a separate HTTP endpoint. The existing ignored `.env` specifies HTTP on localhost:5022. ASP.NET Core does not automatically load this dotenv file. Both settings explain why a source launch can differ from the intended LAN HTTPS endpoint.

The Windows Personal store contains `CN=PJN2026017`, thumbprint `55385C595A5E3DB46415BD6299075B2C87619D48`, expiring February 24, 2027. It matches the advertised DNS name and has an associated private key. A signing probe failed under the current sandbox process identity, and certificate inspection reported an untrusted chain. The intended deployment account still needs a key-access check. No secret values were printed. Existing uncommitted work was preserved.

## Development startup and trust

Use PowerShell 7.5 or later for certificate provisioning. Inspect under the account intended to run the backend.

~~~powershell
pwsh -NoProfile -File .\Scripts\Deployment\Scripts\Set-LanTlsCertificate.ps1 -Mode Inspect
~~~

If the certificate is suitable and the backend account can use its private key, export the public certificate from an elevated console. Use the Certificates MMC snap-in for Local Computer, Personal, Manage Private Keys to grant Read only to the chosen backend process account. If a usable certificate is absent, an administrator may add `-CreateDevelopmentCertificate` to authorize a short-lived certificate with a non-exportable key. `-Elevate` requests normal UAC elevation. Omit `-IncludeIpSan` for hostname-based access across networks.

~~~powershell
.\Scripts\Deployment\Scripts\Set-LanTlsCertificate.ps1 -Mode Provision -ServerName PJN2026017 -PublicCertificate .\PJN2026017.cer
~~~

For a self-signed development certificate, transfer the public CER and independently confirm the SHA-256 fingerprint before granting trust. Run this separately on the Admin PC and each authorized Agent PC where trust is needed. For managed CA certificates, use the approved CA distribution process instead.

~~~powershell
$VerifiedFingerprint = Read-Host 'Verified SHA-256 certificate fingerprint'
.\Scripts\Deployment\Scripts\Set-LanTlsCertificate.ps1 -Mode Trust -ServerName PJN2026017 `
    -PublicCertificate .\PJN2026017.cer -ExpectedSha256 $VerifiedFingerprint -ApproveMachineTrust
~~~

After trust and private-key access are verified, start the backend in the foreground from the repository root. Enter the Windows certificate thumbprint printed by Inspect or Provision. The launcher imports only the database and JWT keys from the optional dotenv file into the child process, uses Development, and skips launch profiles. User Secrets or already exported environment values work when the file argument is omitted. Keep the file out of version control and grant access only to the operator or service account.

~~~powershell
$Thumbprint = Read-Host 'Verified Windows certificate thumbprint'
.\Scripts\Deployment\Scripts\Start-DevelopmentLanServer.ps1 -Thumbprint $Thumbprint -ServerName PJN2026017 `
    -EnvironmentFile .\Backend\.env
Invoke-RestMethod 'https://PJN2026017:5022/api/health'
~~~

Run the health command in a second shell. Expect `Healthy` and `databaseConnected: true`. For a specific local listener pass `-ListenAddress 192.168.1.16`. The default IPv4 wildcard follows IP changes; enforce reachability through the scoped firewall rule. The bind IP and client certificate name are separate settings. An IP URL requires an IP SAN. For packaged hosting set `LanTls__Enabled=true`, `LanTls__Host`, `LanTls__ListenAddress`, `LanTls__Port`, `LanTls__StoreLocation`, and `LanTls__Thumbprint` in the service environment. Remove an existing `Kestrel:Endpoints` section before switching to `LanTls`. An optional `LanTls__Subject` checks the full subject. Existing Kestrel endpoint configurations remain supported.

## Firewall and Agent

When authorized by the firewall owner, apply from an elevated console with the exact executable actually serving HTTPS. A source run using the DLL is hosted by `dotnet.exe`; prefer the published `GamingCafe.Api.exe` for a narrowly scoped program rule. Start with `-WhatIf` to preview the change. Review old rules for the same port with the network owner.

~~~powershell
.\Scripts\Deployment\Firewall\Configure-Firewall.ps1 -Port 5022 -ServerBinaryPath $ServerExe `
    -InterfaceAlias 'WiFi' -RemoteAddress '192.168.1.0/24' -ApproveFirewallChange -WhatIf
~~~

Use the same command without `-WhatIf` once approved. The managed rule is local, inbound TCP, and restricted to the selected interface, CIDRs, and Private/Domain profiles. Agents open outbound HTTPS/WSS connections. Leave Windows Firewall enabled.

On the Agent, after provisioning trust and approving a service restart, run:

~~~powershell
.\Scripts\Set-AgentEndpoint.ps1 -ServerHost PJN2026017 -ServerPort 5022 -RestartAgentService
Resolve-DnsName PJN2026017
Test-NetConnection PJN2026017 -Port 5022
Invoke-RestMethod 'https://PJN2026017:5022/api/health'
.\Firewall\Test-Connectivity.ps1 -ServerHost PJN2026017 -Port 5022
~~~

The endpoint script changes only host, port and HTTPS in `C:\ProgramData\GamingCafe\agent_config.json`, then verifies a requested service restart. The Wizard checks DNS, TCP, certificate-validated HTTPS health, and the protected SignalR route. The approved Agent makes the authenticated connection at `wss://PJN2026017:5022/hubs/agent`.

Use DHCP reservation and LAN DNS where available. Update the DNS record to the current reachable LAN address after a move. In a disposable test VM an administrator can explicitly add `192.168.1.16 PJN2026017` to `%SystemRoot%\System32\drivers\etc\hosts` and remove the entry after testing. Run the DNS and HTTPS checks again after any change.

## Change inventory and security

| Path | Change |
|---|---|
| `Backend/Hosting/LanTls.cs` | Validate environment, selected store certificate, dates, Server Authentication EKU, SAN, signing access and chain before configuring the pin-selected listener. Production uses online revocation checking. |
| `Backend/GamingCafe.Api.csproj`, `Backend/Tests/BackendTests/LanTlsTests.cs` | Add direct certificate validation regression cases using ephemeral keys and no trust-store changes. |
| `Backend/Program.cs` | Check database and JWT configuration, preserve Production HTTPS requirements, configure LAN HTTPS, and report bind failures. |
| `Backend/BackgroundServices/ServerStartup.cs` | Wait for successful host startup before workers access scoped services. |
| `Backend/BackgroundServices/SessionTimerBackgroundService.cs`, `DeviceTimeoutBackgroundService.cs` | Use async scopes and cancellation-aware startup. Timer cadence and session calculations remain unchanged. |
| `Client/Setup/ViewModels/MainViewModel.cs` | Diagnose DNS, TCP, TLS, health and SignalR route failures. Preserve unrelated settings when saving. |
| `Client/Agent/Configuration/AgentConfig.cs` | Round trip unrecognized settings when the Agent saves its registration configuration. |
| `Scripts/Deployment/Scripts/Set-LanTlsCertificate.ps1` | Inspect and reuse certificates, gate generation and machine trust, validate the supplied fingerprint, and export public material. |
| `Scripts/Deployment/Scripts/Start-DevelopmentLanServer.ps1`, `Set-AgentEndpoint.ps1` | Launch the source backend and update a station endpoint without embedding an IP in source. |
| `Scripts/Deployment/Scripts/Install-Server.ps1`, `Start-Server.ps1`, `Scripts/Deployment/Firewall/Configure-Firewall.ps1` | Make local firewall changes explicit and scoped. Report early packaged-server exits. |
| `Documentation/Production/LANDeploymentGuide.md`, `AdminLanTlsVerification.md` | Deployment and verification instructions. |

For production, use a managed CA and organization-controlled DNS name, private keys with narrowly scoped service-account access, and a documented renewal and revocation process. Keep separate server TLS and Agent identity credentials. Rotate the configured thumbprint after obtaining a new approved server certificate and validate the served chain before rollout. Production database TLS still requires `VerifyFull`. [Microsoft Kestrel endpoint configuration](https://learn.microsoft.com/aspnet/core/fundamentals/servers/kestrel/endpoints?view=aspnetcore-10.0).

## Test evidence and remaining acceptance

The .NET Release build and 59 automated tests passed against a disposable PostgreSQL database. Five new certificate cases cover expiration, SAN mismatch, missing private key, wrong usage and untrusted chains. Existing integration tests covered PostgreSQL health, authenticated SignalR over the in-process test transport, registration, approval, session and maintenance behavior. NuGet restore completed from available packages; vulnerability metadata was unavailable. PowerShell parsing and `git diff --check` passed. Certificate inspection selected WiFi. Non-elevated provisioning rejected execution with an actionable elevation message. Starting against the installed Admin certificate under the sandbox account stopped before background workers ran, with the key-access diagnostic. Isolated process checks also rejected an absent certificate and missing database configuration. An occupied loopback port 5022 produced the bind diagnostic and exited without starting hosted workers or logging a disposal exception. The sandbox could not persist a temporary CurrentUser private key, so trusted HTTPS startup and the real WSS handshake on port 5022 remain pending.

Use an isolated VMware network and a Windows Agent snapshot for interactive acceptance. First verify the approved certificate chain, launch HTTPS on port 5022, confirm Agent registration and approval, and observe authenticated WSS and heartbeats. Test rejection with an isolated untrusted server certificate and a known SAN mismatch. Change the Admin's DHCP address, update DNS, and verify the same Agent identity reconnects without re-enrollment. Verify service restart and offline maintenance unlock and re-lock with the adapter disconnected. Confirm the authorized LAN can connect and an unapproved network cannot. Repeat on physical Admin/Agent PCs with the approved certificate and managed firewall policy. A successful unattended service launch, trust import and rollback, cross-network operation, and physical firewall behavior require those machines and the authorized operator.

## Follow-up live acceptance checkpoint — December 1, 2026

The follow-up changed only this report. Existing source changes and the Git working tree were preserved. Machine-wide certificate trust, key ACLs, firewall rules, hosts files, services, VM state, and live data were left unchanged.

### Observed on the Admin PC

- **Account and privileges.** The shell ran as `PJN2026017\CodexSandboxOffline`. The Administrator role check returned `False`. The previous machine-store import denial is consistent with a non-elevated account. This check cannot establish whether Group Policy or the machine-store ACL would also deny an approved elevated operation.
- **Network.** WiFi currently has `192.168.1.16`. Local hostname lookup returned `192.168.1.16`, `192.168.57.1`, and `192.168.248.1`. The latter two are VMware adapter addresses. Port 5022 had no listener in the local TCP inventory. An ordinary HTTPS request timed out. Forcing the configured hostname to the verified WiFi address and to loopback separately also failed to connect. There was no HTTP response body or status and no successful TLS negotiation.
- **Certificate and key.** The public file at `C:\GamingCafe\Certificates\PJN2026017.cer` matched the Personal-store Windows thumbprint `55385C595A5E3DB46415BD6299075B2C87619D48`. Its SHA-256 fingerprint was `6CB0EC865F76042148255828879A6309D9D686557351D36C9DE3C0868828E20B`. It contains no private key. The certificate is self-issued, passed the inspection filter for Server Authentication and hostname SAN, and is valid from November 26, 2026 to February 24, 2027. The inspection reported `Trusted=False` and `PrivateKeyUsable=False`. The provider is Microsoft Software Key Storage Provider. The key container ACL and signing under the intended backend account remain unverified. Identify the account and use **Manage Private Keys** on the exact certificate rather than changing permissions on the provider’s key directory.
- **Backend and frontend.** Both database and JWT keys exist in the local dotenv file. Their values were neither displayed nor used to access the operational database. PostgreSQL's Windows service is running. The dashboard source defaults to its serving origin and derives the hub URL from the same base. The optional Vite API base can override it. The production frontend requires HTTPS and backend CORS uses configured origins. Browser login, deployed CORS, role checks and live updates against the intended Admin endpoint remain pending.
- **Firewall.** Domain, Private and Public profiles were all enabled. The local rule `GamingCafe Backend Port 5022` is enabled for all profiles, any address and any interface. Two enabled local rules named `GamingCafe Backend TCP 5022` allow Private/LocalSubnet traffic. Another RC1 rule targets an older published executable and uses Domain/Private and LocalSubnet. The new managed rule was absent. Authorized and unauthorized network reachability remain unverified.
- **VMware and Agent.** VMware Workstation is installed and reports zero running guests. Its inventory includes `Windows 11 x64 (3)`. VMware rejected the snapshot inventory command because a VM password is required. The Admin PC returned SCM error 1060 for `GamingCafeClientAgent`. The Agent service, configuration, identity, lock screen, restart and remote network conditions therefore need evidence from an authorized guest or separate station.

### Admin PC commands and evidence

Use an administrator console only after the machine owner authorizes the trust and key changes. Independently compare both fingerprint values above against the certificate recorded by the trusted operator before approving any import. Share only sanitized status output.

~~~powershell
Set-Location 'C:\Users\Personal\Desktop\Gaming__software-'
$cer = 'C:\GamingCafe\Certificates\PJN2026017.cer'
Get-PfxCertificate -FilePath $cer | Select-Object Subject, Issuer, Thumbprint, NotAfter, HasPrivateKey
Get-FileHash -LiteralPath $cer -Algorithm SHA256
$approvedHash = Read-Host 'Independently verified SHA-256 fingerprint'
pwsh -NoProfile -File .\Scripts\Deployment\Scripts\Set-LanTlsCertificate.ps1 -Mode Trust -ServerName PJN2026017 -PublicCertificate $cer -ExpectedSha256 $approvedHash -ApproveMachineTrust
pwsh -NoProfile -File .\Scripts\Deployment\Scripts\Set-LanTlsCertificate.ps1 -Mode Inspect
~~~

After any authorized minimum key ACL change, repeat **Inspect under the account that will actually run the backend**. Expect both `Trusted` and `PrivateKeyUsable` to be `True`. Confirm the configured database is the approved development database before starting a backend whose hosted workers can process session data. Start on loopback first. Before allowing a LAN bind, resolve the observed broad local rule with the firewall owner.

~~~powershell
$thumbprint = '55385C595A5E3DB46415BD6299075B2C87619D48'
$env:Kestrel__Endpoints__Https__Certificate__AllowInvalid = 'false'
.\Scripts\Deployment\Scripts\Start-DevelopmentLanServer.ps1 -ServerName PJN2026017 -Thumbprint $thumbprint -ListenAddress 127.0.0.1 -EnvironmentFile .\Backend\.env
~~~

In a second console, record the listener and the actual response.

~~~powershell
Resolve-DnsName PJN2026017 -Type A
netstat -ano -p TCP | Select-String ':5022\s'
curl.exe --noproxy '*' --resolve 'PJN2026017:5022:127.0.0.1' -sS -i --max-time 10 https://PJN2026017:5022/api/health
netsh advfirewall show allprofiles state
~~~

For the controlled firewall change, record each existing rule’s internal `Name`, owner, and enabled state first. Disable the legacy local rules only after approval, then preview and apply the replacement against the exact **published** executable rather than a generic host process.

~~~powershell
Get-NetFirewallRule -PolicyStore PersistentStore -DisplayName 'GamingCafe Backend Port 5022','GamingCafe Backend TCP 5022','GamingCafe-RC1 Server (TCP 5022)' |
    Select-Object Name, DisplayName, Enabled, Profile, PolicyStoreSourceType
$serverExe = Read-Host 'Exact published GamingCafe.Api.exe path'
.\Scripts\Deployment\Firewall\Configure-Firewall.ps1 -ServerBinaryPath $serverExe -Port 5022 -InterfaceAlias 'WiFi' -RemoteAddress '192.168.1.0/24' -Profile Private -ApproveFirewallChange -WhatIf
~~~

When approved, apply the checked command without `-WhatIf`. Confirm the effective policy, then start the exact executable covered by the approved rule on the intended interface. Test from the allowed guest network and a separate unauthorized test network. Check the dashboard in a browser served over the intended HTTPS origin. Use authorized test accounts for login and role checks. Record browser HTTPS status, authenticated WebSocket upgrade and live device updates. Keep authorization headers, query tokens, cookie values and request bodies out of evidence.

### Agent PC and VMware commands and evidence

Confirm the guest is disposable and unlock it through VMware Workstation. Use a snapshot before testing enrollment, lock screen behavior or interruption. On the guest run the following read-only checks first.

~~~powershell
(Get-CimInstance Win32_OperatingSystem).Caption
Get-Service GamingCafeClientAgent | Select-Object Name, Status, StartType
Get-CimInstance Win32_Service -Filter "Name='GamingCafeClientAgent'" | Select-Object Name, StartName, State, ProcessId
Resolve-DnsName PJN2026017 -Type A
Test-NetConnection PJN2026017 -Port 5022
Test-NetConnection 192.168.1.16 -Port 5022
curl.exe --noproxy '*' -sS -i --max-time 10 https://PJN2026017:5022/api/health
~~~

Retest the Admin IP before using the literal address for a TCP-only check. If guest DNS fails, use the authorized LAN DNS or the temporary hosts-file test described earlier. Preserve hostname validation. Transfer only the approved public CER. Run the same fingerprint check and explicit trust command on the guest after authorization. For an existing Agent, back up and preserve its configuration before updating the endpoint.

~~~powershell
$cfg = Join-Path $env:ProgramData 'GamingCafe\agent_config.json'
$backup = "$cfg.pre-lan-$((Get-Date).ToString('yyyyMMdd-HHmmss'))"
Copy-Item -LiteralPath $cfg -Destination $backup
Get-FileHash -LiteralPath $backup
pwsh -NoProfile -File .\Scripts\Set-AgentEndpoint.ps1 -ServerHost PJN2026017 -ServerPort 5022 -RestartAgentService
Get-Content -LiteralPath $cfg -Raw | ConvertFrom-Json | Select-Object ServerHost, ServerPort, UseHttps, HeartbeatIntervalSeconds
Get-Service GamingCafeClientAgent | Select-Object Status, StartType
~~~

Use the staged Client Suite and a new disposable device only for the enrollment workflow. Capture UTC timestamps for Pending, Approved, authenticated WSS, first and last heartbeat, OFFLINE and ONLINE after reconnect. Confirm the same device record after network and service restarts. Capture the exact test steps and sanitized evidence for lock, unlock, invalid password, expiry, manual re-lock, restart, reboot and audit sync. Repeat network failure, resolvable IP change and reboot tests in VMware before physical testing. Use approved physical test devices for Defender and anti-cheat compatibility. The development Admin launcher is manual.

### Rollback

- Restore the Agent configuration from the timestamped backup and restart the service in the authorized maintenance window. Keep the device identity, credential and maintenance files intact.
- Stop the test backend and restore its prior launch environment, endpoint and approved certificate selection. Changes made by the development launcher are process-scoped.
- If an approved test imported the certificate, remove only the matching LocalMachine Root entry on the machine where it was newly added. Retain its Personal-store entry and private key. Revert only any newly granted backend account key ACE using the recorded prior permissions.
- Remove only the new managed local firewall rule after approval and restore recorded previous local rule states with the firewall owner. Review the permissive legacy rule separately before restoring it. Remove any authorized test hosts entry. Revert the isolated guest snapshot when appropriate.

### Pending-task acceptance matrix

| ID | Task | Component | Expected result | Actual result and evidence | Status | Remaining blocker | Reviewer approval |
|---|---|---|---|---|---|---|---|
| A1 | Administrator permissions | Admin PC | Identify elevation and source of import failure | Administrator role false for sandbox account. Non-elevation confirmed. Elevated policy and ACLs untested | PARTIALLY VERIFIED | Authorized elevated session | Pending |
| A2 | Certificate trust | Admin PC | Approved chain and matching SAN | Public fingerprint, dates, EKU and SAN checked. Inspection returned untrusted | BLOCKED | Approval and elevated import | Pending |
| A3 | Private-key access | Admin PC | Intended account can sign with selected key | Microsoft Software Key Storage Provider. Sandbox signing probe failed | BLOCKED | Intended account, key ACL inspection and approved minimum access if needed | Pending |
| A4 | Secure backend startup | Admin PC | Trusted HTTPS listener on 5022 | Required dotenv keys present. No listener on 5022 | BLOCKED | A2, A3 and confirmed development database | Pending |
| A5 | Live HTTPS and PostgreSQL | Admin PC | Healthy HTTPS response with DB connected | HTTPS request timed out. Local PostgreSQL service running. Disposable database tests passed | BLOCKED | Successful live backend startup | Pending |
| A6 | Frontend | Admin PC | HTTPS API, JWT/RBAC, CORS and live updates | Same-origin default and configured CORS reviewed. Deployed browser untested | PARTIALLY VERIFIED | Live HTTPS and authorized browser sessions | Pending |
| A7 | Firewall | Admin PC | Approved LAN-only TCP 5022 | Firewall enabled. Broad local rule and duplicate Private exceptions observed | BLOCKED | Rule-change approval and authorized/unauthorized guest tests | Pending |
| B1 | Agent environment | Agent PC | Windows test guest with Client Suite | VMware reports no running guests. Inventory guest requires a password | BLOCKED | Owner unlocks and confirms disposable guest | Pending |
| B2 | Hostname resolution | Agent PC | Guest resolves reachable LAN IP | Local Admin lookup includes VMware adapter IPs. Guest lookup unavailable | BLOCKED | Accessible guest | Pending |
| B3 | Agent trust | Agent PC | Trust and TLS validation pass | Public CER verified on Admin. No guest store or TLS evidence | BLOCKED | Guest access and approved trust import | Pending |
| B4 | Agent configuration | Agent PC | Hostname/5022/HTTPS set and identity preserved | Script reviewed. Admin host has no Agent service | BLOCKED | Guest backup and approved config change | Pending |
| B5 | Service and WPF IPC | Agent PC | Automatic service startup, restart and secure IPC | SCM 1060 on Admin. No guest logs | BLOCKED | Installed guest and restart window | Pending |
| B6 | Enrollment and approval | Agent PC | New enrollment and approved reconnect without duplicates | Automated regression evidence only | PARTIALLY VERIFIED | Isolated guest and live Admin approval | Pending |
| B7 | Authenticated WSS | Agent PC | Real WebSocket transport with authenticated heartbeat | In-process authenticated SignalR evidence only. No live handshake | BLOCKED | Trusted Admin HTTPS and accessible Agent | Pending |
| B8 | Heartbeat monitoring | Integration | Timed ONLINE/OFFLINE/ONLINE sequence | In-process heartbeat evidence. No live timestamps | PARTIALLY VERIFIED | Registered live Agent and interruption window | Pending |
| B9 | Lock and maintenance | Agent PC | Lock, auth, timeouts, restart, billing and audit checks | Automated state and audit regression evidence. No interactive guest execution | PARTIALLY VERIFIED | VMware snapshot and console | Pending |
| C1 | Admin IP change | Integration | DNS updates and same Agent reconnects | Hostname configuration reviewed. No DHCP change exercised | PENDING | Initial live baseline and approved network change | Pending |
| C2 | Interruption | Integration | Secure reconnection after outages and DNS failure | No live interruption exercised | PENDING | Isolated network and live baseline | Pending |
| C3 | Reboot and restart | Integration | Identity and trust survive restart | No cross-machine reboot exercised | PENDING | Guest access and restart authorization | Pending |
| C4 | VMware acceptance | Integration | Complete disposable guest run | Guest is powered off and snapshot access requires VMware authorization | BLOCKED | Authorized operator and console | Pending |
| C5 | Physical acceptance | Integration | Physical Admin/Agent, Defender and anti-cheat compatibility | No physical Agent or compatibility test run | PENDING | VMware acceptance and approved physical test machines | Pending |
| D1 | Negative security | Integration | TLS, JWT, authorization, maintenance and IPC rejection | Automated TLS, revoked/unapproved credentials and unauthorized controls covered. Interactive maintenance and IPC pending | PARTIALLY VERIFIED | Controlled live tests and guest console | Pending |
| D2 | Regression | Integration | Restore, Release build/test and applicable frontend verification | Restore and Release build succeeded. 59 .NET tests, frontend build and diff check passed | VERIFIED | NuGet vulnerability metadata unavailable | Pending |
| E1 | Verification report | Integration | Separate actual evidence and pending checks | Updated report, rollback and evidence commands | VERIFIED | Live evidence to append as received | Pending |
| E2 | Status matrix | Integration | All task IDs, evidence, blockers and approvals tracked | This matrix | VERIFIED | Update after approved actions | Pending |
| E3 | Project Head review | Integration | Review and explicit approval | Review package ready locally. Approval outstanding | PENDING | Project Head review | Pending |

### Follow-up command results

- `dotnet restore` and `dotnet build -c Release` succeeded using isolated build outputs. NuGet vulnerability metadata was unavailable.
- `dotnet test -c Release` passed all 59 tests. Totals were 26 backend, 13 Agent, 12 security and 8 integration tests, with zero failures and skips. PostgreSQL integration used an isolated database on loopback port 55486. This did not exercise the live Admin database or a remote Agent.
- `npm.cmd run build` passed for both dashboard entry points. Vite reported an existing large-chunk warning. The frontend declares no test script.
- `git diff --check` passed. The report is the only file changed in this follow-up.

For a guest Agent log sample, the command below returns UTC timestamps and just the matched event labels. Pair it with the Admin dashboard status and observed WebSocket transport. A generic SignalR connected log can also occur on a fallback transport, so it cannot establish WSS by itself.

~~~powershell
Get-ChildItem (Join-Path $env:ProgramData 'GamingCafe\logs') -Filter 'agent-*.log' |
    Sort-Object LastWriteTime -Descending | Select-Object -First 1 |
    Select-String -Pattern '^(?<time>\d{4}-\d{2}-\d{2} \d{2}:\d{2}:\d{2} [+-]\d{2}:\d{2}).*?(?<event>SignalR connected to|SignalR reconnected|SignalR connection closed|Failed to send heartbeat)' |
    Select-Object -Last 20 | ForEach-Object {
        [pscustomobject]@{
            TimestampUtc = [DateTimeOffset]::Parse($_.Matches[0].Groups['time'].Value).UtcDateTime
            Event = $_.Matches[0].Groups['event'].Value
        }
    }
~~~

## Approved development execution checkpoint

Development trust, minimum key access, scoped firewall work and VMware testing were authorized. Final Project Head approval is still pending.

- The approved public CER still matches SHA-256 `6CB0EC865F76042148255828879A6309D9D686557351D36C9DE3C0868828E20B` and Windows thumbprint `55385C595A5E3DB46415BD6299075B2C87619D48`. The Personal-store certificate reports an associated private key. The LocalMachine Root entry is still absent.
- The existing provisioning script was invoked with its normal UAC elevation option. Windows could not start the elevated process. A direct `Start-Process -Verb RunAs` probe returned `0xc0000142`. Nothing was imported. The available process identity is `PJN2026017\CodexSandboxOffline`. No backend Windows service was found. Run the Development backend as the normal interactive Windows user and confirm that identity before granting a key ACL.
- `vmrun -T ws start ... gui` returned `A password is required for this operation`. VMware still reports zero running VMs. The owner must unlock and start **Windows 11 x64 (3)** through Workstation.
- Port 5022 still has no listener. The installed PostgreSQL Windows service is running. Approved Admin startup, live PostgreSQL health, WSS and Agent verification remain pending. No trust stores, key ACLs, firewall rules, services or VM configuration were changed.

### Exact Admin action when UAC and the console are available

In a **normal** PowerShell 7 window on PJN2026017, run `whoami` and keep that account for launching the backend. Separately open **PowerShell 7 → Run as administrator** and run:

~~~powershell
Set-Location 'C:\Users\Personal\Desktop\Gaming__software-'
$cer = 'C:\GamingCafe\Certificates\PJN2026017.cer'
$sha = '6CB0EC865F76042148255828879A6309D9D686557351D36C9DE3C0868828E20B'
$thumb = '55385C595A5E3DB46415BD6299075B2C87619D48'
$public = Get-PfxCertificate -FilePath $cer
if ((Get-FileHash -LiteralPath $cer -Algorithm SHA256).Hash -ne $sha -or
    $public.Thumbprint -ne $thumb -or $public.HasPrivateKey) { throw 'Certificate differs from the approved public certificate.' }
.\Scripts\Deployment\Scripts\Set-LanTlsCertificate.ps1 -Mode Trust -ServerName PJN2026017 -PublicCertificate $cer -ExpectedSha256 $sha -ApproveMachineTrust
~~~

In the normal window, run `.\Scripts\Deployment\Scripts\Set-LanTlsCertificate.ps1 -Mode Inspect` from the repository. If `PrivateKeyUsable` remains false, use **certlm.msc → Personal → Certificates → CN=PJN2026017 → All Tasks → Manage Private Keys** in the administrator session. Select the certificate by the thumbprint above. Record the prior ACL. Add the exact normal account returned by `whoami` with **Read** only. Repeat Inspect from that normal account and return the two result flags. For rollback, remove only the newly added account access and, if this operation added it, remove the exact certificate from `Cert:\LocalMachine\Root`. Leave the Personal-store certificate in place.

### Scoped firewall backup and rollback

Before applying a LAN bind, confirm the actual WiFi network is Private and authorized. Use the current subnet only if it remains `192.168.1.0/24`. The commands below capture the approved Gaming Café rules from the local persistent store. Keep the backup and exact rule IDs. Leave effective rules sourced from Group Policy to their administrator.

~~~powershell
Get-NetConnectionProfile -InterfaceAlias 'WiFi' | Select-Object InterfaceAlias,NetworkCategory
$legacy = 'GamingCafe Backend Port 5022','GamingCafe Backend TCP 5022','GamingCafe-RC1 Server (TCP 5022)'
$before = @(Get-NetFirewallRule -PolicyStore PersistentStore -DisplayName $legacy -ErrorAction SilentlyContinue)
$before | Select-Object Name,DisplayName,Enabled,Profile
$before | Get-NetFirewallPortFilter | Select-Object Protocol,LocalPort
$before | Get-NetFirewallAddressFilter | Select-Object LocalAddress,RemoteAddress
$before | Get-NetFirewallApplicationFilter | Select-Object Program
$backupDir = New-Item -ItemType Directory -Force '.local\firewall-backups'
$backup = Join-Path $backupDir.FullName "gamingcafe-5022-$((Get-Date).ToString('yyyyMMdd-HHmmss')).xml"
$before | Select-Object Name,DisplayName,Enabled,Profile | Export-Clixml -LiteralPath $backup
~~~

Verify all selected rules are the approved Gaming Café TCP 5022 rules. Use the actual backend executable path observed on a loopback launch and inspect the effective rule inventory before applying this change. Preview first.

~~~powershell
$serverExe = Read-Host 'Exact verified GamingCafe.Api.exe path'
.\Scripts\Deployment\Firewall\Configure-Firewall.ps1 -ServerBinaryPath $serverExe -Port 5022 -InterfaceAlias 'WiFi' -RemoteAddress '192.168.1.0/24' -Profile Private -ApproveFirewallChange -WhatIf
~~~

After review, rerun without `-WhatIf` and disable the individually verified local legacy rule IDs with `Disable-NetFirewallRule -PolicyStore PersistentStore -Name <verified-rule-id>`. Recheck effective policy before starting the backend on the LAN. Roll back only these changes using the stored file. If an existing managed rule is present before setup, retain its settings and review that rule separately before modifying it.

~~~powershell
Remove-NetFirewallRule -PolicyStore PersistentStore -Name 'GamingCafe-LanHttps-5022' -WhatIf
Import-Clixml -LiteralPath $backup | ForEach-Object {
    Set-NetFirewallRule -PolicyStore PersistentStore -Name $_.Name -Enabled ([string]$_.Enabled) -WhatIf
}
~~~

Review the rollback preview with the firewall owner before restoring a broad rule. Initial loopback and subsequent guest HTTPS commands are in the follow-up checkpoint above. A live HTTPS response and an observed authenticated WebSocket upgrade are required before declaring integration verified.

## Schema mismatch and migration checkpoint

User-reported evidence confirms the elevated Admin console imported the existing certificate, Kestrel listened on HTTPS port 5022, and PostgreSQL statements ran. The backend then repeatedly reported `42703: column d0.maintenance_expires_at_utc does not exist`. The latest local log confirms both the error and subsequent shutdown. Rechecking from this session showed no TCP 5022 listener. This checkpoint supersedes the previous certificate and VMware availability observations.

### Verified database configuration and schema

- The repository `.env` sets the launcher’s database to `gamingcafe_` on `127.0.0.1:5432`. A read-only query confirmed that database has no `public.device_status` or `public.maintenance_audit_events`. That schema cannot account for the reported missing-column error against `device_status`.
- Development User Secrets set the database to `gaming_cafe_db` on `localhost:5432`. The PostgreSQL connection confirmed `current_database() = gaming_cafe_db`, schema `public`, and PostgreSQL 17.11. This database has `device_status` but lacks its new maintenance column. Other local databases also have a pre-maintenance schema, and no backend session was connected when checked. Confirm the failed launch used User Secrets or otherwise explicitly targeted `gaming_cafe_db` before executing the migration.
- Compared the candidate database’s public relations, column types and nullability, declared constraints, and valid index definitions to the disposable reference schema built from the repository SQL. Every reference object absent from the candidate was in migration 06. Five additional catalog entries in the candidate were outside the missing-object set and are outside the requested migration.
- `DeviceTimeoutBackgroundService` materializes `Device.Status` in its EF query. EF selects the mapped `device_status.maintenance_expires_at_utc` column even though the timeout calculation does not use it. The hub also writes to the audit table on reconnect. Removing the EF mapping would mask the schema mismatch and break maintenance reporting.

| Missing object | Required definition |
|---|---|
| `public.device_status.maintenance_expires_at_utc` | Nullable `timestamp with time zone` |
| `public.maintenance_audit_events` | Audit table |
| `maintenance_audit_events.device_id` and `event_id` | `uuid NOT NULL` |
| `maintenance_audit_events.event_type` | `varchar(32) NOT NULL` |
| `maintenance_audit_events.occurred_at` | `timestamp with time zone NOT NULL` |
| `maintenance_audit_events.payload` | `jsonb NOT NULL` |
| `maintenance_audit_events_pkey` | Primary key on `(device_id, event_id)` and its backing unique B-tree index for audit deduplication |

Prepared a custom-format `pg_dump` backup of `gaming_cafe_db` in Git-ignored `.local/db-backups/gaming_cafe_db-pre-06-20261201-211710.dump`. The archive is 82,806 bytes and has SHA-256 `57B0DACF29341DB9361E6307931777E8A8DA25C3566ABFCEC73BA7825A700065`. The PostgreSQL archive manifest identified the target database and contained 174 TOC entries. `pg_restore -f NUL` read the complete archive successfully without connecting to a database. The backup contains database data and should stay local.

Migration `Scripts/Database/Scripts/06_maintenance_access.sql` has SHA-256 `307F27049ED11CC607518ACC992C5C8613D58367A1EBDB4152D2AB58CC4CEECF`. It is transactional. Its changes add only the nullable column and the audit table with its composite key. **No schema changes were applied.** After explicit target and migration approval, use the selected database, enforce `ON_ERROR_STOP`, verify the column, table and constraint in the catalog, then start against that same database. Avoid supplying the mismatched repository dotenv file when launching from User Secrets. Keep the backup. If migration execution fails before commit, PostgreSQL rolls back the transaction. After a successful commit, a rollback that removes the audit table or column could discard new maintenance records and requires separate review.

### Live acceptance status after the user’s manual actions

| Task | Status | Evidence and remaining check |
|---|---|---|
| A1 Administrator session | VERIFIED | Operator confirmed an elevated console and completed the approved import. The automation session remains restricted. |
| A2 Admin certificate trust | VERIFIED | Rechecked LocalMachine Root and `Trusted=True` for the matching certificate. |
| A3 Backend key access | PARTIALLY VERIFIED | Operator reported successful HTTPS startup. Sandbox signing remains denied. Run certificate Inspect under the intended normal backend account and confirm `PrivateKeyUsable=True`. |
| A4–A5 Backend and PostgreSQL | PARTIALLY VERIFIED | Operator observed listener startup and PostgreSQL queries. Reproduced the missing schema in the User Secrets candidate. No live HTTPS health response after shutdown. Confirmation and migration approval pending. |
| A7 Scoped firewall | BLOCKED | Firewall profiles remain enabled. Broad 5022 rule remains. No scoped rule was observed. Apply the approved scoped change from the Admin console using the earlier backup and rollback steps. |
| B1 VMware availability | PARTIALLY VERIFIED | Operator confirmed unlocked Windows 11 guest and `192.168.1.17/24`. A VMware process is visible. Guest console remains operator-controlled. |
| B2 Agent DNS and TCP | PENDING | From the guest’s PowerShell, run `Resolve-DnsName PJN2026017 -Type A` and `Test-NetConnection PJN2026017 -Port 5022`. Repeat after the listener is active. |
| B3–B9 and C1–C5 Live Agent and system acceptance | PENDING | Agent trust, endpoint, service, registration, authenticated WSS, heartbeat, lock screen, maintenance, and recovery require guest evidence after HTTPS startup. |
| E3 Project Head review | PENDING | No final approval. |

The workspace source and database schemas were left unchanged. The new artifacts are this report checkpoint and the Git-ignored backup. Earlier automated results remain separate from live evidence.

## Migration 06 execution and integration checkpoint

### Development database and configuration

- Revalidated the pre-migration backup `.local/db-backups/gaming_cafe_db-pre-06-20261201-211710.dump` against SHA-256 `57B0DACF29341DB9361E6307931777E8A8DA25C3566ABFCEC73BA7825A700065` and reread it to `NUL` using `pg_restore`. Confirmed the SQL file hash before execution.
- Authenticated to `gaming_cafe_db` at `127.0.0.1:5432` in `public` and verified no other database sessions were connected for the change. Ran `Scripts/Database/Scripts/06_maintenance_access.sql` through `psql -X -w -d gaming_cafe_db -v ON_ERROR_STOP=1 -f` using the script’s `BEGIN` and `COMMIT`, a bounded lock wait, and a fixed public search path. PostgreSQL returned `BEGIN`, `ALTER TABLE`, `CREATE TABLE`, `COMMIT`.
- Verified the nullable `device_status.maintenance_expires_at_utc timestamptz` column, all five required non-null audit columns, the primary key `(device_id, event_id)`, and its valid unique B-tree index. Pre- and post-migration row counts and content fingerprints matched for all 26 existing public tables, omitting only the new column. The two existing status rows have null expiry. The new audit table has zero rows.
- Repeated the migration twice on disposable `maintenance_current` on port 55486. Both executions committed and skipped the already present objects. The deployment migration was applied once to the development database.
- Changed only the database-name value in the Git-ignored local `Backend/.env`. Verified all other bytes were preserved. An authenticated query using the corrected dotenv reached `gaming_cafe_db`. Development User Secrets already reference the same database and remained unchanged. `gamingcafe_` was untouched and still lacks the two application tables checked. No production configuration was edited.
- Fixed the Agent endpoint helper’s atomic replacement. PowerShell marshalled the previous `$null` backup argument as an empty path and the replacement threw. Passing `[NullString]::Value` succeeded. A disposable JSON fixture verified endpoint replacement preserved the device ID, maintenance timeout and unrelated settings.

### Admin and Agent observations

Admin inspection reports `Trusted=True` for the selected certificate and `PrivateKeyUsable=False` under `PJN2026017\CodexSandboxOffline`. The secure development launcher was attempted on loopback with the corrected dotenv and exited before listening. Its diagnostic was that the process cannot use the certificate private key. The normal backend account still needs its own signing test. The broad TCP 5022 firewall rule remains enabled and the scoped rule was absent. All live firewall changes require the authorized elevated Windows console. The automation account can see a running VMware process, but VMware’s guest IP command still returns that a password is required. Guest commands require the operator console. HTTPS and authenticated SignalR WSS remain unverified between machines.

On the Admin PC, run from the **normal backend account** in PowerShell 7:

~~~powershell
Set-Location 'C:\Users\Personal\Desktop\Gaming__software-'
whoami
.\Scripts\Deployment\Scripts\Set-LanTlsCertificate.ps1 -Mode Inspect
.\Scripts\Deployment\Scripts\Start-DevelopmentLanServer.ps1 -ServerName PJN2026017 `
    -Thumbprint 55385C595A5E3DB46415BD6299075B2C87619D48 `
    -ListenAddress 127.0.0.1 -EnvironmentFile .\Backend\.env
~~~

If key access fails, use the recorded Admin private-key ACL procedure for the intended account and run Inspect again. In a second window run the certificate-validated health probe. Inspect worker startup and repeated loop logs separately because a healthy database connection does not prove the workers can query the schema.

~~~powershell
curl.exe --noproxy '*' --resolve 'PJN2026017:5022:127.0.0.1' -sS -i --max-time 10 https://PJN2026017:5022/api/health
Get-ChildItem .\Backend\logs\server-*.log |
    Sort-Object LastWriteTime -Descending | Select-Object -First 1 |
    Select-String -Pattern 'SessionTimerBackgroundService|DeviceTimeoutBackgroundService|42703' |
    Select-Object -Last 20
~~~

Use the earlier scoped firewall backup and replacement procedure before enabling the LAN listener. Verify the actual executable path, WiFi network profile and scope. Keep Firewall and Defender enabled. For a signed-in dashboard, report the status shown by health, test admin and restricted-role actions with authorized accounts, and record SignalR transport and heartbeat state without exposing tokens.

Inside VMware, run in **PowerShell**. Use the current staged Client Suite, including the corrected endpoint script. Copy only the public CER into `C:\GamingCafe\Certificates\` on the guest and verify its SHA-256 fingerprint independently. If no Agent service is present, use the approved Client Suite install on the disposable snapshot before the endpoint update.

~~~powershell
Resolve-DnsName PJN2026017 -Type A
Test-NetConnection PJN2026017 -Port 5022 | Select-Object ComputerName,RemoteAddress,RemotePort,TcpTestSucceeded
$cer = 'C:\GamingCafe\Certificates\PJN2026017.cer'
$expected = '6CB0EC865F76042148255828879A6309D9D686557351D36C9DE3C0868828E20B'
if ((Get-FileHash -LiteralPath $cer -Algorithm SHA256).Hash -ne $expected) { throw 'Unexpected certificate fingerprint.' }
# From an authorized elevated PowerShell 7 console in the staged Client Suite
pwsh -NoProfile -File .\Scripts\Set-LanTlsCertificate.ps1 -Mode Trust -ServerName PJN2026017 `
    -PublicCertificate $cer -ExpectedSha256 $expected -ApproveMachineTrust
curl.exe --noproxy '*' -sS -i --max-time 10 https://PJN2026017:5022/api/health
$cfg = Join-Path $env:ProgramData 'GamingCafe\agent_config.json'
if (Test-Path -LiteralPath $cfg) { Copy-Item -LiteralPath $cfg -Destination "$cfg.pre-lan-$((Get-Date).ToString('yyyyMMdd-HHmmss'))" }
pwsh -NoProfile -File .\Scripts\Set-AgentEndpoint.ps1 -ServerHost PJN2026017 -ServerPort 5022 -RestartAgentService
Get-Service GamingCafeClientAgent | Select-Object Name, Status, StartType
Get-Content -LiteralPath $cfg -Raw | ConvertFrom-Json | Select-Object ServerHost, ServerPort, UseHttps
~~~

Share the guest DNS answer, `TcpTestSucceeded`, sanitized HTTPS status, and service state. Those checks precede enrollment, approval, authenticated WebSocket transport, heartbeat transitions, service restart, reboot, and offline maintenance/audit synchronization.

### Rollback

Retain the verified backup and change record. If an issue follows the migration, stop the development backend and investigate with the additive schema intact. Removing the new column or audit table after writes would lose new data. Rehearse recovery from the backup in a separate database and request approval before any restore to the development database. The local dotenv edit can be reverted by restoring its prior database-name value alone, but that value points to an incompatible database and should only be restored if deliberately rolling back the configuration. The Agent endpoint can be reverted using the timestamped guest backup and an authorized service restart. Scoped firewall rollback remains in the preceding checkpoint.

### Revised acceptance matrix

| Task | Status | Evidence or remaining blocker |
|---|---|---|
| Development database identity and configuration | VERIFIED | User Secrets and authenticated corrected dotenv target match `gaming_cafe_db`. |
| Migration 06, backup and existing records | VERIFIED | Backup hash/read verified, transaction committed, catalog verified, and 26 tables unchanged. |
| Migration repeatability | VERIFIED | Two successful executions on disposable PostgreSQL. |
| A1/A2 Admin elevation and certificate trust | VERIFIED | Operator import and subsequent trust inspection. |
| A3 Normal backend private-key access | BLOCKED | Automation account signing denied. Normal account inspection required. |
| A4/A5 Secure Admin startup, live health and worker loops | BLOCKED | Corrected live PostgreSQL database verified directly. Post-migration live HTTPS and worker status require normal-account key access. |
| A6 Live frontend API, JWT and RBAC | PENDING | Existing automated coverage can complement the live browser checks after startup. |
| A7 Scoped firewall | BLOCKED | Broad rule remains enabled. Authorized elevated console required for scoped change. |
| B1 VMware guest | PARTIALLY VERIFIED | VM process visible and operator reports a running guest. Guest command requires operator access. |
| B2–B5 Guest DNS, TCP, trust, endpoint and service | BLOCKED | Execute guest commands from the interactive console after LAN startup. |
| B6–B9 Enrollment, WSS, heartbeat, lock and maintenance | PENDING | Live guest evidence, including a new maintenance audit upload. |
| C1–C5 Reconnection, restart and acceptance | PENDING | Live baseline and authorized isolated interruption tests. |
| D1 Negative security | PARTIALLY VERIFIED | Existing automated checks passed. Guest and live role checks pending. |
| D2 Automated regression | VERIFIED | Release build, 59 tests, two dashboard builds, Agent config replacement fixture and git diff check passed. |
| E1–E2 Report and status matrix | VERIFIED | This checkpoint records configuration, migration and rollback evidence. |
| E3 Project Head review | PENDING | Final approval outstanding. |

### Regression results

- .NET Release build succeeded. All 59 existing tests passed against isolated test data, including maintenance audit deduplication, heartbeat/dashboard status, device registration and authorization.
- The Vite build succeeded for both dashboard entry points. Vite reported its existing chunk-size warning. NuGet vulnerability metadata was unavailable.
- PowerShell parsed the endpoint helper. The atomic replacement fixture passed. `git diff --check` passed.
- This turn changed the ignored local dotenv value, the Agent endpoint helper, and this report. No commits or pushes were made.

## Normal-account Admin startup and scoped firewall checkpoint

### Executed and verified

- A normal Windows desktop process identified the intended backend account as `PJN2026017\pjn2026017`. Administrator-role membership was false in that process. The selected `CN=PJN2026017` certificate was trusted, but its private key initially failed signing under that account.
- An authorized standard Windows UAC launch backed up the access ACL for the exact Microsoft Software Key Storage Provider machine key and granted **Read** to that account on that key file. The normal-account certificate inspection then returned `Trusted=True` and `PrivateKeyUsable=True`. The ACL backup is `.local/lan-tls-operator/key-access-backup-20261201-213035.json`. No certificate private key was exported.
- The secure Development launcher started Kestrel under the normal account on `https://127.0.0.1:5022`. A hostname-validating HTTPS probe for `PJN2026017` returned HTTP 200 with `status=Healthy` and `databaseConnected=true`. PostgreSQL reported active sessions on `gaming_cafe_db`. Neither the migration nor any schema change was repeated.
- Both `DeviceTimeoutBackgroundService` and `SessionTimerBackgroundService` started. Across the two captured runs, the logs contained 57 query references to the new maintenance column and 282 session-query references, with zero matching worker or schema errors. The first startup was observed for approximately four minutes before restarting the loopback listener with the built dashboard web root. The final listener is still on loopback.
- The built dashboard JavaScript bundle returned HTTP 200 over trusted HTTPS. Unauthenticated dashboard API access and SignalR negotiation returned HTTP 401. Signed-in browser roles, authenticated Agent WSS, and dashboard heartbeat updates remain unverified in the live environment.
- The current WiFi profile is **Public**. Using standard UAC, the approved local inbound rule `GamingCafe-LanHttps-5022` was configured for the actual backend executable, TCP 5022, WiFi, **Private** profile and remote subnet `192.168.1.0/24`. The effective rule settings were checked. Four matching local legacy exceptions were backed up and disabled, including the Public/Any rule. Backup `.local/lan-tls-operator/firewall-backup-20261201-213322.xml` contains prior states and scope. Defender was left unchanged and all Firewall profiles remained enabled. The Private rule grants no Agent reachability on the current Public profile.
- VMware under the normal host account lists **Windows 11 x64 (3)** as running. Its guest IP command still requires VMware authorization. Guest DNS, TCP, trust, endpoint, service and WPF results were unavailable. The follow-up request referred to PowerShell results, but no new results attachment was present in the available attachments.
- Release build, **59 automated tests**, both dashboard entry points and `git diff --check` passed again. Tests used the already prepared disposable PostgreSQL schema. The disposable server was stopped after testing. NuGet vulnerability metadata was unavailable, and the frontend build reported its existing chunk-size warning.

### Next actions by machine

**Admin PC.** Keep the listener on loopback while Windows reports WiFi as Public. If the network owner confirms this is the trusted development WLAN and approves Private classification, run the following from elevated PowerShell and return the result. This changes the WiFi profile, so it requires explicit approval under the existing scope.

~~~powershell
Set-NetConnectionProfile -InterfaceAlias 'WiFi' -NetworkCategory Private
Get-NetConnectionProfile -InterfaceAlias 'WiFi' | Select-Object InterfaceAlias, NetworkCategory
~~~

After confirmation, restart the existing Development launcher under the normal account with `-ListenAddress 192.168.1.16` and keep the configured certificate and corrected dotenv. Verify the assigned IP first. Keep the existing Private-only firewall rule. Confirm that `https://PJN2026017:5022/api/health` returns Healthy with database connectivity and verify signed-in dashboard roles with authorized test accounts. For local-only browser checks while the backend is on loopback, use `https://localhost:5022` if its certificate name check succeeds.

**Agent VMware guest.** From the installed or staged Client Suite, run the [guest command block above](#admin-and-agent-observations) after the Admin LAN listener is shown. Share the hostname answer, TCP result, certificate-validated HTTPS status and Agent service state. Then verify registration/approval and actual authenticated WebSocket transport. The Agent connected log alone can also occur with a fallback transport. Record heartbeat ONLINE/OFFLINE/ONLINE timestamps and run the snapshot-based restart, lock-screen and audit checks after secure connectivity works.

### Rollback for changes executed in this checkpoint

First stop the development listener or keep it on loopback. Use an approved elevated PowerShell console from the repository root. Review the firewall preview and restore prior broad rule state only with the firewall owner.

~~~powershell
$backup = Import-Clixml -LiteralPath '.local/lan-tls-operator/firewall-backup-20261201-213322.xml'
Remove-NetFirewallRule -PolicyStore PersistentStore -Name 'GamingCafe-LanHttps-5022' -WhatIf
$backup.Rules | ForEach-Object {
    Set-NetFirewallRule -PolicyStore PersistentStore -Name $_.Name -Enabled ([string]$_.Enabled) -WhatIf
}
~~~

If the key permission change itself must be reversed, stop the backend, review the saved ACL and keep all unrelated ACL sections intact. Apply only the saved Access section to the exact key. The action will remove the backend account’s ability to use this key if that access was absent from the saved ACL.

~~~powershell
$prior = Get-Content -LiteralPath '.local/lan-tls-operator/key-access-backup-20261201-213035.json' -Raw | ConvertFrom-Json
$acl = Get-Acl -LiteralPath $prior.KeyPath
$acl.SetSecurityDescriptorSddlForm($prior.AccessSddl, [Security.AccessControl.AccessControlSections]::Access)
Set-Acl -LiteralPath $prior.KeyPath -AclObject $acl -WhatIf
~~~

### Acceptance changes

| Task | Status | Evidence or remaining blocker |
|---|---|---|
| A3 Normal backend account and key access | VERIFIED | Signed successfully with the exact trusted machine key after scoped Read grant. |
| A4 Admin HTTPS startup | PARTIALLY VERIFIED | Loopback HTTPS 5022 verified. LAN binding awaits approved network profile. |
| A5 Live PostgreSQL and workers | VERIFIED | Trusted HTTPS HTTP 200 Healthy with database connected, expected PostgreSQL sessions and both recurring workers without observed schema errors. |
| A6 Dashboard and RBAC | PARTIALLY VERIFIED | Dashboard bundle served HTTPS 200. Anonymous API and hub calls 401. Signed-in roles pending. |
| A7 Firewall | PARTIALLY VERIFIED | Private/WiFi subnet rule configured and four local legacy exceptions disabled. WLAN is Public and guest TCP verification pending. |
| B1 VMware guest | PARTIALLY VERIFIED | Normal host session reports one running VM. VMware guest commands remain operator-controlled. |
| B2–B5 Agent DNS, TCP, trust, HTTPS and service | BLOCKED | Awaiting approved LAN binding and guest console output. |
| B6–B9 Authenticated Agent, heartbeat and maintenance | PENDING | Live Agent evidence required. |
| C1–C5 Interruption, restart and acceptance | PENDING | Secure Agent baseline required. |
| D2 Automated regression | VERIFIED | Release build, 59 tests, dashboard build and diff check passed. |
| E3 Project Head review | PENDING | No final approval. |

## LAN profile confirmation and real WSS checkpoint

### Actual findings

- The normal Admin account is `PJN2026017\pjn2026017`. WiFi is connected to the saved WPA2-Personal network `Dhanu_3th_Floor_5G`, address `192.168.1.16/24`, gateway `192.168.1.1`, profile **Public**. The address, gateway, and expected guest match the proposed development topology. The network name was not previously identified as the trusted development WLAN. Asked the operator to confirm this exact SSID before changing the profile. No profile change has been applied at this checkpoint.
- The local TCP 5022 rule is present and enabled for the **Private** profile, scoped to `192.168.1.0/24`, WiFi and the verified backend executable. All Windows Firewall profiles are still enabled. Kestrel remains on `127.0.0.1:5022`.
- Admin-to-guest ICMP succeeded against `192.168.1.17` with one reply at 1 ms and an ARP entry on the Admin WiFi interface. The normal VMware host session reports one running guest. VMware still requires authorization for guest commands. The ICMP result establishes limited host-to-guest reachability. It does not establish guest-to-Admin DNS, TCP 5022, TLS, or SignalR.
- The running development backend’s latest captured log tail contained 87 references to the migrated maintenance column and 430 session query references with zero matching worker or schema errors. Previously confirmed trusted HTTPS health and PostgreSQL connectivity still apply to the loopback listener.
- All 59 automated tests passed again from the existing Release artifacts against disposable PostgreSQL on port 55486. No migration was run.
- A separate normal-account Kestrel instance used the existing trusted certificate on loopback port 55022, disposable PostgreSQL on port 55486, and a process-only random JWT signing key. It passed HTTPS health and a real authenticated SignalR WebSocket protocol handshake. An approved isolated device fixture sent a heartbeat over WSS which reached the Admin-role WSS client. PostgreSQL persisted one heartbeat and one audit row after the same event was sent twice. The test fixture and isolated listener were removed. This verifies the actual WSS transport and server persistence under isolated conditions. It does not verify guest enrollment, Agent-generated events, or physical LAN operation.

### Admin and Agent continuation

**Admin PC.** Once the owner confirms that `Dhanu_3th_Floor_5G` is the trusted development WLAN and policy permits it, the existing normal-UAC procedure can change only its WiFi profile. The guarded operator script confirms the exact profile name, IPv4 address, gateway, scoped firewall rule, and enabled profiles before calling `Set-NetConnectionProfile`. Then restart the known development backend bound to `192.168.1.16` with the trusted certificate and corrected development dotenv. Confirm health and retain the scoped firewall rule. To roll back the profile after a test, first return Kestrel to loopback, confirm the same WiFi network is connected, then run `Set-NetConnectionProfile -InterfaceAlias 'WiFi' -NetworkCategory Public` from an elevated Windows console.

**VMware Agent PC.** After the Admin LAN probe succeeds, open PowerShell 7 in the staged Client Suite. The following commands identify DNS and TCP reachability before changing guest settings:

~~~powershell
Resolve-DnsName PJN2026017 -Type A | Select-Object Name,IPAddress
Test-NetConnection PJN2026017 -Port 5022 | Select-Object ComputerName,RemoteAddress,RemotePort,TcpTestSucceeded
~~~

If the hostname resolves to VMware adapter addresses or fails, report the exact output. Preserve the hostname for TLS and fix resolution using the authorized development DNS plan. After the verified public certificate has been transferred to the guest, use elevated PowerShell and run:

~~~powershell
$cer = 'C:\GamingCafe\Certificates\PJN2026017.cer'
$expected = '6CB0EC865F76042148255828879A6309D9D686557351D36C9DE3C0868828E20B'
if ((Get-FileHash -LiteralPath $cer -Algorithm SHA256).Hash -ne $expected) {
    throw 'Unexpected public certificate fingerprint.'
}
.\Scripts\Set-LanTlsCertificate.ps1 -Mode Trust -ServerName PJN2026017 -PublicCertificate $cer -ExpectedSha256 $expected -ApproveMachineTrust
curl.exe --noproxy '*' -sS -i --max-time 10 'https://PJN2026017:5022/api/health'
$cfg = Join-Path $env:ProgramData 'GamingCafe\agent_config.json'
if (Test-Path -LiteralPath $cfg) {
    Copy-Item -LiteralPath $cfg -Destination "$cfg.pre-lan-$((Get-Date).ToString('yyyyMMdd-HHmmss'))"
    .\Scripts\Set-AgentEndpoint.ps1 -ServerHost PJN2026017 -ServerPort 5022 -RestartAgentService
    Get-Content -LiteralPath $cfg -Raw | ConvertFrom-Json | Select-Object ServerHost,ServerPort,UseHttps
}
Get-Service GamingCafeClientAgent | Select-Object Name,Status,StartType
~~~

If there is no existing service, use the approved staged Client Suite installer on the disposable snapshot before updating its endpoint. Share sanitized DNS, TCP, HTTPS and service results, then verify device enrollment or reuse of the existing approved identity, real guest WSS, heartbeat transitions, restart and offline maintenance. Capture the first new audit event only after running the guest workflow.

| Task | Status | Evidence or blocker |
|---|---|---|
| A3 Normal account and TLS key access | VERIFIED | Prior normal-account signing and current trusted Kestrel. |
| A4–A5 Admin startup and live PostgreSQL | PARTIALLY VERIFIED | Verified on loopback with both workers. LAN bind awaits exact WLAN confirmation. |
| A7 Scoped firewall configuration | VERIFIED | Private-only rule verified. The active Public profile prevents guest use as intended. |
| B1 VMware network | PARTIALLY VERIFIED | Host-to-guest ping succeeded. Guest console and reverse TCP verification pending. |
| B2–B5 Guest DNS, TCP, trust, HTTPS and service | BLOCKED | Requires LAN listener and guest PowerShell. |
| B6–B9 Guest enrollment, WSS, heartbeat and maintenance | PARTIALLY VERIFIED | Real WSS and persistence passed on isolated fixtures. Actual VMware Agent and WPF workflow remain pending. |
| D2 Regression | VERIFIED | 59 tests and isolated real WSS passed. Diff check passed. |
| E3 Project Head | PENDING | Final approval outstanding. |

## Live Admin LAN and VMware handoff checkpoint

### Admin PC execution evidence

- Used normal Windows UAC to reclassify only the confirmed `Dhanu_3th_Floor_5G` WiFi profile from **Public** to **Private**. Rechecked the exact SSID, `192.168.1.16/24`, and gateway before the change. No other network profile was changed.
- Confirmed the existing inbound rule still allows TCP 5022 only for the verified backend executable, WiFi, the Private profile, and `192.168.1.0/24`. Domain, Private, and Public Windows Firewall profiles remained enabled. Defender and certificate validation remained unchanged.
- Stopped the previously launched Development loopback process after verifying executable and launcher ownership. Started the secure launcher under the intended normal account on `https://192.168.1.16:5022` with the existing certificate and corrected dotenv. The backend remains running on the LAN listener.
- A normal account request to `https://PJN2026017:5022/api/health` without a DNS override connected to `192.168.1.16` and returned HTTP 200 with `status=Healthy` and `databaseConnected=true`. The dashboard returned HTTP 200 with HTML. Anonymous SignalR negotiation returned HTTP 401.
- Both workers started on the LAN process. The latest sampled log contained 48 maintenance-column references and 234 session query references, with zero matching worker or schema errors. Migration 06 and database schema were unchanged.
- VMware host inventory showed one running `Windows 11 x64 (3)` VM. The guest command still required VMware authentication. The final read-only check at 21:55 IST found zero heartbeat records from `192.168.1.17`. No live authenticated Agent traffic can be concluded from the Admin health response or the prior isolated WSS test.
- All 59 Release regression tests passed against the existing disposable PostgreSQL database without applying a migration. The Agent and WPF companion were successfully published as self-contained Windows x64 artifacts. The guest archive was read back and checked for the expected entry points. It contains the public certificate and no private key or dotenv file. `git diff --check` passed.

### One command block for the VMware Agent

Use the approved VMware transfer method to copy the Admin workspace archive `.local/GamingCafe-AgentIntegration-win-x64.zip` to `C:\GamingCafe\` inside the guest. Open elevated PowerShell 7.5 or newer on **Windows 11 x64 (3)** and run:

~~~powershell
$zip = 'C:\GamingCafe\GamingCafe-AgentIntegration-win-x64.zip'
$expected = 'C1BBC9B38E2BC43FFC073B63A3B435B032E20713EFC9AD5071A9B83D1DBFCE61'
if ((Get-FileHash -LiteralPath $zip -Algorithm SHA256).Hash -ne $expected) {
    throw 'Unexpected archive hash.'
}
$stage = Join-Path 'C:\GamingCafe' ('AgentIntegration-' + (Get-Date -Format yyyyMMdd-HHmmss))
Expand-Archive -LiteralPath $zip -DestinationPath $stage
& (Join-Path $stage 'Run-AgentLanSetup.ps1')
~~~

The guest setup verifies the expected guest IP, hostname resolution and selected TCP destination. It checks the approved public certificate fingerprint, installs the public certificate if needed, and performs a certificate-validated HTTPS check. It backs up existing Agent configuration, installs the Client Suite only when the service is absent, updates the endpoint, restarts the service, and checks preservation of unrelated configuration values. Guest execution is pending. Share its output. If the Agent is newly enrolled, approve the matching device in the Admin dashboard and then verify actual authenticated WebSocket transport and observe PostgreSQL and dashboard heartbeat timestamps. Only after that baseline should the operator run disconnection, restart, reboot, lock-screen and maintenance/audit tests.

### Rollback and status

To roll back the LAN exposure, first stop the known Development LAN listener and restart the same launcher on loopback. Confirm WiFi still shows `Dhanu_3th_Floor_5G` before using elevated `Set-NetConnectionProfile -InterfaceAlias 'WiFi' -NetworkCategory Public`. Keep the scoped rule and avoid reinstating an older broad rule. For the guest, use its timestamped endpoint backup and an authorized service restart. Remove guest public trust only if this test added it and the operational owner authorizes removal.

| Task | Status | Evidence or blocker |
|---|---|---|
| A4–A5 Admin LAN HTTPS, live PostgreSQL and workers | VERIFIED | Exact LAN bind, hostname-validating HTTP 200, database connected and both worker loops without observed errors. |
| A6 Dashboard | PARTIALLY VERIFIED | HTML delivered over live LAN HTTPS and anonymous hub rejected. Signed-in roles and live Agent display remain pending. |
| A7 WiFi and scoped firewall | VERIFIED | Approved WLAN now Private, scoped rule validated, all Firewall profiles enabled. Guest TCP separately pending. |
| B1 VMware access | PARTIALLY VERIFIED | VM running and prior host-to-guest ping passed. Guest execution requires operator console. |
| B2–B5 DNS, TCP, trust, endpoint and service | BLOCKED | Guest handoff ready. No guest execution result yet. |
| B6–B9 Agent registration, WSS, heartbeat, lock and maintenance | PENDING | No production-like guest evidence. Isolated WSS is separate. |
| C1–C5 Integration recovery and restart | PENDING | Requires actual authenticated Agent baseline. |
| D2 Regression | VERIFIED | 59 tests passed using the existing isolated schema. |
| E3 Project Head | PENDING | Final approval outstanding. |

Only this report and Git-ignored handoff artifacts were written. No application source edits, commits or pushes were made.

## Guest service and operations dashboard investigation — December 2, 2026

### Actual results

- The operator reported that VMware guest `karthik` at `192.168.1.17` reached the Admin TCP and HTTPS endpoint, verified public certificate trust, and installed the Agent. The service is reported `Automatic` and `Stopped`. The guest's service configuration, error code, and logs have not been received yet. VMware still requires authorization for guest commands even though the VM is running.
- The live Admin endpoint `https://PJN2026017:5022/api/health` returned HTTP 200. `/operations.html` returned HTTP 200 with `text/html` and exactly matched the SHA-256 of the built operations page. The page's two JavaScript assets and CSS returned HTTP 200. The active static web root is `Frontend/dist`. The anonymous `/api/devices` response was HTTP 401 as expected. Open `https://PJN2026017:5022/operations.html#/login` with an existing authorized Admin account, then use `#/approvals` or `#/devices`. Signed-in access remains an operator check. There is no evidence of a missing frontend asset or backend routing defect.
- An empty registration request to the live endpoint returned HTTP 400 without creating a record. A read-only query of `gaming_cafe_db` found zero device rows with hostname `karthik` and zero heartbeats from `192.168.1.17`. No live guest registration or authenticated SignalR session can be inferred yet.

### Registration and startup path

The Client Suite installer creates a Windows service and starts it. Its initial JSON uses a null `BackendDeviceId`. The setup wizard is optional for direct Client Suite installation. After loading and validating HTTPS configuration, the service initializes its disk-backed, DPAPI-protected machine identity, starts the local IPC server and the WPF watchdog, and automatically submits the identity for registration if there is no backend UUID. Its fingerprint is derived from the machine name, OS version and processor count and stored with the persistent identity. The backend issues the UUID on successful registration and the service writes it to the protected Agent configuration. Pending registration is followed by approval polling, RSA challenge proof with the existing Agent key, and only then SignalR and heartbeat. An approved matching device is reused. The blank UUID is expected before this sequence and does not establish why the service stopped.

The staged Agent executable is published self-contained for Windows x64. This does not establish the deployed guest binary, launch configuration, or filesystem permissions. The installer expects a quoted executable path at `%ProgramFiles%\GamingCafe\Agent\GamingCafe.ClientAgent.exe`, automatic startup and LocalSystem. Guest evidence is required before attributing the failure to SCM launch, a dependency, configuration, package extraction, DPAPI, permissions or IPC. No application source or guest configuration was changed during this investigation.

### VMware Agent commands

Run this in elevated PowerShell 7 **inside karthik**. It attempts one normal start and collects evidence. Keep the service configuration, logs, and existing identity in place. Share the output after redacting anything sensitive.

~~~powershell
$name = 'GamingCafeClientAgent'
$root = Join-Path $env:ProgramData 'GamingCafe'
$agent = Join-Path $env:ProgramFiles 'GamingCafe\Agent\GamingCafe.ClientAgent.exe'
$lock = Join-Path $env:ProgramFiles 'GamingCafe\LockScreen\GamingCafe.LockScreen.exe'
$config = Join-Path $root 'agent_config.json'
$since = (Get-Date).AddHours(-2)
sc.exe qc $name
sc.exe queryex $name

Get-Item -LiteralPath $agent,$lock -ErrorAction SilentlyContinue |
    Select-Object FullName,Length,LastWriteTime
if (Test-Path -LiteralPath $agent) { Get-FileHash -LiteralPath $agent -Algorithm SHA256 }
foreach ($path in @($root,$agent,$lock)) {
    if (Test-Path -LiteralPath $path) { icacls.exe $path }
}
if (Test-Path -LiteralPath $config) {
    try {
        $cfg = Get-Content -LiteralPath $config -Raw | ConvertFrom-Json
        [pscustomobject]@{
            ServerHost = $cfg.ServerHost
            ServerPort = $cfg.ServerPort
            UseHttps = $cfg.UseHttps
            BackendDeviceIdState = if ($null -eq $cfg.BackendDeviceId) { 'null or absent' }
                elseif ([string]::IsNullOrWhiteSpace([string]$cfg.BackendDeviceId)) { 'empty string' }
                else { 'present' }
            IdentityFileExists = Test-Path -LiteralPath (Join-Path $root 'identity.bin')
        }
    } catch { Write-Warning 'Agent JSON did not parse. Leave the original file in place.' }
}

try { Start-Service -Name $name -ErrorAction Stop } catch { $_.Exception.Message }
Start-Sleep -Seconds 8
sc.exe queryex $name
Get-CimInstance Win32_Service -Filter "Name='GamingCafeClientAgent'" |
    Select-Object Name,State,StartMode,StartName,ExitCode,ServiceSpecificExitCode,ProcessId
Get-WinEvent -FilterHashtable @{LogName='System';ProviderName='Service Control Manager';StartTime=$since} -ErrorAction SilentlyContinue |
    Where-Object Message -Match 'GamingCafeClientAgent|Gaming Cafe Client Agent' |
    Select-Object -First 8 TimeCreated,Id,Message
Get-WinEvent -FilterHashtable @{LogName='Application';StartTime=$since} -ErrorAction SilentlyContinue |
    Where-Object Message -Match 'GamingCafeClientAgent|GamingCafe\.ClientAgent' |
    Select-Object -First 8 TimeCreated,ProviderName,Id,Message
Get-ChildItem (Join-Path $root 'logs') -Filter 'agent-*.log' -ErrorAction SilentlyContinue |
    Sort-Object LastWriteTime -Descending | Select-Object -First 1 |
    ForEach-Object { Get-Content -LiteralPath $_.FullName -Tail 35 }
Get-Process -Name 'GamingCafe.LockScreen' -ErrorAction SilentlyContinue |
    Select-Object Name,Id,SessionId
~~~

Once the service stays Running, confirm the backend-issued ID is present and the device appears in Pending Approvals. Sign in as an authorized administrator and approve the matching device. Then verify certificate challenge success, actual WebSocket transport, inbound heartbeat timestamps, the normal locked screen, service restart and reboot. Run offline maintenance on a snapshot and confirm the new audit events after reconnection.

### Status

| Task | Status | Evidence or blocker |
|---|---|---|
| Admin operations HTML and static assets | VERIFIED | Live HTML hash matches the build. JS and CSS returned 200. |
| Signed-in Admin device management | PENDING | Authorized browser login and approval needed. |
| Guest service startup and root cause | BLOCKED | Reported stopped. Awaiting guest SCM, exit codes and Windows logs. |
| Backend registration route validation | VERIFIED | Live empty request returned 400. |
| Guest registration, approval and credential enrollment | BLOCKED | No guest record and the service startup failure is unresolved. |
| WSS, heartbeats, ONLINE/OFFLINE, reboot and maintenance | PENDING | No live authenticated guest evidence. |
| Regression | VERIFIED | All 59 Release tests passed against the existing disposable database. Diff check passed. |
| Project Head | PENDING | Final approval outstanding. |

No migration or approval state was changed. Working TLS, firewall and Defender settings were preserved. Only this verification report was edited. No commits or pushes were made.

## Legacy Agent identity and supervised re-enrollment

### Root cause and compatibility

The operator supplied the VMware Agent event identifying `InvalidDataException: Legacy identity has no private key`. The service loaded `%ProgramData%\GamingCafe\identity.bin` and reached the legacy-key check before starting its backend loop. The exception escaped the background worker and stopped the host. The unset backend UUID followed from that startup failure.

The machine-scoped DPAPI file contains JSON. The legacy format retained the public certificate and certificate thumbprint but never persisted its corresponding private key. The current format also stores a PKCS#8 RSA private key inside the protected file. The observed file is consistent with a previous installation or copied legacy data. Its exact origin on the guest has not been independently verified. The Setup Wizard and service share the current identity implementation. The direct installer preserves the file and its existing configuration.

A read-only query found no device record with hostname `karthik` and zero heartbeats from `192.168.1.17`. This does not rule out an older enrollment with a different hostname. Obtain the legacy code from the upgraded read-only check and compare that exact code and the existing configured UUID, if present, with the Admin device inventory before replacing anything.

There is no supported same-record certificate rebind for a lost key. A valid enrolled device retains its identity and UUID. If the legacy key is unrecoverable, the supported process uses Admin revocation of any matched obsolete enrollment, local backup and re-enrollment, and a fresh pending record. The old record and its historical sessions remain intact. If no old enrollment is found after exact review, there is no obsolete backend credential to revoke. See [the existing security procedure](SecurityHardeningReport.md).

### Changes and tests

- `Security/DeviceIdentity.cs` validates DPAPI JSON, the stored private key, certificate dates and thumbprint, and RSA public/private key agreement. Existing invalid identities are preserved. An enrolled Agent whose identity file is missing cannot silently create a new one. New identity files are published atomically with DPAPI protection.
- `Agent/AgentWorkerService.cs` keeps the Windows Service alive with `RE_ENROLLMENT_REQUIRED` for invalid identity data. The Lock Screen watchdog can run, while backend registration, authentication, and command processing remain unavailable until the identity is repaired. **Updated by the fail-closed startup change (AF01):** the local IPC server and the companion watchdog now start before configuration and identity are read, so the overlay keeps running in a degraded mode that shows recovery is required, and the Agent re-checks the damaged file every 5 seconds. Configuration saves are atomic and failed UUID persistence leaves registration eligible to retry.
- `Program.cs` adds the read-only `--check-identity` preflight and routes hosted-service diagnostics into the Agent log. The Setup Wizard reports supervised recovery for invalid identities.
- `Install-ClientSuite.ps1` checks the identity without creating or replacing it and observes continued service startup before reporting the result. The updated staged `Run-AgentLanSetup.ps1` stops the normal handoff at the recovery checkpoint when an invalid identity is detected.
- `Repair-AgentEnrollment.ps1` requires administrator confirmation and a completed backend review. It stops the service, writes and verifies restricted local backups of both files, keeps all unrelated configuration, clears only the old UUID, and permits the ordinary service startup to generate a replacement RSA identity and request registration. It cannot approve a device or write an ID itself.
- The Release build and all **65** tests passed against the existing isolated schema. Six new cases cover missing, empty, invalid and mismatched keys, fail-closed worker lifetime, and a missing identity for an enrolled Agent. Existing coverage includes fresh/retained identity, approved enrollment reuse, invalid credential rejection and duplicate protections. PowerShell parsing and `git diff --check` passed. NuGet vulnerability metadata was unavailable.

### Exact VMware actions

Transfer the Git-ignored `.local/GamingCafe-LegacyAgentRecovery-win-x64.zip` to `C:\GamingCafe\` on **karthik**. Take a VMware snapshot. Run this first phase from elevated PowerShell 7.5+ inside the guest. It upgrades the Client Suite and stops at the legacy checkpoint without replacing the identity.

~~~powershell
$zip = 'C:\GamingCafe\GamingCafe-LegacyAgentRecovery-win-x64.zip'
$expected = 'B0638F6F773FA8E5E874C2362471FDA19A19BAA08AC8DFF46DBBCF6AB595C817'
if ((Get-FileHash -LiteralPath $zip -Algorithm SHA256).Hash -ne $expected) {
    throw 'Unexpected archive hash.'
}
$stage = Join-Path 'C:\GamingCafe' ('LegacyAgentRecovery-' + (Get-Date -Format yyyyMMdd-HHmmss))
Expand-Archive -LiteralPath $zip -DestinationPath $stage
& (Join-Path $stage 'Run-AgentLanSetup.ps1')
$exe = Join-Path $env:ProgramFiles 'GamingCafe\Agent\GamingCafe.ClientAgent.exe'
& $exe --check-identity
Get-Service GamingCafeClientAgent | Select-Object Name,Status,StartType
~~~

In the Admin dashboard, sign in with an authorized account and review the exact legacy code shown by the inspection, plus any previous UUID. For an obsolete match, use the authorized Revoke Credentials action or the authenticated `POST /api/devices/approvals/{id}/revoke` workflow. If identification is ambiguous, stop before recovery. Coordinate with the station operator before revoking an existing enrollment. Keep all database changes inside the supported application workflow.

After the Admin review, run phase two in the **same elevated guest window** so `$stage` remains defined:

~~~powershell
& (Join-Path $stage 'Scripts\Repair-AgentEnrollment.ps1') -BackendReviewConfirmed -Confirm
Get-Service GamingCafeClientAgent | Select-Object Name,Status,StartType
$cfgPath = Join-Path $env:ProgramData 'GamingCafe\agent_config.json'
$cfg = Get-Content -LiteralPath $cfgPath -Raw | ConvertFrom-Json
[pscustomobject]@{
    BackendDeviceIdPresent = -not [string]::IsNullOrWhiteSpace([string]$cfg.BackendDeviceId)
    ServerHost = $cfg.ServerHost
    UseHttps = $cfg.UseHttps
}
~~~

Verify the new code displayed locally against the new pending record and approve only that known guest through the dashboard. If the UUID is still absent, capture the latest Agent log and allow normal registration retry. On authenticated startup, verify live WSS, heartbeat and ONLINE/OFFLINE recovery, service restart, then reboot and lock-screen behavior. Test offline maintenance only after normal enrollment is restored and verify the synchronized audit after reconnecting.

Keep the protected backup on the guest. For rollback, stop the Agent and consult the Admin operator before restoring both archived files to their original paths. Restoring a legacy file returns the Agent to the fail-closed recovery state. It cannot undo backend revocation or recover a missing key.

**Live status remains PARTIALLY VERIFIED.** Guest upgrade, recovery and approval have not been executed from this session because VMware guest commands require operator access. No live backend approval changes, migration reruns, network changes, commits, or pushes were made. Project Head approval remains pending.

## Offline maintenance shortcut and WPF bundle verification

For fresh installation or upgrade, use the [staged Agent Lock Screen recovery procedure](AgentLockScreenRecoveryVerification.md). It supersedes the direct-install workflow below and includes the Windows administrator recovery drill and the approval gate for persistent enforcement.

The original legacy recovery ZIP already contained the maintenance dialog and authentication/re-lock IPC code in `LockScreen/GamingCafe.LockScreen.dll` (SHA-256 `8B93FCB03E51039A1EDB44CEBEA66209FFBA17337C15B00F4069EF9692095023`). Its footer still advertised **Ctrl+Shift+Alt+F12**, the separate elevated Windows Admin Recovery action. That action displays **Access Denied** for a standard user and does not verify the maintenance password. This explains why the old instructions could produce that message even with the current implementation installed. The executable on the running guest has not been inspected.

Changed only the WPF footer and Admin Recovery label, plus the stale explanatory code comment. The footer now advertises **Right Ctrl + Right Alt + F12**. The separate Windows Admin Recovery button is labeled accordingly. Existing password, IPC, re-lock, and Windows privilege checks are unchanged.

Built and verified `.local/GamingCafe-MaintenanceLockScreen-win-x64.zip` with the same Agent binary as the legacy recovery bundle and the rebuilt WPF payload. Archive SHA-256 is `87C80E43A96D594F67FCB2796814DFA1B175C85BE6196CF52431FB15721AC092`. The updated **DLL** SHA-256 is `F35BD6C366DA3AD1EEE4CDAA1D45E032A2E111F949EBECEF5B46BE6F8B47C5BF`. Compare the DLL because the WPF executable is an apphost and does not by itself identify the compiled XAML. All 19 Agent/WPF tests passed. The packaged Agent rejected the provisioning command from a non-elevated shell. Successful provisioning, service IPC and offline authentication remain guest acceptance checks because VMware guest operations still require the operator console.

### VMware acceptance steps

1. On the disposable **karthik** VM, take a snapshot. Copy the ZIP to `C:\GamingCafe\` and run the following in **elevated PowerShell 7.5+**. This upgrades the Client Suite without overwriting existing settings or identity.

~~~powershell
$zip = 'C:\GamingCafe\GamingCafe-MaintenanceLockScreen-win-x64.zip'
$expected = '87C80E43A96D594F67FCB2796814DFA1B175C85BE6196CF52431FB15721AC092'
if ((Get-FileHash -LiteralPath $zip -Algorithm SHA256).Hash -ne $expected) {
    throw 'Unexpected archive hash.'
}
$stage = Join-Path 'C:\GamingCafe' ('MaintenanceLockScreen-' + (Get-Date -Format yyyyMMdd-HHmmss))
Expand-Archive -LiteralPath $zip -DestinationPath $stage
& (Join-Path $stage 'Scripts\Install-ClientSuite.ps1') -ServerHost PJN2026017 -ServerPort 5022
$agent = Join-Path $env:ProgramFiles 'GamingCafe\Agent\GamingCafe.ClientAgent.exe'
$wpf = Join-Path $env:ProgramFiles 'GamingCafe\LockScreen\GamingCafe.LockScreen.dll'
(Get-FileHash -LiteralPath $wpf -Algorithm SHA256).Hash
& $agent --check-identity
Get-Service GamingCafeClientAgent | Select-Object Name,Status,StartType
~~~

2. If inspection returns `RE_ENROLLMENT_REQUIRED`, complete supervised re-enrollment first using the staged recovery script and the Admin review documented above. A Running service in recovery keeps the lock screen enforced and shows that recovery is required, but does not register with the backend or process commands. In the normal state the service must be **Running**, identity inspection must succeed, and the lock screen must show **Agent IPC: Connected**. The current Agent log should contain `LockScreen Companion connected successfully via Named Pipe` for this startup.

3. In the elevated interactive guest console, check only whether a maintenance credential exists. Keep an existing known credential. To provision a missing credential or perform an authorized rotation, run the Agent's existing interactive command. Enter and confirm the password at the masked prompts. The verifier is DPAPI protected and kept on the guest.

~~~powershell
Test-Path (Join-Path $env:ProgramData 'GamingCafe\maintenance\credential.bin')
# Run only for first-time provisioning or an approved password rotation
& $agent --provision-maintenance
if ($LASTEXITCODE -ne 0) { throw 'Maintenance credential provisioning failed.' }
~~~

4. Sign in as the standard Windows test user and verify the lock screen is active. Disconnect only the VM's network adapter in VMware Workstation and leave the Windows service running. Press **Right Ctrl**, **Right Alt**, and **F12** together. Verify the **Emergency Maintenance Access** window opens and local Agent IPC stays connected. Try one incorrect password, confirm the lock holds, wait for the retry delay, then enter the authorized password. Confirm the existing Windows account can use the desktop and the UI enters maintenance without starting a gaming session.
5. Use **Re-lock** and verify the lock screen returns. Separately verify timeout and restart re-lock. Reconnect the guest adapter and verify maintenance audit events synchronize through authenticated SignalR. Do not share the password or verifier. If the maintenance dialog opens but the service is disconnected, collect service status, identity check and IPC logs before trying additional passwords.

No enrollment, certificate trust, firewall, database schema or maintenance credential was changed from the Admin PC during this verification.

## Approved VMware deployment and live acceptance — 2026-12-02

**Status: blocked on VMware operator access.** The archive hash was verified on the Admin host. VMware Workstation listed zero running guests. Its inventory includes the Windows 11 test VM, but `vmrun listSnapshots` returned “A password is required for this operation.” No snapshot, guest deployment, provisioning or guest network change has been performed from this session. Final Project Head approval remains pending.

The corrected `GamingCafe-MaintenanceLockScreen-Upgrade-win-x64.zip` has SHA-256 `C158503AD6522D7EEEFBDFB5048B2E5E8536E18D402D3873E2FB42C9829AE375`. The packaged Lock Screen DLL hash is `F35BD6C366DA3AD1EEE4CDAA1D45E032A2E111F949EBECEF5B46BE6F8B47C5BF`. The wrapper now runs the suite installer when the service already exists. The procedure below calls that same installer directly to preserve the already configured endpoint and machine trust.

| Acceptance check | Actual result |
| --- | --- |
| Corrected archive and WPF payload | Verified on the host |
| Snapshot and guest deployment | Pending operator access to encrypted VM |
| Installed Agent and WPF versions, installed DLL hash, service account/status/startup | Pending |
| Identity, configuration and maintenance credential preservation | Pending |
| Trusted local IPC, offline shortcut and authentication | Pending |
| Standard-user access, manual re-lock, lease timeout | Pending |
| Service restart, Windows reboot, audit synchronization | Pending |

### Operator handoff

Unlock the test VM locally in VMware Workstation and use **VM > Snapshot > Take Snapshot**. Name it `Pre-MaintenanceLockScreen-2026-12-02`. Start the guest, confirm it is the intended `karthik` station, and place the corrected ZIP in `C:\GamingCafe`. Run the following in elevated PowerShell 7.5+ inside the guest. The output reports preservation as booleans and keeps the identity, credential and configuration contents local.

~~~powershell
$ErrorActionPreference = 'Stop'
if ($env:COMPUTERNAME -ine 'karthik') { throw 'Unexpected guest hostname.' }
$zip = 'C:\GamingCafe\GamingCafe-MaintenanceLockScreen-Upgrade-win-x64.zip'
$zipHash = 'C158503AD6522D7EEEFBDFB5048B2E5E8536E18D402D3873E2FB42C9829AE375'
if ((Get-FileHash -LiteralPath $zip).Hash -ne $zipHash) { throw 'Unexpected archive hash.' }
$stage = 'C:\GamingCafe\MaintenanceUpgrade-' + (Get-Date -Format yyyyMMdd-HHmmss)
Expand-Archive -LiteralPath $zip -DestinationPath $stage
$data = Join-Path $env:ProgramData 'GamingCafe'
$files = 'identity.bin', 'agent_config.json', 'maintenance\credential.bin'
$before = @{}
foreach ($file in $files) {
    $path = Join-Path $data $file
    if (Test-Path -LiteralPath $path -PathType Leaf) {
        $before[$file] = (Get-FileHash -LiteralPath $path).Hash
    }
}
& (Join-Path $stage 'Scripts\Install-ClientSuite.ps1') -ServerHost PJN2026017 -ServerPort 5022
$agent = Join-Path $env:ProgramFiles 'GamingCafe\Agent\GamingCafe.ClientAgent.exe'
$wpf = Join-Path $env:ProgramFiles 'GamingCafe\LockScreen\GamingCafe.LockScreen.dll'
foreach ($path in $agent, $wpf) {
    (Get-Item -LiteralPath $path).VersionInfo |
        Select-Object FileName, FileVersion, ProductVersion
}
$dllHash = (Get-FileHash -LiteralPath $wpf).Hash
[pscustomobject]@{ InstalledDllHash = $dllHash; DllHashMatches = $dllHash -eq 'F35BD6C366DA3AD1EEE4CDAA1D45E032A2E111F949EBECEF5B46BE6F8B47C5BF' }
foreach ($file in $files) {
    $path = Join-Path $data $file
    $present = Test-Path -LiteralPath $path -PathType Leaf
    [pscustomobject]@{
        File = $file
        BeforePresent = $before.ContainsKey($file)
        AfterPresent = $present
        ExistingContentPreserved = if ($before.ContainsKey($file)) {
            $present -and (Get-FileHash -LiteralPath $path).Hash -eq $before[$file]
        }
    }
}
Get-CimInstance Win32_Service -Filter "Name='GamingCafeClientAgent'" |
    Select-Object Name, State, StartMode, StartName, PathName
& $agent --check-identity | Out-Null
"IdentityCheckExitCode=$LASTEXITCODE"
~~~

Report the snapshot and command output before proceeding if the hash differs, the service is unhealthy, an existing file differs, or the identity check returns a nonzero result. Exit code 2 is the known supervised re-enrollment gate and blocks production IPC. This approval does not authorize running the repair or revoking a backend record.

If preflight passes, provision only a missing credential from that elevated interactive guest console.

~~~powershell
if (-not (Test-Path -LiteralPath (Join-Path $data 'maintenance\credential.bin'))) {
    & $agent --provision-maintenance
    if ($LASTEXITCODE -ne 0) { throw 'Provisioning failed.' }
}
$config = Get-Content -LiteralPath (Join-Path $data 'agent_config.json') -Raw | ConvertFrom-Json
"MaintenanceTimeoutMinutes=$($config.MaintenanceTimeoutMinutes ?? 30)"
~~~

Use the standard guest account at the VMware console. Verify **Agent IPC: Connected**, disconnect the guest network adapter, and open maintenance with **Right Ctrl + Right Alt + F12**. Verify one wrong password fails, wait for the retry delay, and verify the correct password enters maintenance. Run `whoami /groups` locally to verify the Windows Administrators SID `S-1-5-32-544` is absent from the standard-user token. Report the result as a yes/no. Test **Re-lock**, then open a new lease and allow the configured timeout to expire.

Use an elevated guest console for `Restart-Service GamingCafeClientAgent` and later `Restart-Computer`. After each, sign in at the console as the standard test account and verify the lock and restored IPC. After reconnecting the guest adapter, verify the maintenance events in the Admin UI if authenticated enrollment is available. Report event types and observed timestamps or the specific blocker. Leave protected files, passwords, and tokens on the guest.

