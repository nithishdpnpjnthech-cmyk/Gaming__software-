# Production readiness report

December 1, 2026. **Production acceptance remains blocked.** The staged package passed trusted HTTPS, WSS, device proof of possession and PostgreSQL TLS on loopback. The deployment network and installed Windows workstation workflow remain unverified.

| Area | Result | Evidence |
| --- | --- | --- |
| .NET restore/build | PASS | The cached package source restored and built all five application/library and four test projects with zero warnings and errors. Direct NuGet.org restore was unavailable in the sandbox. |
| Existing and added automated cases | PASS | API 21, Agent/Lock Screen 11, integration 7 including real PostgreSQL cases, security 12. Total 51 passed, zero failed or skipped. Device proof coverage included valid, invalid and wrong-key signatures, expiry, reuse, stale replay, revoked and mismatched identity, and denial before approval. |
| Frontend TypeScript and Vite build | PASS | Both HTML entry points built. Existing SignalR annotation and bundle-size warnings remain. No lint command was declared. |
| Restored local dashboard login | PASS | Removed a stale local API override to HTTP port 5022. Edge confirmed same-origin Vite login to the loopback API on 5268 and connected live updates against the isolated database. |
| Windows x64 publish | PASS | Self-contained Server, Agent, Lock Screen and Setup published, plus frontend assets and deployment scripts. The staged package under .local/lan-20261201/production-release excludes production secrets. |
| Published HTTPS and WSS | PASS | A test CA issued a localhost SAN leaf. Trusted HTTPS, hostname mismatch, plaintext rejection, staff JWT login, both frontend entry points, and an authenticated admin WSS handshake passed on loopback. Enrollment, denial before approval, RSA proof, denial of a reused challenge, and device-protocol WSS heartbeat passed against the package. No bearer query strings appeared in the observed server console log. The Windows sandbox reset Schannel handshakes, so the successful checks ran outside that restriction with the disposable database and local CA. |
| PostgreSQL TLS | PASS (isolated) | Npgsql used SSL Mode=VerifyFull with the test CA. PostgreSQL reported two TLS-enabled API connections. A separate psql VerifyFull attempt rejected the server's IP because the SAN listed only the DNS name. The production listener, chosen role and SCRAM policy still require deployment verification. |
| Installed service, setup and interactive IPC | BLOCKED | Requires an administrator-managed disposable workstation and a standard console account. Same-account IPC tests and x64 package build passed. |
| Enterprise CA, firewall, recovery and separate LAN clients | BLOCKED | Requires deployment infrastructure and separate Windows hosts. Exact steps are included in the acceptance report. |

Code changes are in backend startup, device authorization and the existing hub; shared device DTOs; Agent configuration, identity, worker and pipe server; Setup identity logic; frontend API and Vite configuration; release, firewall diagnostic and installer scripts; and the integration tests. The existing functional test fixes and SQL schema were preserved. No existing database was modified and no changes were committed or pushed.

The frontend's production HTML was verified over HTTPS, and the production hub was verified with a certificate-validating protocol client. The complete production browser workflow and multiple installed Agents require the deployment lab.

- [Production audit](ProductionReadinessAudit.md)
- [TLS certificate commands](TLSCertificateSetup.md)
- [LAN deployment and local development](LANDeploymentGuide.md)
- [Agent installation](ClientAgentInstallationGuide.md)
- [Secrets and environment](EnvironmentAndSecrets.md)
- [Security changes and controlled legacy cutover](SecurityHardeningReport.md)
- [Multi-PC acceptance procedure](MultiPCAcceptanceTestReport.md)
