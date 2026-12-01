# Agent installation

Follow the existing [Client Agent installation guide](ClientAgentInstallationGuide.md) for Windows trust, configuration, install and service restart commands. On a disposable or approved gaming PC, run elevated PowerShell from the published release directory.

~~~powershell
$ServerName = Read-Host 'Server DNS name on the TLS certificate'
.\Scripts\Install-ClientSuite.ps1 -ServerHost $ServerName -ServerPort 5022 -UseHttps
Get-Service GamingCafeClientAgent
~~~

Verify trusted HTTPS, approve this PC's own fingerprint in the operations console and confirm its first heartbeat. See [multi-PC tests](MultiPCAcceptanceTests.md) for acceptance criteria.
