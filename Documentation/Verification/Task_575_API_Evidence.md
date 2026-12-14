# Task 575 API operation evidence

OpenAPI from the existing loopback Development process. Requests used a synthetic GUID, no credentials and malformed JSON for body-bound public operations. Protected operations were checked at the authorization gate. Source paths are relative to backend/GamingCafeApi/Controllers.

| Method | Route | Action | Roles | OpenAPI inputs | Expected probe | Actual | Status | Source |
|---|---|---|---|---|---|---|---|---|
| POST | /api/auth/login | Login | Public | JSON body | 400 | 400 | PARTIALLY VERIFIED | AuthControllers.cs:31 |
| POST | /api/auth/device/challenge | RequestDeviceChallenge | Public | JSON body | 400 | 400 | PARTIALLY VERIFIED | AuthControllers.cs:56 |
| POST | /api/auth/device/login | DeviceLogin | Public | JSON body | 400 | 400 | PARTIALLY VERIFIED | AuthControllers.cs:67 |
| GET | /api/auth/me | GetCurrentUser | JWT | None declared | 401 | 401 | PARTIALLY VERIFIED | AuthControllers.cs:78 |
| GET | /api/users | GetAll | SUPER_ADMIN,ADMIN | None declared | 401 | 401 | PARTIALLY VERIFIED | AuthControllers.cs:102 |
| POST | /api/users | Create | SUPER_ADMIN,ADMIN | JSON body | 401 | 401 | PARTIALLY VERIFIED | AuthControllers.cs:126 |
| PUT | /api/users/{id}/status | UpdateStatus | SUPER_ADMIN,ADMIN | path id required, JSON body | 401 | 401 | PARTIALLY VERIFIED | AuthControllers.cs:160 |
| GET | /api/roles | GetAll | SUPER_ADMIN,ADMIN | None declared | 401 | 401 | PARTIALLY VERIFIED | AuthControllers.cs:182 |
| GET | /api/permissions | GetAll | SUPER_ADMIN,ADMIN | None declared | 401 | 401 | PARTIALLY VERIFIED | AuthControllers.cs:210 |
| GET | /api/billing/invoices | List | SUPER_ADMIN,ADMIN,STAFF | query offset, query limit | 401 | 401 | PARTIALLY VERIFIED | BillingController.cs:16 |
| GET | /api/billing/invoices/{id} | Detail | SUPER_ADMIN,ADMIN,STAFF | path id required | 401 | 401 | PARTIALLY VERIFIED | BillingController.cs:23 |
| POST | /api/billing/invoices/{id}/cash-confirmations | ConfirmCash | SUPER_ADMIN,ADMIN,STAFF | path id required, JSON body | 401 | 401 | PARTIALLY VERIFIED | BillingController.cs:30 |
| POST | /api/billing/invoices/{id}/payment-failures | RecordFailure | SUPER_ADMIN,ADMIN,STAFF | path id required, JSON body | 401 | 401 | PARTIALLY VERIFIED | BillingController.cs:40 |
| POST | /api/billing/invoices/{id}/cash-refunds | ConfirmCashRefund | SUPER_ADMIN,ADMIN | path id required, JSON body | 401 | 401 | PARTIALLY VERIFIED | BillingController.cs:51 |
| GET | /api/customers | Search | SUPER_ADMIN,ADMIN,STAFF | query search, query offset, query limit | 401 | 401 | PARTIALLY VERIFIED | customerController.cs:16 |
| POST | /api/customers | Create | SUPER_ADMIN,ADMIN | JSON body | 401 | 401 | PARTIALLY VERIFIED | customerController.cs:21 |
| PUT | /api/customers/{id} | Update | SUPER_ADMIN,ADMIN | path id required, JSON body | 401 | 401 | PARTIALLY VERIFIED | customerController.cs:26 |
| GET | /api/customers/{id}/sessions | Sessions | SUPER_ADMIN,ADMIN | path id required, query offset, query limit | 401 | 401 | PARTIALLY VERIFIED | customerController.cs:31 |
| POST | /api/devices/register | RegisterDevice | Public | JSON body | 400 | 400 | PARTIALLY VERIFIED | DeviceControllers.cs:38 |
| GET | /api/devices | GetAll | SUPER_ADMIN,ADMIN,STAFF | query status | 401 | 401 | PARTIALLY VERIFIED | DeviceControllers.cs:58 |
| GET | /api/devices/{id} | GetById | SUPER_ADMIN,ADMIN,STAFF | path id required | 401 | 401 | PARTIALLY VERIFIED | DeviceControllers.cs:124 |
| PATCH | /api/devices/{id}/display-name | UpdateDisplayName | SUPER_ADMIN,ADMIN | path id required, JSON body | 401 | 401 | PARTIALLY VERIFIED | DeviceControllers.cs:180 |
| PATCH | /api/devices/{id}/maintenance | SetMaintenance | SUPER_ADMIN,ADMIN | path id required, JSON body | 401 | 401 | PARTIALLY VERIFIED | DeviceControllers.cs:195 |
| GET | /api/devices/approvals/pending | GetPending | SUPER_ADMIN,ADMIN,STAFF | None declared | 401 | 401 | PARTIALLY VERIFIED | DeviceControllers.cs:231 |
| POST | /api/devices/approvals/{id}/approve | Approve | SUPER_ADMIN,ADMIN | path id required | 401 | 401 | PARTIALLY VERIFIED | DeviceControllers.cs:256 |
| POST | /api/devices/approvals/{id}/reject | Reject | SUPER_ADMIN,ADMIN | path id required | 401 | 401 | PARTIALLY VERIFIED | DeviceControllers.cs:269 |
| POST | /api/devices/approvals/{id}/revoke | Revoke | SUPER_ADMIN,ADMIN | path id required | 401 | 401 | PARTIALLY VERIFIED | DeviceControllers.cs:282 |
| GET | /api/devices/status/poll | PollStatus | Public | query deviceId, query deviceCode | 400 | 400 | PARTIALLY VERIFIED | DeviceControllers.cs:316 |
| GET | /api/devices/credentials/{deviceId} | GetCredentials | SUPER_ADMIN,ADMIN | path deviceId required | 401 | 401 | PARTIALLY VERIFIED | DeviceControllers.cs:335 |
| POST | /api/devices/commands/dispatch | DispatchCommand | SUPER_ADMIN,ADMIN | JSON body | 401 | 401 | PARTIALLY VERIFIED | DeviceControllers.cs:376 |
| GET | /api/devices/commands/{deviceId} | GetCommands | SUPER_ADMIN,ADMIN,STAFF | path deviceId required, query limit | 401 | 401 | PARTIALLY VERIFIED | DeviceControllers.cs:406 |
| POST | /api/devices/commands/ack | Acknowledge | Device | JSON body | 401 | 401 | PARTIALLY VERIFIED | DeviceControllers.cs:427 |
| GET | /api/devices/logs/agent/{deviceId} | GetAgentLogs | SUPER_ADMIN,ADMIN,STAFF | path deviceId required, query limit | 401 | 401 | PARTIALLY VERIFIED | DeviceControllers.cs:455 |
| GET | /api/devices/logs/audit | GetAuditLogs | SUPER_ADMIN,ADMIN | query limit | 401 | 401 | PARTIALLY VERIFIED | DeviceControllers.cs:475 |
| GET | /api/devices/logs/security | GetSecurityEvents | SUPER_ADMIN,ADMIN,STAFF | query limit | 401 | 401 | PARTIALLY VERIFIED | DeviceControllers.cs:493 |
| GET | /api/settings | GetAll | SUPER_ADMIN,ADMIN,STAFF | None declared | 401 | 401 | PARTIALLY VERIFIED | DeviceControllers.cs:518 |
| PUT | /api/settings/{key} | SetSetting | SUPER_ADMIN | path key required, JSON body | 401 | 401 | PARTIALLY VERIFIED | DeviceControllers.cs:526 |
| GET | /api/dashboard | GetSummary | SUPER_ADMIN,ADMIN,STAFF | None declared | 401 | 401 | PARTIALLY VERIFIED | DeviceControllers.cs:565 |
| GET | /api/dashboard/session-payments | GetSessionPayments | SUPER_ADMIN,ADMIN,STAFF | None declared | 401 | 401 | PARTIALLY VERIFIED | DeviceControllers.cs:572 |
| GET | /api/health | GetHealth | Public | None declared | 200 | 200 | VERIFIED | DeviceControllers.cs:597 |
| GET | /api/health/ready | GetReadiness | Public | None declared | 200 | 503 | FAILED | DeviceControllers.cs:620 |
| GET | /api/reports/summary | GetSummary | SUPER_ADMIN,ADMIN,STAFF | query range | 401 | 401 | PARTIALLY VERIFIED | ReportsController.cs:14 |
| GET | /api/reports/notifications | GetNotifications | SUPER_ADMIN,ADMIN,STAFF | query limit | 401 | 401 | PARTIALLY VERIFIED | ReportsController.cs:72 |
| GET | /api/reports/export/sessions.csv | ExportSessionsCsv | SUPER_ADMIN,ADMIN,STAFF | query days | 401 | 401 | PARTIALLY VERIFIED | ReportsController.cs:96 |
| POST | /api/sessions/start | StartSession | SUPER_ADMIN,ADMIN | JSON body | 401 | 401 | PARTIALLY VERIFIED | SessionsController.cs:31 |
| GET | /api/sessions | GetAllSessions | SUPER_ADMIN,ADMIN,STAFF | query status, query limit | 401 | 401 | PARTIALLY VERIFIED | SessionsController.cs:50 |
| GET | /api/sessions/active | GetActiveSessions | SUPER_ADMIN,ADMIN,STAFF | None declared | 401 | 401 | PARTIALLY VERIFIED | SessionsController.cs:57 |
| GET | /api/sessions/{id} | GetSessionById | SUPER_ADMIN,ADMIN,STAFF | path id required | 401 | 401 | PARTIALLY VERIFIED | SessionsController.cs:64 |
| GET | /api/sessions/device/{deviceId}/active | GetActiveSessionForDevice | SUPER_ADMIN,ADMIN,STAFF | path deviceId required | 401 | 401 | PARTIALLY VERIFIED | SessionsController.cs:72 |
| POST | /api/sessions/{id}/pause | PauseSession | SUPER_ADMIN,ADMIN,STAFF | path id required | 401 | 401 | PARTIALLY VERIFIED | SessionsController.cs:80 |
| POST | /api/sessions/{id}/resume | ResumeSession | SUPER_ADMIN,ADMIN,STAFF | path id required | 401 | 401 | PARTIALLY VERIFIED | SessionsController.cs:99 |
| POST | /api/sessions/{id}/extend | ExtendSession | SUPER_ADMIN,ADMIN,STAFF | path id required, JSON body | 401 | 401 | PARTIALLY VERIFIED | SessionsController.cs:118 |
| POST | /api/sessions/{id}/end | EndSession | SUPER_ADMIN,ADMIN,STAFF | path id required, query reason | 401 | 401 | PARTIALLY VERIFIED | SessionsController.cs:137 |
| POST | /api/sessions/{id}/cancel | CancelSession | SUPER_ADMIN,ADMIN | path id required, query reason | 401 | 401 | PARTIALLY VERIFIED | SessionsController.cs:153 |
| POST | /api/sessions/{id}/discount | ApplyDiscount | SUPER_ADMIN,ADMIN | path id required, JSON body | 401 | 401 | PARTIALLY VERIFIED | SessionsController.cs:173 |
| GET | /api/sessions/rates | GetRates | SUPER_ADMIN,ADMIN,STAFF | None declared | 401 | 401 | PARTIALLY VERIFIED | SessionsController.cs:196 |
| GET | /api/sessions/{id}/events | GetSessionEvents | SUPER_ADMIN,ADMIN,STAFF | path id required | 401 | 401 | PARTIALLY VERIFIED | SessionsController.cs:203 |
| GET | /api/sessions/packages | GetPackages | SUPER_ADMIN,ADMIN,STAFF | None declared | 401 | 401 | PARTIALLY VERIFIED | SessionsController.cs:210 |
| GET | /api/sessions/calculate-price | CalculatePrice | SUPER_ADMIN,ADMIN,STAFF | query pricingType, query durationMinutes, query packageId, query discount | 401 | 401 | PARTIALLY VERIFIED | SessionsController.cs:217 |
| POST | /api/sessions/{id}/extension-requests | RequestExtension | SUPER_ADMIN,ADMIN,STAFF | path id required, JSON body | 401 | 401 | PARTIALLY VERIFIED | SessionsController.cs:237 |
| GET | /api/sessions/extension-requests/pending | GetPendingExtensionRequests | SUPER_ADMIN,ADMIN,STAFF | None declared | 401 | 401 | PARTIALLY VERIFIED | SessionsController.cs:251 |
| POST | /api/sessions/extension-requests/{requestId}/review | ReviewExtensionRequest | SUPER_ADMIN,ADMIN | path requestId required, JSON body | 401 | 401 | PARTIALLY VERIFIED | SessionsController.cs:259 |

OpenAPI operations: 62. Controller route entries: 62.
