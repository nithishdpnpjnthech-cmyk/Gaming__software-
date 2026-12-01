# Gaming Cafe Management System — Deployment Assets

This directory contains source-controlled deployment, firewall, hardening, and configuration template files:

From the repository root, install the admin dependencies with `npm ci --prefix frontend/GamingCafeAdmin` and set the admin API URL before publishing. Build a staged Windows x64 release with:

```powershell
.\Deployment\Scripts\Publish-GamingCafe.ps1 -OutputDirectory .local/release
```

The staging directory contains the API, React assets, Agent, Lock Screen, Setup Wizard, database scripts, and installation scripts. The Wizard embeds the Agent. Use the staged `Scripts/Install-ClientSuite.ps1` to install the Agent and Lock Screen together.

- `Firewall/` — `Configure-Firewall.ps1`, `Remove-Firewall.ps1`, `Test-Connectivity.ps1`
- `Scripts/` — `Install-Server.ps1`, `Start-Server.ps1`, `Stop-Server.ps1`, `Install-ClientSuite.ps1`, `Uninstall-ClientSuite.ps1`, `Apply-LockScreenHardening.ps1`, `Apply-GamingPCPolicy.ps1`, `Restore-GamingPCPolicy.ps1`, `Set-UsbPeripheralPolicy.ps1`
- `Templates/` — `appsettings.template.json`, `agent_config.template.json`

> **Note:** Compiled binaries and installers (`Release/`) are excluded from Git tracking and should be distributed via **GitHub Releases** or artifact storage.
