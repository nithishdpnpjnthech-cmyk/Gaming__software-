# K01 integration contracts (J05 Layout & M03 Agent/Telemetry Handoff)

Status as of 3 December 2026: **Developer-authorized for isolated development and testing**. Formal Project Head sign-off and J05/M03 owner confirmations remain pending.

---

## 1. J05 Layout and Device Mapping Contract

**Authorization:** Human `SUPER_ADMIN`, `ADMIN`, and `STAFF` can read (`GET`). `SUPER_ADMIN` and `ADMIN` can mutate (`POST`/`PUT`/`DELETE`). Device JWTs receive `403 Forbidden` (active) or `401 Unauthorized` (revoked).

### Endpoints & Shapes (`Controllers/LayoutsController.cs`, `Services/LayoutService.cs`)

| Endpoint | Request DTO / Query | Success Response | Error / Conflict Behavior |
|---|---|---|---|
| `GET /api/layouts` | None | `200` `LayoutSummary[]` (`id`, `name`, `revision`, `updatedAtUtc`) | `401`/`403` |
| `GET /api/layouts/{id}` or `/{id}/status` | Route `id` (UUID) | `200` `LayoutDetails` (`id`, `name`, `revision`, `updatedAtUtc`, ordered `stations[]` with `id`, `name`, `x`, `y`, `width`, `height`, `deviceId`, `deviceCode`, `registrationStatus`, `isOnline`, `isMaintenance`, `desiredKioskState`, `observedKioskState`, `sessionStatus`, `available`) | `404` missing layout |
| `GET /api/layouts/{id}/available-devices` | Route `id` (UUID) | `200` `AvailableLayoutDevice[]` (`id`, `deviceCode`, `displayName`, `isOnline`) for `APPROVED` unassigned devices | `404` missing layout |
| `POST /api/layouts` | `CreateLayoutRequest` (`name`: required, trimmed, max 100) | `201` `{ id }` | `400` invalid |
| `PUT /api/layouts/{id}` | `UpdateLayoutRequest` (`name`, `revision >= 1`) | `200` `{ id }` | `404`, `409` stale revision |
| `DELETE /api/layouts/{id}?revision=N` | Query `revision >= 1` | `204` | `404`, `409` stale revision |
| `POST /api/layouts/{id}/stations` | `SaveStationRequest` (`name`: max 100, `x`: `0..100000`, `y`: `0..100000`, `width`: `0.01..100000`, `height`: `0.01..100000`, `revision >= 1`) | `201` `{ id }` | `400`, `404`, `409` duplicate station name or stale revision |
| `PUT /api/layouts/{id}/stations/{stationId}` | `SaveStationRequest` | `200` `{ id }` | `400`, `404`, `409` |
| `DELETE /api/layouts/{id}/stations/{stationId}?revision=N` | Query `revision >= 1` | `204` | `404`, `409` |
| `PUT /api/layouts/{id}/stations/{stationId}/device` | `AssignStationRequest` (`deviceId` non-empty UUID, `revision >= 1`, optional `sourceStationId` non-empty UUID for atomic move) | `204` | `400` empty GUID, `404` missing layout/station/device, `409` stale revision, ineligible/revoked device, occupied target, or mismatched `sourceStationId` |
| `DELETE /api/layouts/{id}/stations/{stationId}/device?revision=N` | Query `revision >= 1` | `204` | `404`, `409` |

### J05 Persistence & Event Rules
- PostgreSQL constraints: `pc_stations.device_id` nullable FK `ON DELETE RESTRICT`, `UNIQUE (layout_id, name)`, `UNIQUE (device_id)`, `pc_layouts` cascade-deletes stations.
- Offline and revoked devices retain existing station mappings; revoked devices report `available = false` and cannot receive new mappings (`409`). Administrators can unassign them.
- Atomic moves update source and target stations (and increment both layout revisions if cross-layout) inside one `DeviceWriteTransaction`, write `AuditLog`, and enqueue durable `LAYOUT_CHANGED` (`LayoutChanged`) to `AdminDashboard`.
- **J05 Owner Review Pending:** Confirm coordinate bounds (`0..100000`, size `0.01..100000`), route shapes, and `LayoutChanged` refresh workflow before shared deployment.

---

## 2. M03 Agent, Telemetry & Device State Handoff

### Request & Response DTOs (`GamingCafe.Shared.DTOs`)

