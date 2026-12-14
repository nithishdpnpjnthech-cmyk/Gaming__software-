# Agent Lock Screen recovery verification

Use the staged Client Suite for fresh installation and upgrades. Install from an elevated Windows account and verify recovery in the VMware guest before approving persistent enforcement. Use the VM console and a separate, password-backed local Windows administrator account. Record the BitLocker recovery key securely if guest encryption is enabled. Take a snapshot before installing.

## Verified deployment package

Use `.local/GamingCafe-MaintenanceRecovery-Staged-win-x64.zip`. Its SHA-256 is `3D9387972472D5E60B5FCAE07C988F389985FCAFE7FFEBAE923AB19EDB1D7D68`.

| File | SHA-256 |
| --- | --- |
| `Agent/GamingCafe.ClientAgent.exe` | `E3F2FD5732251080C7643C08D150017F67DD67A686A3BFA1E205A8E56EDDACB7` |
| `LockScreen/GamingCafe.LockScreen.dll` | `0B9E96BBA21406B93A18728E640EA1720036F5BAD73536B5D9C463A47E7DBA3B` |
| `LockScreen/GamingCafe.Shared.dll` | `C8BA00976AAB371C38B6F01669ECAD767665154119B2BB20805C6BF7C648E547` |
| `Scripts/Install-ClientSuite.ps1` | `22F76665E12327017748B62E732FD3F3015569E9EBB76689C7871A9B85F437A1` |

The prior `GamingCafe-MaintenanceLockScreen-Upgrade-win-x64.zip` contained the maintenance-capable Agent, updated WPF DLL, shared assembly and installer. Its upgrade entry point invoked the installer even when the service already existed. The staged package supersedes it for recovery-gated installation. The WPF launcher hash is identical across the two ZIPs because the user interface is compiled into the DLL. Verify the DLL when checking which Lock Screen version is installed.

## Existing implementation

| Feature | Source |
| --- | --- |
| **Right Ctrl + Right Alt + F12** | `Client/LockScreen/MainWindow.xaml` and `MainWindow.Window_KeyDown` in `MainWindow.xaml.cs`. |
| Offline password dialog | `Client/LockScreen/MaintenanceWindow.xaml` and `MaintenanceWindow.Unlock_Click` / `ReceiveResult` in `MaintenanceWindow.xaml.cs`. |
| Local password check and secure provisioning | `Client/Agent/Program.cs` dispatches `--provision-maintenance` to `MaintenanceAccess.Provision` in `Client/Agent/Security/MaintenanceAccess.cs`. `Authenticate` and `Verify` check the credential locally using salted PBKDF2-SHA256 and a fixed-time comparison. Provisioning uses masked elevated interactive input and local-machine DPAPI. There is no default maintenance password. |
| Trusted named pipe | `Client/LockScreen/Services/LockScreenIpcClient.cs`, `LockScreenIpcClient.ClientLoopAsync` / `SendMessageAsync`. `Client/Agent/LockScreen/LockScreenIpcServer.cs`, `LockScreenIpcServer.ServerLoopAsync`, `IsInstalledCompanion` and `HandleIncomingMessageAsync`. |
| Manual and automatic re-lock | `MainWindow.Relock_Click`, `LockScreenIpcServer.RelockAsync` / `MonitorMaintenanceAsync`, and `LockScreenStateMachine.SetConnectionState` / `TickOneSecond` in `Client/LockScreen/Services/LockScreenStateMachine.cs`. `MaintenanceAccess.Recover` reconciles an interrupted lease after restart. |
| Maintenance audit | `MaintenanceAccess.Record`, `RecordEnd`, `PendingEvents` and `Acknowledge` persist and drain the local outbox. `AgentWorkerService.RunHeartbeatLoopAsync` in `Client/Agent/Agent/AgentWorkerService.cs` calls `AgentHub.SyncMaintenanceAudit` in `Backend/Hubs/AgentHub.cs`. |
| Staging and activation | `Scripts/Deployment/Scripts/Install-ClientSuite.ps1` deploys both binaries and stages enforcement off. `InstallerService.InstallAndStartServiceAsync` in `Client/Setup/Services/InstallerService.cs` invokes that installer. `MaintenanceAccess.ConfigureEnforcement` checks that the current DPAPI credential passed local authentication and manual re-lock. `AgentWorkerService.ExecuteAsync` starts the watchdog after identity and IPC initialization. The watchdog checks `MaintenanceAccess.IsEnforcementEnabled` before launching WPF. |

