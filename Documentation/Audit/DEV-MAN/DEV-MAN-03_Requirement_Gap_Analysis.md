# DEV-MAN-03 – Requirement Gap Analysis (Missing Module Analysis)

| Field | Value |
|---|---|
| Task owner | Manjunath (per the audit master prompt) |
| Date | 2 December 2026 |
| Status | **Partly complete – blocked.** Code-side analysis is done. The formal comparison needs the approved requirements document. |

> **Blocker B-1.** The reference document *"Gaming Cafe Management System Revised Full Scope v1.1"* is not in the repository (checked on all 20 remote branches). The "Requirement" column below is therefore the module name from the master prompt, not text from the approved scope. The MVP / later / future split in §3 is a **proposal** that must be checked against v1.1 by the Project Head.

Legend: ✅ implemented and verified · 🟡 implemented, partly verified · 🟠 UI only (browser-local/demo data) · ❌ absent


> **Revision 2 – 3 December 2026.** Re-verified against `main` `d85a30d` merged with `feature/pricing-tax-rules` and `feature/dev-man-05-08-agent-network` (integration branch `integration/manjunath-dev-man-all`). The text below the revision box is the original review of `2b03d6d`; where it conflicts with this box, this box is current.
>
> Module changes since the original review:
> * **Pricing & billing:** now server-authoritative with persisted, validated tax configuration, binding quotes, immutable snapshots, invoice cash confirmation, payment failure and full cash refund APIs. POS sales, cash drawer and expenses still have no backend.
> * **Reporting:** partial backend now exists (`/api/reports/summary`, `/notifications`, `/export/sessions.csv`). Full report set still depends on the requirements document.
> * **Remote PC actions:** unchanged – WAKE still not implemented.
> * Membership & wallet, reservations, game inventory, food, tournaments: unchanged (frontend only).
> * Blocker B-1 (requirements document v1.1 missing) and the pending pricing business decisions remain open.

---

## 1. Module summary

| Module | Frontend | Backend | Database | Integration | Overall |
|---|---|---|---|---|---|
| Authentication & authorization | ✅ | ✅ | ✅ | ✅ | **Implemented** |
| Device management | 🟡 | ✅ | ✅ | 🟡 | **Implemented, needs PC test** |
| Agent communication | n/a | 🟡 | ✅ | 🟡 | **Implemented, needs PC test** |
| PC monitoring | 🟡 | 🟡 | ✅ | ❌ runtime | **Implemented, needs PC test** |
| Customer management | 🟡 | ✅ | ✅ | ✅ | **Implemented (basic profile)** |
| Gaming session management | 🟡 | ✅ | ✅ | ✅ (DB test) | **Implemented, needs PC test** |
| Pricing & billing | 🟠 billing | 🟡 pricing only | ✅ invoices/payments | 🟡 | **Partial** |
| Reporting | 🟠 | ❌ | ❌ | ❌ | **Missing** |
| Membership & wallet | 🟠 | ❌ | ❌ | ❌ | **Missing** |
| Reservations | 🟠 | ❌ | ❌ | ❌ | **Missing** |
| Game inventory | 🟠 | ❌ | ❌ | ❌ | **Missing** |
| Remote PC actions | 🟡 | 🟡 | ✅ | 🟡 (WAKE ❌) | **Partial** |

## 2. Module detail

### 2.1 Authentication and authorization
1. **Requirement:** staff login, roles and permissions; secure device identity.
2. **Existing:** `AuthController`, `UsersController`, `RolesController`, `PermissionsController`; `AuthService`; `JwtTokenService`; BCrypt; policies `RequireAdminRole`, `RequireDeviceRole`.
3. **Frontend:** login page, staff and roles screens.
4. **Backend:** ✅ 9 operations under `/api/auth`, `/api/users`, `/api/roles`, `/api/permissions`.
5. **Database:** ✅ `users`, `roles`, `permissions`, `user_roles`, `role_permissions`, `security_events`, `audit_logs`.
6. **Integration:** ✅ login and role checks verified against PostgreSQL.
7. **Tests:** Security 12/12; integration role tests pass.
8. **Missing:** password change/reset, user edit/role reassignment, permission-based (not only role-based) checks on endpoints, refresh tokens.
9. **Blockers:** none.
10. **Next action:** merge fixes I-01/I-02 upstream; add the missing user-management operations if required by v1.1.

