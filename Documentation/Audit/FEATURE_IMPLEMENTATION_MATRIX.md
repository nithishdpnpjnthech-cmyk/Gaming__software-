# Feature Implementation Matrix

Allowed statuses: `COMPLETED`, `PARTIALLY COMPLETED`, `NOT IMPLEMENTED`, `BLOCKED`, `NOT VERIFIED`.

| Module | Feature | Status | Evidence / File Path | API Integration | Database Integration | Remarks |
| :--- | :--- | :--- | :--- | :--- | :--- | :--- |
| **Auth & RBAC** | Staff Login & JWT | COMPLETED | `backend/GamingCafeApi/Controllers/AuthControllers.cs`, `frontend/GamingCafeAdmin/src/pages/LoginPage.tsx` | Yes | Yes (`users`, `roles`) | 21/21 `BackendTests` pass |
| **Auth & RBAC** | User & Role Management | COMPLETED | `AuthControllers.cs`, `UsersPage.tsx`, `RolesPage.tsx` | Yes | Yes | Frontend lacks automated UI tests |
| **Auth & RBAC** | Audit & Security Logs | COMPLETED | `DeviceControllers.cs`, `AuditLogsPage.tsx`, `SecurityEventsPage.tsx` | Yes | Yes (`audit_logs`, `security_events`) | Working |
| **Device Mgmt** | PC Registration & Approval | COMPLETED | `DeviceControllers.cs`, `PendingApprovalsPage.tsx`, `client/GamingCafeAgentSetup/ViewModels/MainViewModel.cs` | Yes | Yes (`devices`, `device_credentials`) | `AgentSetup` now supports `DisplayName` & RSA `PublicKeyPem` |
| **Device Mgmt** | X.509 RSA-2048 Auth | COMPLETED | `backend/GamingCafeApi/Services/Services.cs#L238-L263`, `client/GamingCafeClientAgent/Security/DeviceIdentity.cs` | Yes | Yes | Uses `RSASignaturePadding.Pkcs1` + thumbprint check |
| **Device Mgmt** | Backend UUID in DPAPI | NOT IMPLEMENTED | `client/GamingCafeClientAgent/Agent/AgentWorkerService.cs`, `Configuration/AgentConfig.cs` | N/A | N/A | `BackendDeviceId` still stored in plaintext `agent_config.json` |
| **Device Mgmt** | Maintenance Mode | NOT IMPLEMENTED | `DeviceControllers.cs`, `DevicesPage.tsx` | No | No | No `is_maintenance` column or API |
| **Monitoring** | SignalR Heartbeat & Timeout | PARTIALLY COMPLETED | `backend/GamingCafeApi/Hubs/AgentHub.cs`, `DeviceTimeoutBackgroundService.cs` | Yes | Yes (`device_heartbeats`, `device_status`) | Works, but lacks monotonic sequence & `HeartbeatAckDto` |
| **Client Agent** | Windows Service Lifecycle & IPC | PARTIALLY COMPLETED | `client/GamingCafeClientAgent/Agent/AgentWorkerService.cs` | Yes | N/A | `async void` IPC handler; no `SessionStateStore`; `ApiClient` swallows errors |
| **Client Agent** | Hardware Telemetry | PARTIALLY COMPLETED | `client/GamingCafeClientAgent/Hardware/HardwareMonitor.cs` | Yes | Yes | Fabricated GPU string & `Environment.UserName` (`SYSTEM` in Session 0) |
| **Lock Screen** | WPF Companion & Session 0 Launcher | NOT VERIFIED | `client/GamingCafeLockScreen/MainWindow.xaml.cs`, `InteractiveSessionLauncher.cs` | IPC (`GamingCafe_IPC`) | N/A | Builds & passes unit tests (11/11), but untested on physical/VM Win11 |
| **Sessions** | Session Start / Pause / Resume / Extend / End | COMPLETED | `backend/GamingCafeApi/Controllers/SessionsController.cs`, `SessionsPage.tsx` | Yes | Yes (`gaming_sessions`, `session_events`) | Partial unique index prevents concurrent active sessions |
| **Sessions** | Extension Request Workflow | PARTIALLY COMPLETED | `SessionsController.cs`, `SessionsPage.tsx`, `MainWindow.xaml.cs` | Yes | Yes (`session_extension_requests`) | `SessionsPage` polls 4s instead of SignalR; LockScreen lacks price popup |
| **Customers** | Customer CRUD & Session History | COMPLETED | `backend/GamingCafeApi/Controllers/customerController.cs`, `CustomerService.cs`, `customerPage.tsx` | Yes | Yes (`customers`, `gaming_sessions`) | Newly added in `2b03d6d` |
| **Billing & POS** | Invoices, Payments & Refunds | PARTIALLY COMPLETED | `backend/GamingCafeApi/Services/Services.cs`, `04_business_session_schema.sql` | No | Yes (`session_invoices`, `session_payments`) | DB + Service exist; no HTTP controller or `BillingPage.tsx` |
| **Food & Bev** | Menu, Stock & Ordering | NOT IMPLEMENTED | None | No | No | 0 tables, 0 APIs, 0 UI |
| **Bookings** | PC Reservations | NOT IMPLEMENTED | None | No | No | 0 tables, 0 APIs, 0 UI |
| **Games Library** | Game Catalogue & Launch | NOT IMPLEMENTED | None | No | No | 0 tables, 0 APIs, 0 UI |
| **Tournaments** | Tournament Brackets & Results | NOT IMPLEMENTED | None | No | No | 0 tables, 0 APIs, 0 UI |
| **Reports** | Revenue & Utilization Reports | NOT IMPLEMENTED | None | No | Partial | No `ReportsController` or `ReportsPage.tsx` |
| **Frontend v2** | `operations.html` / `shared-ui` | PARTIALLY COMPLETED | `frontend/GamingCafeAdmin/shared-ui/src/{demo.ts,store.ts,StationSeatMap.tsx}` | No | No | Mocked Zustand/demo UI, disconnected from backend API |
| **Deployment** | LAN TLS & 10-PC Pilot | BLOCKED | `Deployment/`, `backend/GamingCafeApi/Program.cs` | N/A | N/A | Only localhost HTTP tested; production requires HTTPS + PostgreSQL `SslMode=VerifyFull` |
