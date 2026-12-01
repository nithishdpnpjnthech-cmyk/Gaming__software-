# API test matrix

December 1, 2026. Probes went to the running Kestrel server and isolated PostgreSQL, using an anonymous request and an authenticated administrator request for each operation in OpenAPI. POST, PUT, and PATCH used an empty JSON object where the operation declared a body. Path IDs were well-formed UUIDs absent from the database, and required query inputs were supplied only when marked required. Body results list keys or types. Each endpoint probe is **PARTIAL** because it records a narrow request pair, while role permutations, valid writes and persistence require additional cases. The successful workflow and exact regression cases appear below.

| Method | Path | Anonymous HTTP | Admin HTTP | Admin response shape | Coverage |
| --- | --- | --- | --- | --- | --- |
| GET | `/` | 200 | 200 | system, version, status, openapi | PARTIAL |
| POST | `/api/auth/login` | 400 | 400 | type, title, status, errors, traceId | PARTIAL |
| POST | `/api/auth/device/challenge` | 401 | 401 | message | PARTIAL |
| POST | `/api/auth/device/login` | 401 | 401 | message | PARTIAL |
| GET | `/api/auth/me` | 401 | 200 | id, username, roles, permissions | PARTIAL |
| GET | `/api/users` | 401 | 200 | array | PARTIAL |
| POST | `/api/users` | 401 | 400 | type, title, status, errors, traceId | PARTIAL |
| PUT | `/api/users/{id}/status` | 401 | 400 | type, title, status, errors, traceId | PARTIAL |
| GET | `/api/roles` | 401 | 200 | array | PARTIAL |
| GET | `/api/permissions` | 401 | 200 | array | PARTIAL |
| GET | `/api/customers` | 401 | 200 | array | PARTIAL |
| POST | `/api/customers` | 401 | 400 | type, title, status, errors, traceId | PARTIAL |
| PUT | `/api/customers/{id}` | 401 | 400 | type, title, status, errors, traceId | PARTIAL |
| GET | `/api/customers/{id}/sessions` | 401 | 404 | type, title, status, traceId | PARTIAL |
| POST | `/api/devices/register` | 400 | 400 | message | PARTIAL |
| GET | `/api/devices` | 401 | 200 | array | PARTIAL |
| GET | `/api/devices/{id}` | 401 | 404 | type, title, status, traceId | PARTIAL |
| PATCH | `/api/devices/{id}/display-name` | 401 | 400 | type, title, status, errors, traceId | PARTIAL |
| GET | `/api/devices/approvals/pending` | 401 | 200 | array | PARTIAL |
| POST | `/api/devices/approvals/{id}/approve` | 401 | 404 | message | PARTIAL |
| POST | `/api/devices/approvals/{id}/reject` | 401 | 404 | message | PARTIAL |
| POST | `/api/devices/approvals/{id}/revoke` | 401 | 404 | message | PARTIAL |
| GET | `/api/devices/status/poll` | 400 | 400 | type, title, status, errors, traceId | PARTIAL |
| GET | `/api/devices/credentials/{deviceId}` | 401 | 200 | array | PARTIAL |
| POST | `/api/devices/commands/dispatch` | 401 | 400 | type, title, status, errors, traceId | PARTIAL |
| GET | `/api/devices/commands/{deviceId}` | 401 | 200 | array | PARTIAL |
| POST | `/api/devices/commands/ack` | 401 | 404 | type, title, status, traceId | PARTIAL |
| GET | `/api/devices/logs/agent/{deviceId}` | 401 | 200 | array | PARTIAL |
| GET | `/api/devices/logs/audit` | 401 | 200 | array | PARTIAL |
| GET | `/api/devices/logs/security` | 401 | 200 | array | PARTIAL |
| GET | `/api/settings` | 401 | 200 | heartbeat_interval_seconds, heartbeat_timeout_seconds, cafe_name, max_pending_devices, token_expiry_minutes | PARTIAL |
| PUT | `/api/settings/{key}` | 401 | 400 | type, title, status, errors, traceId | PARTIAL |
| GET | `/api/dashboard` | 401 | 200 | totalDevices, onlineDevices, offlineDevices, pendingApprovals, activeSessions, devices, recentSecurityEvents | PARTIAL |
| GET | `/api/health` | 200 | 200 | status, serverTimeUtc, version, databaseConnected, activeConnections | PARTIAL |
| POST | `/api/sessions/start` | 401 | 400 | message | PARTIAL |
| GET | `/api/sessions` | 401 | 200 | array | PARTIAL |
| GET | `/api/sessions/active` | 401 | 200 | array | PARTIAL |
| GET | `/api/sessions/{id}` | 401 | 404 | message | PARTIAL |
| GET | `/api/sessions/device/{deviceId}/active` | 401 | 404 | message | PARTIAL |
| POST | `/api/sessions/{id}/pause` | 401 | 404 | message | PARTIAL |
| POST | `/api/sessions/{id}/resume` | 401 | 404 | message | PARTIAL |
| POST | `/api/sessions/{id}/extend` | 401 | 404 | message | PARTIAL |
| POST | `/api/sessions/{id}/end` | 401 | 404 | message | PARTIAL |
| POST | `/api/sessions/{id}/cancel` | 401 | 404 | message | PARTIAL |
| POST | `/api/sessions/{id}/discount` | 401 | 400 | message | PARTIAL |
| GET | `/api/sessions/rates` | 401 | 200 | array | PARTIAL |
| GET | `/api/sessions/{id}/events` | 401 | 200 | array | PARTIAL |
| GET | `/api/sessions/packages` | 401 | 200 | array | PARTIAL |
| GET | `/api/sessions/calculate-price` | 401 | 400 | type, title, status, errors, traceId | PARTIAL |
| POST | `/api/sessions/{id}/extension-requests` | 401 | 400 | message | PARTIAL |
| GET | `/api/sessions/extension-requests/pending` | 401 | 200 | array | PARTIAL |
| POST | `/api/sessions/extension-requests/{requestId}/review` | 401 | 400 | message | PARTIAL |