### 2.2 Device management
1. **Requirement:** register, approve, reject, revoke and list gaming PCs.
2. **Existing:** `DevicesController`, `DeviceApprovalController`, `DeviceCredentialsController`, `DeviceService`.
3. **Frontend:** 🟡 operations screens (`operations.html`) + floor view in the dashboard.
4. **Backend:** ✅ register, list, get, display-name, approvals, credentials.
5. **Database:** ✅ `devices`, `device_credentials`, `device_status`, `device_network_interfaces`.
6. **Integration:** 🟡 API verified; no real device.
7. **Tests:** API unit tests (registration/approval) pass.
8. **Missing:** device delete/decommission, grouping/zones (if in scope).
9. **Blockers:** test gaming PC.
10. **Next action:** end-to-end enrollment on one LAN PC.

### 2.3 Agent communication
1. **Requirement:** secure, real-time link between server and each PC.
2. **Existing:** RSA challenge/login, device JWT, `AgentHub`, `ApiClient`, `AgentWorkerService`.
3. **Frontend:** n/a (live status consumed by dashboard).
4. **Backend:** 🟡 hub methods `SendHeartbeat`, `AcknowledgeCommand`, `ForwardLogs`, `RequestSessionExtension`.
5. **Database:** ✅ `device_connection_logs`, `agent_logs`.
6. **Integration:** 🟡 not exercised with a running agent.
7. **Tests:** Agent 11/11; security tests for device JWT.
8. **Missing:** nothing identified in code.
9. **Blockers:** test gaming PC, LAN, HTTPS certificate for production.
10. **Next action:** LAN run with 1–2 PCs.

### 2.4 PC monitoring
1. **Requirement:** live online/offline state and telemetry.
2. **Existing:** heartbeat via hub, `DeviceTimeoutBackgroundService`, `/api/devices/status/poll`, `HardwareMonitor` on the agent.
3. **Frontend:** 🟡 live updates (SignalR) on overview/floor.
4. **Backend:** 🟡.
5. **Database:** ✅ `device_heartbeats`, `device_status`.
6. **Integration:** ❌ runtime not verified.
7. **Tests:** unit tests only.
8. **Missing:** heartbeat retention/cleanup policy for `device_heartbeats`.
9. **Blockers:** test gaming PC.
10. **Next action:** heartbeat + offline-timeout test; define retention.

### 2.5 Customer management
1. **Requirement:** customer records linked to sessions.
2. **Existing:** `CustomerController`, `CustomerService`.
3. **Frontend:** 🟡 members page (list), operations page (create/edit).
4. **Backend:** ✅ list/search, create, update, sessions history.
5. **Database:** ✅ `customers`.
6. **Integration:** ✅ create persisted in PostgreSQL.
7. **Tests:** `Customers_AdminCanCreateSearchAndDeactivate_StaffCanOnlyRead` passes.
8. **Missing:** membership tier, wallet balance, loyalty fields (see 2.9).
9. **Blockers:** v1.1 field list.
10. **Next action:** align fields with v1.1.

### 2.6 Gaming session management
1. **Requirement:** start, pause, resume, extend, end, cancel sessions per PC.
2. **Existing:** `SessionsController` (19 operations), `GamingSessionService`, `SessionTimerBackgroundService`.
3. **Frontend:** 🟡 sessions page + floor actions.
4. **Backend:** ✅.
5. **Database:** ✅ `gaming_sessions`, `session_events`, `session_extension_requests`, `session_transactions`.
6. **Integration:** ✅ lifecycle + invoice/payment + rollback verified by PostgreSQL integration test.
7. **Tests:** session unit tests + integration test pass.
8. **Missing:** physical lock/unlock confirmation on start/end.
9. **Blockers:** test gaming PC.
10. **Next action:** physical session test.

