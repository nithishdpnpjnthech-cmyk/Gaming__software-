# Production readiness audit

December 1, 2026. Baseline before hardening.

| Component | Existing implementation and gap |
| --- | --- |
| API and database | ASP.NET Core 10 with Npgsql, EF mappings and versioned SQL bootstrap. Kestrel defaults to a LAN-wide HTTP listener. PostgreSQL credentials and JWT signing key come through configuration. Production installation and backup/restore acceptance remain unverified. |
| Frontend | Vite staff dashboard and operations console share an Axios base URL and SignalR hub. The base defaults to an HTTP localhost address. Browser-local operational modules coexist with real API-backed devices, sessions and customers. |
| Agent and Setup | Worker, Windows service and WPF wizard use the existing ProgramData agent_config.json and separate DPAPI-protected identity.bin. The configured host and port drive REST and SignalR. Setup defaults to HTTP. |
| Authentication | Staff JWTs and role policies are already implemented. Devices enroll pending approval and use expiring challenges, but the key used in authentication is a public thumbprint. The existing identity record stores only the public certificate, and the credential table stores a thumbprint. |
| SignalR | Existing hub at /hubs/agent supports staff and device clients, lifecycle messages, heartbeat, commands and extension requests. HTTP URLs result in insecure transport. |
| Lock Screen | WPF companion launched into the interactive session and connected to the Agent over a named pipe. Same-account IPC passed earlier tests. Cross-session enforcement remains a deployment acceptance item. |
| Deployment | Windows publish, firewall, installer and scripts exist. Current server template advertises HTTP. Connectivity script offers a TLS validation bypass and HTTP fallback. |
| Evidence | Four xUnit projects and previous isolated PostgreSQL, HTTP and browser runs. Three input-handling defects were already fixed. Multi-host LAN and elevated Windows service tests remain outstanding. |

Production requires trusted TLS with a stable DNS name, restricted firewall, loopback database networking, proof of possession for approved device keys, a documented cutover for older identities, and separate workstation acceptance.