The older **Ctrl + Shift + Alt + F12** shortcut and **Windows Admin Recovery** button call `MainWindow.TriggerAdminRecovery`. That action requires an already elevated Windows administrator. A standard user's **Access Denied** result gives no information about the maintenance password or the Agent pipe.

## Fresh install or upgrade in VMware

1. Take a guest snapshot. Confirm you can log in offline to the separate Windows administrator account using its password. Keep access to the VM console.
2. Compare `Get-FileHash -Algorithm SHA256 -LiteralPath <ZIP>` against the published staged-bundle hash before extracting. Use the complete extracted directory. The Setup Wizard uses the installer beside the release folders. For a fresh guest, the direct installer is the simplest entry point.
3. Open elevated PowerShell from the extracted directory and run the following. This lab uses hostname `PJN2026017`, address `192.168.29.56`, and HTTPS port `5022`. Keep the hostname for TLS certificate validation. If the guest lacks certificate trust, provision only the verified Admin certificate through the existing trust workflow.

   ```powershell
   .\Scripts\Install-ClientSuite.ps1 -ServerHost PJN2026017 -ServerPort 5022
   $agent = "$env:ProgramFiles\GamingCafe\Agent\GamingCafe.ClientAgent.exe"
   $lock = "$env:ProgramFiles\GamingCafe\LockScreen\GamingCafe.LockScreen.exe"
   Get-CimInstance Win32_Service -Filter "Name='GamingCafeClientAgent'" |
       Select-Object State, StartMode, StartName, PathName
   Get-FileHash -LiteralPath @('.\Agent\GamingCafe.ClientAgent.exe', $agent,
       '.\LockScreen\GamingCafe.LockScreen.dll', [IO.Path]::ChangeExtension($lock, '.dll'))
   ```

   Expect an automatic LocalSystem service in `Running` state, matching source/install hash pairs, and no automatically launched Lock Screen. Upgrade also stages enforcement off. Existing configuration and identity are preserved unless you explicitly request config overwrite. The staged installer has no policy-hardening option.
4. For a new guest, provision a unique 16–128 character credential. An upgrade can retain and test its provisioned credential. Verify exit code `0` and the presence of the file without opening it. Keep the credential in the authorized vault.

   ```powershell
   & $agent --provision-maintenance
   $LASTEXITCODE
   Test-Path -LiteralPath "$env:ProgramData\GamingCafe\maintenance\credential.bin"
   ```

5. Sign in to the active VMware console as the standard test user. Once a maintenance credential is provisioned the service starts the Lock Screen in the signed-in console session by itself (the setup wizard and `Install-ClientSuite.ps1 -ProvisionMaintenanceCredential` also request it with `--launch-staged-lockscreen`). Only if it does not appear, launch the installed companion manually using the full path below; this preview displays the real overlay without enabling watchdog relaunch. Verify **Agent IPC: Connected**. Agent logs under `%ProgramData%\GamingCafe\logs` should record `LockScreen Companion connected successfully via Named Pipe.`

   ```powershell
   & "$env:ProgramFiles\GamingCafe\LockScreen\GamingCafe.LockScreen.exe"
   ```

6. Test the Windows administrator recovery procedure below while the preview is visible. After the drill, start the staged service again as instructed and repeat step 5. In the preview press **Right Ctrl + Right Alt + F12**, enter an incorrect password once, verify the overlay stays locked, then wait at least two seconds and enter the correct password. If VMware captures Ctrl+Alt, change the host release hotkey under **Edit → Preferences → Hot Keys**. Verify the maintenance desktop runs with the standard user's privileges. Click **Re-lock**. Successful authenticated manual re-lock records the recovery test for that credential.
7. Stop here until persistent enforcement is approved. After approval, sign out of the standard test session and sign in as the administrator. In an elevated interactive console run the following and type `ENABLE` when prompted. A missing, unreadable or changed credential or missing re-lock proof prevents activation.

   ```powershell
   & "$env:ProgramFiles\GamingCafe\Agent\GamingCafe.ClientAgent.exe" --enable-lockscreen
   ```

