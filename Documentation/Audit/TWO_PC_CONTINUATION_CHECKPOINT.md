# Two-PC implementation checkpoint (2026-12-02)

This is an incomplete release candidate, not an accepted production release. The original development database and existing Release/GamingCafe were not modified by this work.

## Work completed in this pass

- The agent closes failed connections, rechecks approval and performs a fresh challenge authentication before reconnecting. Token renewal now causes a new connection so the new principal takes effect. Connection-start exceptions use capped exponential retry with jitter.
- The timeout service emits a timeout even if the last connection log was a disconnect. A disconnect does not itself establish that all connections for a device have ended.
- LAN certificate SAN generation uses PowerShell's text extension syntax. Server setup and startup scripts use the packaged directory layout and accept a LocalMachine certificate selection.
- The release builder now creates a timestamped output directory by default, refuses reuse, checks for a .NET 10 SDK before creating output, publishes the Setup Wizard with the just-published Agent payload, validates the actual Setup artifact name/x64 PE architecture, packages the Agent template, and verifies generated checksums. It excludes development seeds/settings.
- No new binaries were published in this pass because the current environment has only the .NET 8 runtime and no SDK. The prior candidate remains only a historical candidate; it has not been installed or run on two PCs.

## Verification and limitations

The solution built successfully and all 76 solution tests passed after the final timeout adjustment; frontend tests passed (2 tests), and the frontend production build succeeded. Solution tests use in-memory databases and do not prove LAN, PostgreSQL, TLS or WebSocket behavior. A concurrent rebuild and publish conflicted on a shared PDB; the subsequent sequential test run passed.

Not verified: actual executable startup, certificate creation/trust and binding, migrations on an isolated PostgreSQL instance, WebSocket upgrade, two independent identities over a live connection, failure recovery, or physical two-PC acceptance. The server package cannot yet be considered installable until it is built and those gates pass. The excluded development seed must not be used as a production bootstrap. Health now reports the tracker connection count; dashboard online state uses the validated heartbeat-timeout setting, and status-change timestamps no longer advance with every heartbeat. The existing challenge signature uses RSA PKCS#1 SHA-256; do not unilaterally change either side without coordinated compatibility and replay tests.

## Next actions

1. Install .NET 10 SDK on the controlled build host, build/test the solution, and publish a fresh release with the updated builder.
2. Apply the generated migration bundle to a reviewed, isolated PostgreSQL database; validate VerifyFull PostgreSQL TLS, schema, readiness, backup and restore.
3. Run a live TLS SignalR WebSocket integration test with two separately persisted identities, approval, replay rejection, heartbeats, revocation, restart and reconnection. Then run the actual two-PC acceptance checklist.
4. Render and visually inspect the generated Word guide on a host with the document toolchain before customer delivery.
5. Only label the release production-ready after all blockers are resolved.
