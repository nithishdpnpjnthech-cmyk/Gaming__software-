# Gaming Cafe Management System (GCMS) – API Specification

## 1. Authentication & Security
All administrative endpoints require a valid JWT passed in the HTTP Authorization header:
```http
Authorization: Bearer <jwt-token>
```
Client Agents authenticate via public-key challenge-response to obtain a device scoped JWT Bearer token before opening WebSockets.

---

## 2. API Endpoints Reference

### 2.1 Authentication & Profile (`/api/auth`)
- `POST /api/auth/login`: Admin/Staff login.
  - Request: `{ "username": "admin", "password": "Password123!" }`
  - Response: `{ "token": "...", "expiresAtUtc": "...", "username": "...", "roles": ["ADMIN"] }`
- `POST /api/auth/challenge`: Device challenge request.
  - Request: `{ "deviceId": "...", "deviceCode": "PC-001", "certificateThumbprint": "..." }`
  - Response: `{ "challenge": "BASE64_RANDOM_NONCE", "expiresAtUtc": "..." }`
- `POST /api/auth/device-authenticate`: Authenticate device using signed challenge.
  - Request: `{ "deviceId": "...", "deviceCode": "PC-001", "certificateThumbprint": "...", "challenge": "...", "challengeSignature": "..." }`
  - Response: `{ "accessToken": "...", "expiresAtUtc": "...", "deviceId": "..." }`

### 2.2 Device Lifecycle (`/api/devices`)
- `GET /api/devices`: List all devices with live online status and telemetry.
- `GET /api/devices/{id}`: Detailed device metadata, status, credentials, interfaces.
- `POST /api/devices/register`: Register new agent from setup wizard.
  - Request: `{ "deviceCode": "PC-001", "displayName": "Station 01", "hostname": "PC-001", "hardwareFingerprintHash": "...", "agentVersion": "1.0.0", "certificateThumbprint": "...", "certificateSerialNumber": "...", "certificateSubject": "..." }`
  - Response: `{ "backendDeviceId": "UUID", "deviceCode": "PC-001", "registrationStatus": "PENDING" }`
- `GET /api/devices/{id}/approval-status?deviceCode={code}`: Poll status during enrollment.
- `POST /api/devices/{id}/approve`: Operator approves pending device.
- `POST /api/devices/{id}/reject`: Operator rejects registration.
- `POST /api/devices/{id}/revoke`: Operator revokes active device credentials.
- `PUT /api/devices/{id}/display-name`: Rename device station.

### 2.3 Device Commands (`/api/commands`)
- `POST /api/commands`: Dispatch operational command.
  - Request: `{ "deviceId": "UUID", "commandType": "LOCK", "reason": "Operator lock", "expirySeconds": 300 }`
  - Response: `{ "commandId": "UUID", "status": "DISPATCHED", "expiresAtUtc": "..." }`
- `POST /api/commands/acknowledge`: Agent reports execution result.
  - Request: `{ "commandId": "UUID", "deviceId": "UUID", "status": "SUCCEEDED", "errorMessage": null }`
- `GET /api/commands/device/{deviceId}`: Command history for a station.

### 2.4 Telemetry & Logging (`/api/logs`)
- `POST /api/logs/agent`: Agent diagnostic log ingestion.
- `GET /api/logs/audit`: Retrieve operator audit events with filtering.
- `GET /api/logs/security`: Retrieve security alert feed.

### 2.5 System Settings & Dashboard (`/api/system-settings`, `/api/dashboard`)
- `GET /api/dashboard/summary`: Summary metrics (Total, Online, Pending, Dispatched Commands).
- `GET /api/system-settings`: Full dictionary of dynamic settings.
- `PUT /api/system-settings`: Batch update configuration keys.

---

## 3. SignalR Real-Time Agent Hub (`/hubs/agent`)

The real-time hub supports bi-directional, sub-second communication between server and clients.

### Connection Requirements:
- URI: `wss://<server-ip>:5001/hubs/agent`
- Access Token: Passed via Query String `?access_token=<jwt>` (Standard SignalR protocol).
- Claims Required: `ClaimTypes.NameIdentifier` (Device UUID) and `ClaimTypes.Role` (`DeviceAgent`).

### Server-to-Client Invocations:
- `ReceiveCommand(DeviceCommandDto command)`: Agent executes allowlisted action.
- `Ping()`: Keep-alive check.

### Client-to-Server Invocations:
- `SendHeartbeat(HeartbeatDto heartbeat)`: Streams CPU, RAM, Disk, GPU, and Active User.
- `AcknowledgeCommand(CommandAckDto ack)`: Confirms command completion or failure.

## Bulk device command dispatch

`POST /api/devices/commands/dispatch-bulk` requires a JWT with the `SUPER_ADMIN` or `ADMIN` role. Send `deviceIds` (1 to 50 UUIDs), `commandType` (an existing allowed command), optional `reason`, and optional `expirySeconds` (1 to 3600, default 300). Repeated device IDs are processed once per request.

A valid request returns HTTP 200 with one result per distinct device, in input order. Each result has `deviceId`, `commandId`, `commandStatus`, and `message`. An ineligible device has a message and null command fields. Dispatch uses the existing command and audit records. The command history and agent acknowledgements report execution separately. Invalid batch input returns HTTP 400 with a message.

A batch can partially dispatch. If the response is interrupted, check command history before retrying. Repeating the request can issue new commands.
