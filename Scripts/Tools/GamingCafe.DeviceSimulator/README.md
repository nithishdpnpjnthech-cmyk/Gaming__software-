# GamingCafe Device Simulator (`Scripts/Tools/GamingCafe.DeviceSimulator`)

Standalone multi-device simulator that exercises the real GCMS device onboarding, RSA-PSS challenge-response authentication, SignalR `/hubs/agent` WebSocket connection, monotonic heartbeat sequencing, and server acknowledgement protocol.

## Usage

```powershell
dotnet run --project .\Scripts\Tools\GamingCafe.DeviceSimulator\GamingCafe.DeviceSimulator.csproj -- `
  --server http://127.0.0.1:5022 `
  --devices 3 `
  --prefix SIM-PC `
  --interval 5 `
  --admin-user <ADMIN_USERNAME> `
  --admin-pass <ADMIN_PASSWORD> `
  --run-seconds 20
```

## Scenarios (`--scenario`)

- `standard` — Connects `--devices` simulated PCs (e.g. 1, 3, 10) and sends periodic heartbeats with ACK validation.
- `disconnect-reconnect` — Sends a heartbeat, simulates graceful disconnect + reconnect, and verifies sequence continuity.
- `duplicate` — Sends a duplicate sequence number and verifies server `DUPLICATE` rejection.
- `timeout` — Stops sending heartbeats so `DeviceTimeoutBackgroundService` marks the station offline.
- `invalid-auth` — Submits an invalid RSA signature and verifies HTTP `401 Unauthorized`.