### 2.7 Pricing and billing
1. **Requirement:** rates, packages, invoices, payments, POS.
2. **Existing:** `PricingEngine`, rates, packages, calculate-price, discount, invoice/payment rows created at session end.
3. **Frontend:** 🟠 Billing/POS, cash drawer and expenses are browser-local.
4. **Backend:** 🟡 session pricing only; no POS, cash drawer, expense or rate/package **edit** endpoints (read-only lists).
5. **Database:** ✅ `session_rates`, `session_packages`, `session_invoices`, `session_payments`.
6. **Integration:** 🟡 pricing → invoice verified by test; POS not integrated.
7. **Tests:** pricing unit tests pass.
8. **Missing:** POS/sales API, product sales, cash drawer, expenses, rate/package management API, receipts.
9. **Blockers:** v1.1 billing scope.
10. **Next action:** design billing API and connect the Billing page.

### 2.8 Reporting
1. **Requirement:** revenue, usage and operational reports.
2. **Existing:** only `/api/dashboard` summary and `/api/dashboard/session-payments`.
3. **Frontend:** 🟠 Reports page uses demo data.
4. **Backend:** ❌. 5. **Database:** ❌ no reporting views. 6. **Integration:** ❌. 7. **Tests:** none.
8. **Missing:** report endpoints (daily revenue, PC utilisation, customer usage), export.
9. **Blockers:** v1.1 report list.
10. **Next action:** define report set; stop demo data feeding financial totals.

### 2.9 Membership and wallet
1. **Requirement:** member tiers, prepaid wallet, top-ups.
2. **Existing:** none in backend ("tiers" in SQL are pricing tiers).
3. **Frontend:** 🟠 tiers/wallet UI with demo data.
4–7. ❌ backend, database, integration, tests.
8. **Missing:** full module.
9. **Blockers:** v1.1 scope.
10. **Next action:** schema + API design after scope confirmation.

### 2.10 Reservations
1–2. Booking of PCs in advance; nothing in backend.
3. **Frontend:** 🟠 Bookings page is browser-local.
4–7. ❌. 8. **Missing:** full module (schema, API, conflict checks with sessions). 9. v1.1 scope. 10. Design after scope confirmation.

### 2.11 Game inventory
1–2. Catalogue of installed games per PC; nothing in backend.
3. **Frontend:** 🟠 Games page is browser-local.
4–7. ❌. 8. **Missing:** full module (catalogue, per-PC install state, launch). 9. v1.1 scope. 10. Design after scope confirmation.

### 2.12 Remote PC actions
1. **Requirement:** lock, unlock, restart, shutdown, sleep, hibernate, wake.
2. **Existing:** `DeviceCommandsController` dispatch/ack, `DeviceCommandService`, agent `CommandExecutor`.
3. **Frontend:** 🟡 commands screen, floor lock/unlock.
4. **Backend:** 🟡 dispatch + ack.
5. **Database:** ✅ `device_commands`, `device_command_logs` (patch `05` adds UNLOCK and session commands).
6. **Integration:** 🟡 not run on a real PC.
7. **Tests:** command unit tests pass.
8. **Missing:** **WAKE** – no Wake-on-LAN magic-packet sender on the server (a sleeping PC cannot receive a SignalR command) and no WAKE case in `CommandExecutor`.
9. **Blockers:** test PC with WoL enabled in BIOS/NIC.
10. **Next action:** server-side WoL sender using `device_network_interfaces.mac_address`; LAN test.

### 2.13 Outside the prompt's list
Food & beverage, tournaments, notifications, offers, staff shifts: 🟠 browser-local UI only, ❌ backend.

## 3. Proposed phase split (to confirm against v1.1)

| Phase | Modules |
|---|---|
| **MVP** (backend exists) | Authentication & authorization, device management, agent communication, PC monitoring, customer management (basic), gaming sessions, session pricing, remote actions except WAKE |
| **MVP gaps to close** | WAKE, billing/POS API, basic revenue reports, physical-PC acceptance tests |
| **Later phase** | Membership & wallet, reservations, full reporting, game inventory |
| **Future** | Food & beverage, tournaments, notifications/offers, multi-branch |
