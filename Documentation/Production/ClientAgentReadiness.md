# Client Agent readiness

The existing `%ProgramData%\GamingCafe\agent_config.json` sets ServerHost, ServerPort and UseHttps. DPAPI protects the machine identity in its existing identity file. The Agent uses the approved RSA challenge flow and the existing `/hubs/agent` hub. See [installation](AgentInstallationGuide.md) for trusted TLS and the installer commands.

The Agent and Lock Screen test project was run. The Client Agent service and Lock Screen were not launched during this pass. Installed startup, reconnect, duplicate sessions, cross-session IPC, upgrade and restart require the Windows acceptance lab.
