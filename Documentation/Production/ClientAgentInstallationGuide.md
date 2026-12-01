# Client Agent installation

On each workstation, first install the CA trust as described in [TLS certificate setup](TLSCertificateSetup.md). Copy the published package locally, verify hashes and run elevated PowerShell. Use the same package on each machine and enroll each separately. The existing configuration is `%ProgramData%\GamingCafe\agent_config.json`. The existing `identity.bin` holds machine-protected identity and must stay on its originating PC.

~~~powershell
Set-Location C:\Deployment\GamingCafe
$ServerName = Read-Host 'Server DNS name'
.\Scripts\Install-ClientSuite.ps1 -ServerHost $ServerName -ServerPort 5022 -UseHttps
Get-Service GamingCafeClientAgent
~~~

For an existing installation, the installer preserves the existing config by default. To change the backend address, edit that file as an administrator, set `UseHttps` to true, and restart the service. Keep `BackendDeviceId` when changing the address of the same backend. Clear it as part of a supervised re-enrollment when moving to a different backend.

~~~powershell
$configPath = Join-Path $env:ProgramData 'GamingCafe\agent_config.json'
$cfg = Get-Content -LiteralPath $configPath -Raw | ConvertFrom-Json
$cfg.ServerHost = Read-Host 'New server DNS name or IP in the certificate SAN'
$cfg.ServerPort = 5022
$cfg.UseHttps = $true
$cfg | ConvertTo-Json -Depth 6 | Set-Content -LiteralPath $configPath -Encoding UTF8
Restart-Service GamingCafeClientAgent
Get-Service GamingCafeClientAgent
~~~

Open the operations console and approve the expected station after verifying its device code and certificate fingerprint locally through the Setup Wizard or enrollment records. Sign in as the gaming user. Verify the Lock Screen starts in the active console session and the Agent remains in Session 0. Setup is an alternate enrollment and Agent installer. Use the Client Suite for the installed Lock Screen. Check the service state after reboot and inspect local redacted logs under `%ProgramData%\GamingCafe\logs`.

See the controlled re-enrollment procedure in the [security report](SecurityHardeningReport.md) for older credentials and key rotation. Never distribute an existing identity file with images or packages.
