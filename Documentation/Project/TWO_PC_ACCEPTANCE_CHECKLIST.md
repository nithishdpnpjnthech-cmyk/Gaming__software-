# Two-PC acceptance checklist

Status: **NOT VERIFIED**. Complete this on physical PC 1 and PC 2 after a fresh release is built.

- [ ] Record the release directory and verify every SHA256 entry before extracting artifacts.
- [ ] On PC 1, apply the migration bundle to an isolated/backed-up PostgreSQL target with `SSL Mode=VerifyFull`; confirm readiness is `Ready`.
- [ ] Create the first administrator locally with the elevated interactive command; log in to the HTTPS dashboard.
- [ ] Record PC 1 active IPv4/DNS name; generate a SAN certificate containing both; configure the HTTPS port and Private/Domain firewall rule.
- [ ] On PC 2, trust the public issuing/server certificate and prove an invalid/untrusted certificate is rejected.
- [ ] Install the Client Suite using the certificate-SAN host and correct port. Record `%ProgramData%\GamingCafe\logs` startup evidence.
- [ ] Confirm the device is PENDING; inspect its displayed identity and approve it as an administrator.
- [ ] Capture successful challenge/login, authenticated SignalR negotiation, actual WebSocket (`wss`) connection, and accepted heartbeats.
- [ ] Confirm device name, ID, approval status, agent version, connection state, `LastSeenAt`, and Online state on the dashboard.
- [ ] Disconnect PC 2 longer than `heartbeat_timeout_seconds`; confirm Offline. Reconnect and confirm reauthentication and Online recovery.
- [ ] Revoke the device; confirm current connection closure and rejected subsequent authentication.
- [ ] Restart PC 1 server; confirm PC 2 reconnects and returns Online. Restart PC 2 agent and confirm its persistent identity remains unchanged.

Attach timestamps and redacted logs for each completed check. A local simulator is not evidence of physical two-PC acceptance.