| Surface | Request DTO / Parameters | Response DTO / Return | Validation & Rules |
|---|---|---|---|
| `POST /api/devices/register` | `DeviceRegistrationRequestDto` (`deviceCode`, `displayName`, `hostname`, `hardwareFingerprintHash`, `agentVersion`, `certificateThumbprint`, `certificateSerialNumber`, `certificateSubject`, `publicKeyPem`, `networkInterfaces[]`) | `DeviceRegistrationResponseDto` (`backendDeviceId`, `deviceCode`, `registrationStatus`, `message`) | Rate-limited, 32 KB limit. `certificateThumbprint` = 64 hex chars; `deviceCode` <= 50; `displayName` <= 100; NICs <= 128; valid MAC/IP/CIDR; no `\0`. Bound/revoked identity returns `409`. |
| `GET /api/devices/status/poll` | `deviceId`, `deviceCode` | `DeviceApprovalStatusDto` | Returns registration & credential status. |
| `POST /api/auth/device/challenge` | `DeviceAuthChallengeRequestDto` | `DeviceAuthChallengeResponseDto` (`challenge`, `expiresAtUtc`) or `401` | Requires `APPROVED` device + `ACTIVE` unexpired credential. |
| `POST /api/auth/device/login` | `DeviceAuthRequestDto` (Base64 DER X.509 cert + hex RSA PKCS#1 SHA-256 signature) | `DeviceAuthResponseDto` (JWT Bearer) or `401` | Verifies challenge + certificate thumbprint + signature. |
| `SendHeartbeat` (SignalR `Device`) | `HeartbeatDto` (`deviceId`, `connectionId`, `sequenceNumber`, `agentVersion`, `powerState`, `maintenanceExpiresAtUtc`, `cpuUsagePercent`, `ramUsagePercent`, `diskUsagePercent`, `gpuName`, `gpuUsagePercent`, `activeWindowsUser`, `networkInterfaces[]`) | `HeartbeatAckDto` (`accepted`, `status`: `ACCEPTED`, `UNAUTHORIZED`, `INVALID`, `INVALID_SEQUENCE`, `STALE_SEQUENCE`, `sequenceNumber`, `serverTimestampUtc`) | `powerState` in `ON/SLEEP/HIBERNATE/SHUTDOWN/UNKNOWN`. Percentages must be `null` or finite `0..100` (`NaN`/`Infinity` rejected). `sequenceNumber > 0`, monotonic per connection, `connectionId == Context.ConnectionId == device_status.observation_epoch`, `receivedAt > last_seen_at`. |
| `ReportKioskState` (SignalR `Device`) | `observedState` (`LOCKED`, `UNLOCKED`, `TRANSITIONING`, `ERROR`, `UNKNOWN`) | `Task` | Epoch-checked; updates `observed_kiosk_state` and `kiosk_state_updated_at_utc` without altering `last_seen_at`. |
| `SyncMaintenanceAudit` (SignalR `Device`) | `MaintenanceAuditEvent[]` (max 12) | `bool` | Idempotent `ON CONFLICT (device_id, event_id) DO NOTHING`; derives device identity from authenticated JWT. |
| `PATCH /api/devices/{id}/maintenance` | `MaintenanceModeRequest` (`isMaintenance`, `reason`, optional `durationMinutes` `1..240`) | `200` `{ id, isMaintenance, reason }` | `SUPER_ADMIN`/`ADMIN` only. Server UTC sets `maintenance_until_utc`. |
| `GET /api/devices/{id}` | Route `id` (UUID) | Device detail + `telemetry` (`receivedAtUtc`, `isStale`, `freshnessSeconds`, `lastObservation`) | Human read role (`SUPER_ADMIN`, `ADMIN`, `STAFF`). |

### Sequence, Freshness & Event Guarantees
- **Cadence & Timeout:** Agent targets 5-second heartbeat cadence (±500 ms jitter). Approved target connectivity timeout is `15` seconds (`heartbeat_timeout_seconds`, source DB currently `90`s pending authorization).
- **Telemetry Freshness:** Controlled independently by `Telemetry:FreshnessSeconds` (default `15`s). `isStale` is computed from `device_telemetry.received_at_utc` vs server UTC. Joining SignalR or invalid/stale heartbeats never refresh `last_seen_at` or overwrite `device_telemetry`.
- **Null Sensors:** Unsupported/unavailable sensor values (`null` CPU/RAM/Disk/GPU) are preserved as `null` in `device_telemetry.payload`.
- **Events:** `HeartbeatReceived` (live dashboard telemetry), `DeviceStatusChanged` (durable outbox on online/offline/registration transitions), `DeviceMaintenanceChanged` (durable outbox to `AdminDashboard` and `device_{id}`), `KioskStateUpdated` (durable outbox to `AdminDashboard`), `DeviceRevoked` (direct push to active device connections before abort).
- **M03 Owner Review Pending:** Confirm physical rollout order, UI rendering of `isStale` historical telemetry, additional sensor fields (e.g. temperatures, not yet in `HeartbeatDto`), local maintenance expiry behavior, and designated physical test station.