8. Sign back in to the standard console session. Confirm the watchdog displays the Lock Screen and local IPC connects. Verify `Resolve-DnsName PJN2026017` resolves to the authorized server address and `Invoke-RestMethod https://PJN2026017:5022/api/health` succeeds with normal TLS validation. Verify registration, approval, authenticated Agent connectivity and a fresh heartbeat in the Admin dashboard.
9. Disconnect the virtual adapter. Verify **No Admin dashboard connection** in the password dialog and **Agent IPC: Connected** on the overlay. Authenticate with the test credential and verify manual re-lock. Unlock again and let the lease expire to verify automatic re-lock. Reboot offline, sign in as the standard user, and repeat the offline unlock. Reconnect the adapter and verify queued audit events are acknowledged by the backend when its maintenance schema and audit endpoint are deployed.

## Separately authenticated Windows administrator recovery

From VMware, send **Ctrl+Alt+Delete** to the guest. If Windows offers Switch user and the administrator desktop is accessible, sign in with the separate administrator account and use elevated PowerShell. If the companion obstructs that session or app-specific kiosk policy hides user switching, use **Power → Shift+Restart** from the Windows security or sign-in screen, then **Troubleshoot → Advanced options → Startup Settings → Restart → 4 (Safe Mode)**. Sign in as the local administrator using the Windows password and use elevated PowerShell. Keep the BitLocker recovery key available. [Microsoft Windows startup settings](https://support.microsoft.com/en-gb/windows/experience/startup-boot/windows-startup-settings)

```powershell
Set-Service -Name GamingCafeClientAgent -StartupType Disabled
$svc = Get-Service -Name GamingCafeClientAgent
if ($svc.Status -ne 'Stopped') {
    Stop-Service -Name GamingCafeClientAgent
    $svc.WaitForStatus('Stopped', [TimeSpan]::FromSeconds(15))
}
Get-Process -Name GamingCafe.LockScreen -ErrorAction SilentlyContinue | Stop-Process -Force
& "$env:ProgramFiles\GamingCafe\Agent\GamingCafe.ClientAgent.exe" --stage-lockscreen
```

Verify the Agent service is stopped and its startup is disabled before rebooting normally. If the Agent binary or staging command is damaged, keep the service disabled and rerun the staged installer from a verified bundle after Windows starts normally. If the service was never created, there is no Agent service to disable. If Windows recovery itself is unavailable in the disposable VM, restore the pre-install snapshot. Preserve the device identity, credentials, and diagnostic logs during recovery.

Once the bundle and staging command are verified, re-enable Agent service startup with `Set-Service -Name GamingCafeClientAgent -StartupType Automatic` and start it with `Start-Service GamingCafeClientAgent`. Repeat the preview and recovery verification before reactivating persistent enforcement. This procedure controls only the Gaming Café service and companion. Windows sign-in, UAC, BitLocker, Defender and firewall policy stay in effect.

## Failure behavior and acceptance record

| Scenario | Expected recovery |
| --- | --- |
| Backend unavailable, Internet disconnected, LAN disconnected | The Agent starts local IPC before attempting backend registration. A valid local identity, credential, and live pipe support offline maintenance. |
| Registration pending or rejected | Backend approval controls café access. With valid local identity and IPC, maintenance uses the local credential. |
| Service stopped or crashed, IPC disconnected | New maintenance authentication requires the service and pipe. An existing maintenance session re-locks on disconnect. Use Windows administrator recovery if IPC cannot be restored. |
| Missing or invalid identity, including `RE_ENROLLMENT_REQUIRED`, or an unreadable `agent_config.json` | A fresh unenrolled Agent may create its first identity. For an enrolled Agent the service **stays up in a degraded, locked mode**: the local IPC server and the companion watchdog start first, the overlay keeps being launched and shows that recovery is required, the Backend is not contacted, and the identity file is never rewritten. The Agent re-reads the file every 5 seconds, so a supervised repair (`Repair-AgentEnrollment.ps1` or restoring the file) takes effect without a service restart. Before this change the service ended or idled with the desktop open. |
| Missing or corrupt credential, enforcement marker or protected-storage ACL | Maintenance rejects the attempt and the workstation **stays enforced**: an existing marker, or the independent protection ledger in `HKLM\SOFTWARE\GamingCafe\ClientAgent` (written before the marker), keeps the watchdog launching the overlay even when the marker file itself is deleted, corrupt, replaced by a folder or unreadable. The overlay shows that recovery is required. Recover with the Windows administrator procedure below, or, if only the protected directory's owner/ACL is invalid, elevated `GamingCafe.ClientAgent.exe --repair-maintenance-storage` (it quarantines the credential material instead of deleting it and never turns protection off) and then provision and verify a new credential. A deliberate `--stage-lockscreen` clears both the marker and the ledger. |
| Fresh Windows, installation or upgrade failure | The installer disables existing service startup before replacing files, stages off before copying payloads, and restores automatic startup only after the updated service runs. Keep the VM snapshot and use Windows recovery if an older overlay or partial installation remains. |
| Windows restart | Staged installation stays staged. After activation the watchdog enforces from the marker or the ledger, with or without a readable credential or identity; damaged state is reported as recovery required, never as unlocked. The previous maintenance lease does not carry over. |

## Reading and repairing protection state (elevated)

| Command | Effect |
| --- | --- |
| `GamingCafe.ClientAgent.exe --protection-state` | Read-only. Prints one JSON line with `enforced`, `healthy`, `reason`, `credentialReadable`, `recoveryVerified`. Exit 0 = report printed, exit 2 = could not be determined (not elevated, or the evaluation failed). The installer shows "active" only for `healthy: true`; no answer is shown as unverified. |
| `GamingCafe.ClientAgent.exe --check-recovery-verified` | Exit 0 only when persistent enforcement is healthy or a recovery test matching the current credential is recorded. `Apply-LockScreenHardening.ps1` runs it before it writes anything. |
| `GamingCafe.ClientAgent.exe --repair-maintenance-storage` | Secures the `%ProgramData%\GamingCafe` data directory itself and the `maintenance` directory (owner Administrators, protected ACL for SYSTEM and Administrators) and moves `credential.bin`, `recovery-test.json` and `throttle.json` into `maintenance\quarantine\<timestamp>`. It does not touch the enforcement marker, the ledger or the audit outbox, so protection stays on; provision and verify a new credential afterwards. The validation covers the data directory **and** `maintenance\`; its error message names the directory and the owner or access rule that failed (before December 2026 it did not, and only `maintenance\` was repaired). |
| `GamingCafe.ClientAgent.exe --help` | Prints the supported options and exits. It never starts an Agent host. Any unknown option is rejected (exit 2), and a second Agent host is refused while the service runs (exit 3), because a second Agent with the same device identity displaces the service's server connection. |

`reason` is one of `Healthy`, `NeverEnabled`, `MarkerInvalid`, `CredentialUnavailable`, `StorageUntrusted`, `MarkerMissingLedgerPresent`, `LedgerUnreadable`.
Anything other than `Healthy` and `NeverEnabled` is **enforced but needs recovery**.

Restrictive Windows policy (Task Manager, lock workstation, change password, fast user switching, logoff) is applied only by
`Apply-LockScreenHardening.ps1`, only after `--check-recovery-verified` succeeds, and is undone by `Apply-LockScreenHardening.ps1 -Revert`
(`-Revert -ForceRemove` if the backup file is gone; it removes just those five values). `Apply-GamingPCPolicy.ps1` records the previous service
ACL and UAC values before changing them and `Restore-GamingPCPolicy.ps1` puts them back.

Interactive acceptance requires the actual VMware console. Record the guest snapshot, package and installed hashes, service state, IPC log line, successful Windows recovery drill, offline unlock, re-lock and restart results. Never record the maintenance password.

The repository solution passed 66 automated tests against a fresh disposable PostgreSQL database where needed. The suite covered 20 client, 26 backend, 12 security, and 8 integration tests. The four older test projects outside the solution reference absent projects under `src/` and could not build. The staged executables rejected redirected provisioning and activation, and the installer parsed successfully. The Windows administrator recovery drill, both installation paths in a live guest, and active offline unlock remain pending. VMware reported zero running guests during this review. Persistent enforcement has not been activated.
