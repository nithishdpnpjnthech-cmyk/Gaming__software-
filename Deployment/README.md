# Gaming Cafe Management System — Deployment Assets

This directory contains source-controlled deployment, firewall, hardening, and configuration template files:

- `Firewall/` — `Configure-Firewall.ps1`, `Remove-Firewall.ps1`, `Test-Connectivity.ps1`
- `Scripts/` — `Install-Server.ps1`, `Start-Server.ps1`, `Stop-Server.ps1`, `Install-ClientSuite.ps1`, `Uninstall-ClientSuite.ps1`, `Apply-LockScreenHardening.ps1`, `Apply-GamingPCPolicy.ps1`, `Restore-GamingPCPolicy.ps1`, `Set-UsbPeripheralPolicy.ps1`
- `Templates/` — `appsettings.template.json`, `agent_config.template.json`

> **Note:** Compiled binaries and installers (`Release/`) are excluded from Git tracking and should be distributed via **GitHub Releases** or artifact storage.
