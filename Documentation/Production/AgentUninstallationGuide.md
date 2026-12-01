# Agent uninstallation

Run from the published release folder in elevated PowerShell on the maintenance workstation.

~~~powershell
Get-Service GamingCafeClientAgent
.\Scripts\Uninstall-ClientSuite.ps1 -KeepConfig
Get-Service GamingCafeClientAgent -ErrorAction SilentlyContinue
~~~

The script stops and removes the service, companion, installed files and client firewall rule. With `-KeepConfig`, it retains the ProgramData configuration and local identity for reinstallation on that PC. Omitting `-KeepConfig` deletes that local data directory and requires re-enrollment. Use `-RevertHardening` only after reviewing the workstation policy changes. Test on a disposable workstation before rollout. No uninstall was executed in this pass.