`GET /openapi/v1.json` also returned the document used to enumerate the 52 operations. Hub negotiation and connection have separate coverage.

| Scenario | Expected HTTP | Actual HTTP | Result |
| --- | --- | --- | --- |
| Valid seeded admin login | 200 | 200 | PASS |
| Invalid password | 401 | 401 | PASS |
| Missing login fields | 400 | 400 | PASS |
| Malformed bearer token | 401 | 401 | PASS |
| Missing device | 404 | 404 | PASS |
| Missing session | 404 | 404 | PASS |
| Health with PostgreSQL | 200 | 200 | PASS |
| Anonymous SignalR negotiation | 401 | 401 | PASS |
| Admin SignalR negotiation | 200 | 200 | PASS |

## Live workflow and exact defect retests

Successful responses also assert the returned device ID, approval state, session state, duration, or event count where applicable.

| Scenario | Expected HTTP | Actual HTTP | Result |
| --- | --- | --- | --- |
| Workflow admin login | 200 | 200 | PASS |
| Register device | 200 | 200 | PASS |
| Duplicate registration keeps ID | 200 | 200 | PASS |
| Approve device | 200 | 200 | PASS |
| Device detail persists approval | 200 | 200 | PASS |
| Unknown device challenge denied | 401 | 401 | PASS |
| Unknown device login denied | 401 | 401 | PASS |
| Missing session pause | 404 | 404 | PASS |
| Missing session resume | 404 | 404 | PASS |
| Missing session extend | 404 | 404 | PASS |
| Missing session end | 404 | 404 | PASS |
| Missing session cancel | 404 | 404 | PASS |
| Invalid discount | 400 | 400 | PASS |
| Missing session discount | 404 | 404 | PASS |
| Hourly price quote | 200 | 200 | PASS |
| Start paid session | 200 | 200 | PASS |
| Duplicate session start | 400 | 400 | PASS |
| Pause session | 200 | 200 | PASS |
| Duplicate pause rejected | 400 | 400 | PASS |
| Resume session | 200 | 200 | PASS |
| Request extension | 200 | 200 | PASS |
| Approve extension | 200 | 200 | PASS |
| Extended duration persists | 200 | 200 | PASS |
| End session | 200 | 200 | PASS |
| Completed status persists | 200 | 200 | PASS |
| Session lifecycle events | 200 | 200 | PASS |

The persisted-state assertions are in the database report. Successful HTTP coverage remains incomplete for user creation and status, rename, rejection and revocation, command dispatch/acknowledgement, settings writes, and selected read filters. The endpoint probes did exercise the routes. Existing tests cover selected service and in-process HTTP paths. Exhaustive role, validation, duplicate, missing-resource, and concurrency permutations remain **NOT TESTED**.
