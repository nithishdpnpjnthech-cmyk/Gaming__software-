# Backend discovery

The source is in `backend/GamingCafeApi`, with the Windows agent in `client/GamingCafeClientAgent`, SQL in `Database/Scripts`, deployment scripts in `Deployment/Scripts`, and API notes in `Documentation`. There is no `RC1/RC1/Server` directory in this checkout.

- C# and ASP.NET Core 10. EF Core uses PostgreSQL via Npgsql and `ConnectionStrings:DefaultConnection`, supplied through configuration including user secrets or environment variables (`backend/GamingCafeApi/Program.cs:63,89`). Database setup uses numbered SQL scripts.
- JWT bearer authentication. Administrative roles are `SUPER_ADMIN`, `ADMIN`, and `STAFF`. Agent JWTs use the `Device` role. Controllers use role attributes and the hub checks authenticated claims (`Program.cs:141`, `Controllers/DeviceControllers.cs:50,146,355`, `Hubs/AgentHub.cs:41`, paths relative to the API project).
- Real-time communication uses SignalR at `/hubs/agent`. No SSE endpoint was found. The device hub supports heartbeat, acknowledgement, log forwarding, and extension requests. Dashboard push includes device connection, disconnection, heartbeat, acknowledgement, and extension request events.
- Controller errors commonly use JSON `{ "message": "..." }`. ASP.NET Core handles model-validation problems and authentication responses. Unexpected exceptions use `{ status, message, correlationId }` (`Middleware/ExceptionHandlingMiddleware.cs:22`).
- `GamingCafe.slnx` selects the xUnit API, client, integration, and security projects. Tests use EF Core InMemory where appropriate, with separate PostgreSQL integration coverage.
- The Windows agent builds its URL from its configured host, port and HTTPS setting. The deployment template uses HTTPS and port 5022. It sends enrollment to `POST /api/devices/register`, polls `GET /api/devices/status/poll`, signs the server challenge, and exchanges it at `POST /api/auth/device/login` for a scoped JWT. It supplies the token to SignalR, listens for `ReceiveCommand`, and invokes `AcknowledgeCommand` and `SendHeartbeat` (`client/GamingCafeClientAgent/Communication/ApiClient.cs:50,67,87,104`, `client/GamingCafeClientAgent/Agent/AgentWorkerService.cs:275,283,289,420`).
- Discovery searched source, SQL, deployment, tests, and documentation for device, client, agent, station, PC, machine, approve, approval, pending, register, command, remote, lock, unlock, shutdown, restart, wake, heartbeat, socket, and WS. `Documentation/API.md` describes several outdated paths. The inventory below is based on route attributes and runtime mappings.

## Capability matrix

Evidence paths beginning with Controllers, Hubs, Services, or Program.cs are relative to `backend/GamingCafeApi`. This table records the baseline.

| Capability | Existing route(s) | Status | Evidence (file:line) | Action |
| --- | --- | --- | --- | --- |
| List devices | GET /api/devices | exists | Controllers/DeviceControllers.cs:51 | reuse |
| Get device | GET /api/devices/{id} | exists | Controllers/DeviceControllers.cs:96 | reuse |
| Register device | POST /api/devices/register | exists | Controllers/DeviceControllers.cs:31 | reuse |
| Pending devices | GET /api/devices/approvals/pending | exists | Controllers/DeviceControllers.cs:172 | reuse |
| Approve | POST /api/devices/approvals/{id}/approve | exists | Controllers/DeviceControllers.cs:197 | reuse |
| Reject | POST /api/devices/approvals/{id}/reject | exists | Controllers/DeviceControllers.cs:210 | reuse |
| Revoke | POST /api/devices/approvals/{id}/revoke | exists | Controllers/DeviceControllers.cs:223 | reuse |
| Rename/assign station | PATCH /api/devices/{id}/display-name | partial | Controllers/DeviceControllers.cs:147, Database/Scripts/01_schema.sql:72 | reuse rename. Assignment needs a defined station identifier and relationship. |
| Delete device | None | missing | Controllers/DeviceControllers.cs:20–158, Database/Scripts/01_schema.sql:72–185 | create after approval for deletion and dependent record handling |
| Heartbeat/status | GET /api/devices/status/poll, SignalR SendHeartbeat | exists | Controllers/DeviceControllers.cs:247, Hubs/AgentHub.cs:183 | reuse |
| Send command | POST /api/devices/commands/dispatch | exists | Controllers/DeviceControllers.cs:305 | reuse |
| Bulk command | None | missing | Controllers/DeviceControllers.cs:292–367 | create using the existing dispatch service |
| List command history | GET /api/devices/commands/{deviceId} | exists | Controllers/DeviceControllers.cs:335 | reuse |
| Cancel command | None | missing | Services/Services.cs:586–655, Hubs/AgentHub.cs:108–127 | create when a cancellation contract is defined. Dispatch can deliver commands immediately and the agent has no cancellation message. |
| Agent command acknowledgement | POST /api/devices/commands/ack, SignalR AcknowledgeCommand | exists | Controllers/DeviceControllers.cs:356, Hubs/AgentHub.cs:257 | reuse |
| Realtime dashboard push | SignalR /hubs/agent | exists | Program.cs:264, Hubs/AgentHub.cs:100,158,241,277,340 | reuse |
| Audit log | GET /api/devices/logs/audit | exists | Controllers/DeviceControllers.cs:397 | reuse |
| Role guard | Controller and hub authorization attributes | exists | Controllers/DeviceControllers.cs:50,146,355, Hubs/AgentHub.cs:18,182 | reuse |

