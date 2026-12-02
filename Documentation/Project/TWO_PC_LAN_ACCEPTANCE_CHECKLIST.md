# Two-PC LAN acceptance checklist

Mark each item with date, operator, PC name, and evidence. A local simulation is not two-PC acceptance.

- [ ] PC 1: PostgreSQL database is new/isolated or backed up; explicit EF migration bundle completed; `notification_outbox`, maintenance columns, required tables, indexes, and `__EFMigrationsHistory` verified.
- [ ] PC 1: first administrator provisioned from an elevated local interactive console; no seed credential used.
- [ ] PC 1: `ipconfig` LAN IPv4 and DNS name recorded; server certificate SAN contains both; firewall allows only required Private/Domain LAN traffic.
- [ ] PC 2: issuing/root certificate is trusted in Local Computer; HTTPS hostname validation succeeds and an intentionally invalid/untrusted certificate is rejected.
- [ ] PC 2: Client Agent and Lock Screen installed; server address uses the certificate SAN host; agent starts and shows Pending.
- [ ] PC 1: administrator verifies identity and approves the pending device.
- [ ] PC 2: signed challenge/login completes; authenticated HTTPS API and SignalR negotiation succeed; actual WSS upgrade is confirmed from agent/server logs.
- [ ] PC 1/2: accepted heartbeat and Online state observed; open/close duplicate connections without a false Offline transition.
- [ ] PC 2: interrupt network beyond timeout and restore it; Offline then authenticated recovery/Online observed.
- [ ] PC 1: revoke the device; current agent locks/closes and subsequent authentication fails.
- [ ] PC 1: restart server; device re-authenticates/reconnects and heartbeats recover.
- [ ] Release checksums verified; no development settings or `02_seeds.sql` in package.

Current acceptance result: **NOT VERIFIED** — two physical PCs were not available in this workspace.
