# Heartbeat and connection test report

Status: **FIXED AND AUTOMATED-TESTED** for local tracker behavior. Live WSS heartbeat transport is **NOT VERIFIED** until the release is run with a trusted certificate and an approved agent.

`DeviceConnectionTracker` is concurrency-safe and maps each SignalR connection ID to a device ID. It accepts multiple devices and multiple connections for one device, removes individual disconnected IDs, and does not use disconnect events to declare a device offline. Online/offline is derived from persisted `device_status.last_seen_at` heartbeats, so a remaining connection or a server restart cannot create a false offline state.

Automated tests cover simultaneous connections, duplicate connection IDs, disconnect ordering, concurrent removal/stale cleanup, restart-empty local state, out-of-order heartbeats, revoked-device rejection, and expired-credential abort. The revocation endpoint also sends `DeviceRevoked` to locally tracked current agent connections; current agents lock and close, while any older agent is denied and aborted on its next authenticated hub call.

Deployment model: one active API process. The tracker is intentionally process-local and is not the source of presence truth. PostgreSQL heartbeats provide restart recovery. Scale-out requires a reviewed shared SignalR backplane and coordinated revocation delivery before it is supported.

Live test procedure: run `GamingCafe.DeviceSimulator` only with `--server https://<SAN-host>:<port>` and a trusted issuing certificate. It now forces `HttpTransportType.WebSockets`, so `SignalR connected` can be recorded as an actual WSS upgrade rather than a negotiate/long-poll fallback. Capture an accepted heartbeat, open a second connection for the same device, close them in either order, verify no offline event until heartbeat expiry, revoke the credential, and verify WSS closure plus rejected re-login. Repeat after an API restart. Record certificate thumbprint and timestamps, not secrets.