## Existing route inventory

| Method | Path | Handler source |
| --- | --- | --- |
| POST | /api/auth/login | backend/GamingCafeApi/Controllers/AuthControllers.cs:31 |
| POST | /api/auth/device/challenge | backend/GamingCafeApi/Controllers/AuthControllers.cs:56 |
| POST | /api/auth/device/login | backend/GamingCafeApi/Controllers/AuthControllers.cs:67 |
| GET | /api/auth/me | backend/GamingCafeApi/Controllers/AuthControllers.cs:78 |
| GET | /api/users | backend/GamingCafeApi/Controllers/AuthControllers.cs:102 |
| POST | /api/users | backend/GamingCafeApi/Controllers/AuthControllers.cs:126 |
| PUT | /api/users/{id:guid}/status | backend/GamingCafeApi/Controllers/AuthControllers.cs:160 |
| GET | /api/roles | backend/GamingCafeApi/Controllers/AuthControllers.cs:182 |
| GET | /api/permissions | backend/GamingCafeApi/Controllers/AuthControllers.cs:210 |
| GET | /api/customers | backend/GamingCafeApi/Controllers/customerController.cs:16 |
| POST | /api/customers | backend/GamingCafeApi/Controllers/customerController.cs:21 |
| PUT | /api/customers/{id:guid} | backend/GamingCafeApi/Controllers/customerController.cs:26 |
| GET | /api/customers/{id:guid}/sessions | backend/GamingCafeApi/Controllers/customerController.cs:31 |
| POST | /api/devices/register | backend/GamingCafeApi/Controllers/DeviceControllers.cs:31 |
| GET | /api/devices | backend/GamingCafeApi/Controllers/DeviceControllers.cs:51 |
| GET | /api/devices/{id:guid} | backend/GamingCafeApi/Controllers/DeviceControllers.cs:96 |
| PATCH | /api/devices/{id:guid}/display-name | backend/GamingCafeApi/Controllers/DeviceControllers.cs:147 |
| GET | /api/devices/approvals/pending | backend/GamingCafeApi/Controllers/DeviceControllers.cs:172 |
| POST | /api/devices/approvals/{id:guid}/approve | backend/GamingCafeApi/Controllers/DeviceControllers.cs:197 |
| POST | /api/devices/approvals/{id:guid}/reject | backend/GamingCafeApi/Controllers/DeviceControllers.cs:210 |
| POST | /api/devices/approvals/{id:guid}/revoke | backend/GamingCafeApi/Controllers/DeviceControllers.cs:223 |
| GET | /api/devices/status/poll | backend/GamingCafeApi/Controllers/DeviceControllers.cs:247 |
| GET | /api/devices/credentials/{deviceId:guid} | backend/GamingCafeApi/Controllers/DeviceControllers.cs:266 |
| POST | /api/devices/commands/dispatch | backend/GamingCafeApi/Controllers/DeviceControllers.cs:305 |
| GET | /api/devices/commands/{deviceId:guid} | backend/GamingCafeApi/Controllers/DeviceControllers.cs:335 |
| POST | /api/devices/commands/ack | backend/GamingCafeApi/Controllers/DeviceControllers.cs:356 |
| GET | /api/devices/logs/agent/{deviceId:guid} | backend/GamingCafeApi/Controllers/DeviceControllers.cs:377 |
| GET | /api/devices/logs/audit | backend/GamingCafeApi/Controllers/DeviceControllers.cs:397 |
| GET | /api/devices/logs/security | backend/GamingCafeApi/Controllers/DeviceControllers.cs:415 |
| GET | /api/settings | backend/GamingCafeApi/Controllers/DeviceControllers.cs:440 |
| PUT | /api/settings/{key} | backend/GamingCafeApi/Controllers/DeviceControllers.cs:448 |
| GET | /api/dashboard | backend/GamingCafeApi/Controllers/DeviceControllers.cs:473 |
| GET | /api/dashboard/session-payments | backend/GamingCafeApi/Controllers/DeviceControllers.cs:480 |
| GET | /api/health | backend/GamingCafeApi/Controllers/DeviceControllers.cs:503 |
| POST | /api/sessions/start | backend/GamingCafeApi/Controllers/SessionsController.cs:31 |
| GET | /api/sessions | backend/GamingCafeApi/Controllers/SessionsController.cs:50 |
| GET | /api/sessions/active | backend/GamingCafeApi/Controllers/SessionsController.cs:57 |
| GET | /api/sessions/{id:guid} | backend/GamingCafeApi/Controllers/SessionsController.cs:64 |
| GET | /api/sessions/device/{deviceId:guid}/active | backend/GamingCafeApi/Controllers/SessionsController.cs:72 |
| POST | /api/sessions/{id:guid}/pause | backend/GamingCafeApi/Controllers/SessionsController.cs:80 |
| POST | /api/sessions/{id:guid}/resume | backend/GamingCafeApi/Controllers/SessionsController.cs:99 |
| POST | /api/sessions/{id:guid}/extend | backend/GamingCafeApi/Controllers/SessionsController.cs:118 |
| POST | /api/sessions/{id:guid}/end | backend/GamingCafeApi/Controllers/SessionsController.cs:137 |
| POST | /api/sessions/{id:guid}/cancel | backend/GamingCafeApi/Controllers/SessionsController.cs:153 |
| POST | /api/sessions/{id:guid}/discount | backend/GamingCafeApi/Controllers/SessionsController.cs:173 |
| GET | /api/sessions/rates | backend/GamingCafeApi/Controllers/SessionsController.cs:196 |
| GET | /api/sessions/{id:guid}/events | backend/GamingCafeApi/Controllers/SessionsController.cs:203 |
| GET | /api/sessions/packages | backend/GamingCafeApi/Controllers/SessionsController.cs:210 |
| GET | /api/sessions/calculate-price | backend/GamingCafeApi/Controllers/SessionsController.cs:217 |
| POST | /api/sessions/{id:guid}/extension-requests | backend/GamingCafeApi/Controllers/SessionsController.cs:232 |
| GET | /api/sessions/extension-requests/pending | backend/GamingCafeApi/Controllers/SessionsController.cs:246 |
| POST | /api/sessions/extension-requests/{requestId:guid}/review | backend/GamingCafeApi/Controllers/SessionsController.cs:254 |
| GET | / | backend/GamingCafeApi/Program.cs:268 (without packaged dashboard) |
| GET | /openapi/{documentName}.json | backend/GamingCafeApi/Program.cs:253 (development) |
| POST | /hubs/agent/negotiate | backend/GamingCafeApi/Program.cs:264, SignalR negotiation |
| GET, POST, DELETE | /hubs/agent | backend/GamingCafeApi/Program.cs:264, SignalR transports |
| GET, HEAD | SPA fallback for non-file paths outside /api and /hubs | backend/GamingCafeApi/Program.cs:238 (with web root) |


## Implementation outcome

- Added `POST /api/devices/commands/dispatch-bulk` (`backend/GamingCafeApi/Controllers/DeviceControllers.cs:535`). It uses the existing command and audit tables, so it requires no schema migration.
- The dashboard uses the existing device rename endpoint. Station assignment, device deletion, and command cancellation are shown as unavailable for the reasons in the matrix.
- Frontend adapter tests use the response shapes projected by the real controllers with test data. The API tests exercise bulk dispatch and audit writes with EF Core InMemory.
