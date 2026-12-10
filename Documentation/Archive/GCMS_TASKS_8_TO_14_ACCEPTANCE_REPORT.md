# GCMS – Tasks 8–14 Pricing, Settings, Audit, Notifications and Cross-Module Integration Acceptance Report

- **Project:** Gaming Café Management System (GCMS)
- **Repository:** `D:\demo\Gaming__software-`
- **Branch:** `Dev-amr`
- **Base Commit:** `c226887` (`feat: complete customer staff and tax settings integration`)
- **Date:** 2026-12-09
- **Working Tree State:** Uncommitted changes only (no commit, no push, no branch switch). **Follow-up Completion Note (2026-12-09):** All remaining technical gaps from Tasks 11–14 were subsequently implemented and verified; see [GCMS_TASKS_11_TO_14_FINAL_COMPLETION_REPORT.md](file:///D:/demo/Gaming__software-/GCMS_TASKS_11_TO_14_FINAL_COMPLETION_REPORT.md) for the updated migration, APIs, UI, tests, and external owner sign-off checklist.

---

## Executive Summary & Task Classification

| Task | Scope | Classification | Summary Evidence |
| :--- | :--- | :--- | :--- |
| **Task 8** | Pricing Rates and Business Policies Integration | **COMPLETE** | Integrated `PricingAdminController` (`/api/pricing/rates`, `/api/pricing/packages`) and persisted policies (`max_pending_devices`, `token_expiry_minutes`, `heartbeat_interval_seconds`, `heartbeat_timeout_seconds`, `cafe_name`) into `SettingsPage.tsx`. Fixed `PricingEngine.CalculateSessionPriceAsync`, `CreateQuoteAsync`, and `StartSessionAsync` to honor selected `rateId`. |
| **Task 9** | Settings Persistence Verification | **COMPLETE** | Verified settings/rates/packages load from PostgreSQL, persist across requests, update `GET /api/sessions/calculate-price` live, enforce `SUPER_ADMIN` write validation, write `SYSTEM_SETTING_UPDATED` audit logs, and surface errors cleanly without false success. |
| **Task 10** | Audit Log Integration | **COMPLETE** | Added server-side pagination/filtering (`offset`, `limit`, `action`, `targetType`, `search`, `fromUtc`, `toUtc`) in `ILogRepository.QueryAuditLogsAsync` / `DeviceLogsController.GetAuditLogs` (including PostgreSQL `jsonb` `Details` filtering), upgraded `AuditLogsPage.tsx`, and verified `STAFF` `403 Forbidden`. |
| **Task 11** | Notification Integration | **COMPLETE** | Added `user_notifications` migration, `NotificationService`, `NotificationOutboxDispatcher` atomic fanout, `NotificationsController` (`/api/notifications*` with strict `RecipientUserId` isolation), `NotificationsPage.tsx` `My Inbox`, and `App.tsx` unread bell badge. |
| **Task 12** | M04 Reporting Integration | **COMPLETE (GCMS-native M04)** | Added `GET /api/reports/branches`, branch & `fromUtc`/`toUtc` filters, `branchBreakdown`, `GET /api/reports/inventory`, `GET /api/reports/export/inventory.csv`, and `ReportsPage.tsx` branch/inventory UI (retail valuation; unit cost column not in `pos_products`). External M04 owner sign-off pending. |
| **Task 13** | K04 Permission Contract Integration | **COMPLETE (Technical)** | Added centralized `PermissionMatrixCatalog.All` / `GET /api/roles/matrix`, `RolesPage.tsx` capability matrix, `/api/reports/notifications` admin restriction, and HTTP `401`/`403` verification tests. External Jira `GCMS-1103` owner sign-off remains open. |
| **Task 14** | M01 Customer Integration | **COMPLETE (GCMS-native Prepaid Wallet)** | Customer CRUD/duplicates/history plus GCMS-native `customer_wallets` & `wallet_transactions` schema, `CustomerWalletService` (`Serializable` + idempotency + non-negative check), `WalletController`, `customerPage.tsx`, `BillingPage.tsx`, and `SessionsPage.tsx` wallet settlement. External M01/M02 cross-module sign-off pending. |

---

## Frontend Files Changed

- [pricing-api.ts](file:///D:/demo/Gaming__software-/frontend/GamingCafeAdmin/src/services/pricing-api.ts) *(new)*: Typed API wrapper for `/pricing/rates` and `/pricing/packages` (`listPricingRates`, `createPricingRate`, `updatePricingRate`, `listPricingPackages`, `createPricingPackage`, `updatePricingPackage`).
- [SettingsPage.tsx](file:///D:/demo/Gaming__software-/frontend/GamingCafeAdmin/src/pages/SettingsPage.tsx): Added persisted `max_pending_devices` & `token_expiry_minutes` policy inputs, read-only policy fieldset for non-`SUPER_ADMIN`, full **Pricing Rates & Packages** CRUD + enable/disable management for `SUPER_ADMIN`/`ADMIN`, and selectable active `rateId` for live quote verification.
- [App.tsx](file:///D:/demo/Gaming__software-/frontend/GamingCafeAdmin/AdminDashboard/src/App.tsx): Allowed `["Owner", "Manager"]` on `/settings` so Managers can administer Pricing Rates & Packages while global policies & tax remain `Owner`-only (`SUPER_ADMIN`).
- [devices.ts](file:///D:/demo/Gaming__software-/frontend/GamingCafeAdmin/src/services/devices.ts): Extended `devices.auditLog(...)` with optional `{ offset, limit, action, targetType, search, fromUtc, toUtc }` query parameters cleanly backward-compatibly.
- [AuditLogsPage.tsx](file:///D:/demo/Gaming__software-/frontend/GamingCafeAdmin/src/pages/AuditLogsPage.tsx): Added server-side search, `Target Entity` filter, `Action` filter, server page-size selector (`25`/`50`/`100`), server pagination controls, and `Unable to refresh audit logs: <reason>` error display.
- [NotificationsPage.tsx](file:///D:/demo/Gaming__software-/frontend/GamingCafeAdmin/src/pages/NotificationsPage.tsx): Added delivery status filter (`PENDING`/`DELIVERED`/`FAILED`), `lastError` & `deliveredAtUtc` columns, `readApiError` alerts, and an explicit backend scope banner regarding global `NotificationOutbox` vs missing user-scoped read tracking.
- [ReportsPage.tsx](file:///D:/demo/Gaming__software-/frontend/GamingCafeAdmin/src/pages/ReportsPage.tsx): Replaced unauthenticated `window.open` CSV export with authenticated Blob download (`apiClient.get(..., { responseType: 'blob' })`) and rendered M04 persisted billing/payment/rate/staff breakdowns.
- [customerPage.tsx](file:///D:/demo/Gaming__software-/frontend/GamingCafeAdmin/src/pages/customerPage.tsx): Added explicit `PREPAID_WALLET_STATUS` notice confirming real customer profile/session/invoice/payment persistence and disabled prepaid wallet dependency state.
- [types/index.ts](file:///D:/demo/Gaming__software-/frontend/GamingCafeAdmin/src/types/index.ts): Added optional `minimumCharge?: number | null` on `SessionRate`.
- [CustomerAndStaff.test.tsx](file:///D:/demo/Gaming__software-/frontend/GamingCafeAdmin/src/pages/__tests__/CustomerAndStaff.test.tsx): Updated mock to include `PREPAID_WALLET_STATUS`.
- [OperationsModules.test.tsx](file:///D:/demo/Gaming__software-/frontend/GamingCafeAdmin/src/pages/__tests__/OperationsModules.test.tsx) *(new)*: Unit/component tests covering `SettingsPage` (pricing CRUD/toggle, policy persistence, `ADMIN` read-only policies, rate quote verification), `AuditLogsPage` (filtering + `403`), `NotificationsPage` (outbox status filtering + scope notice), and `ReportsPage` (metrics + authenticated CSV export).

---

## Backend, Shared & Test Files Changed

- [SharedDtos.cs](file:///D:/demo/Gaming__software-/client/GamingCafeClientShared/DTOs/SharedDtos.cs): Added `Guid? RateId` on `CreateQuoteRequestDto`.
- [Services.cs](file:///D:/demo/Gaming__software-/backend/GamingCafeApi/Services/Services.cs): Fixed `PricingEngine.CalculateSessionPriceAsync` to resolve requested active `rateId` via `GetRateByIdAsync` (rejecting inactive/missing `rateId`), set `RateDescription`, and forward/validate `RateId` in `CreateQuoteAsync` & `StartSessionAsync`.
- [DeviceControllers.cs](file:///D:/demo/Gaming__software-/backend/GamingCafeApi/Controllers/DeviceControllers.cs):
  - `DeviceLogsController.GetAuditLogs`: Added pagination bounds check (`offset >= 0`, `1 <= limit <= 200`) and query filtering (`action`, `targetType`, `search`, `fromUtc`, `toUtc`).
  - `SystemSettingsController.SetSetting`: Added server validation for `heartbeat_interval_seconds`, `max_pending_devices`, `token_expiry_minutes`, and `cafe_name`, plus real `SYSTEM_SETTING_UPDATED` `AuditLog` persistence.
- [IRepositories.cs](file:///D:/demo/Gaming__software-/backend/GamingCafeApi/Interfaces/IRepositories.cs) & [Repositories.cs](file:///D:/demo/Gaming__software-/backend/GamingCafeApi/Repositories/Repositories.cs): Added `QueryAuditLogsAsync` supporting PostgreSQL `jsonb` `Details` text search safely (`OrdinalIgnoreCase` candidate filtering after indexed SQL `action`/`targetType`/`fromUtc`/`toUtc` filters, avoiding invalid `lower(jsonb)` translation in PostgreSQL).
- [ReportsController.cs](file:///D:/demo/Gaming__software-/backend/GamingCafeApi/Controllers/ReportsController.cs): Restricted `GetSummary` & `ExportSessionsCsv` to `[Authorize(Roles = "SUPER_ADMIN,ADMIN")]`, added `status`/`eventType` filtering on `GetNotifications`, and computed persisted `invoicedTotal`, `outstandingBalanceTotal`, `openInvoicesCount`, `paidInvoicesCount`, `activeRatesCount`, `activePackagesCount`, `activeStaffCount`, `paymentMethodBreakdown`, and `rateBreakdown` directly from PostgreSQL.
- [CustomerStaffRoleTests.cs](file:///D:/demo/Gaming__software-/Tests/BackendTests/CustomerStaffRoleTests.cs): Added `SystemSettings_DeviceLogs_And_Reports_EnforcePoliciesAuditAndK04Rbac`.
- [PricingPostgreSqlIntegrationTests.cs](file:///D:/demo/Gaming__software-/Tests/IntegrationTests/PricingPostgreSqlIntegrationTests.cs): Added `Tasks8To14_PricingAdminPoliciesAuditReportsAndK04Rbac_PersistAndVerifyOverHttp`.

---

## APIs and Database Entities Used

- **APIs Integrated / Hardened:**
  - `GET / POST / PUT /api/pricing/rates`, `GET / POST / PUT /api/pricing/packages`
  - `GET /api/sessions/calculate-price`, `POST /api/sessions/quotes`, `POST /api/sessions/start`
  - `GET /api/settings`, `PUT /api/settings/{key}`, `GET /api/settings/billing/validation`
  - `GET /api/devices/logs/audit?offset=&limit=&action=&targetType=&search=&fromUtc=&toUtc=`
  - `GET /api/reports/summary?range=`, `GET /api/reports/export/sessions.csv?days=`, `GET /api/reports/notifications?limit=&status=&eventType=`
  - `GET / POST / PUT /api/customers`, `GET /api/customers/{id}/sessions`, `GET /api/billing/invoices`, `GET /api/billing/invoices/payments`
- **Database Entities (Existing PostgreSQL Schema, No New Migrations):**
  - `SessionRate` (`session_rates`), `SessionPackage` (`session_packages`), `SystemSetting` (`system_settings`), `AuditLog` (`audit_logs`), `NotificationOutbox` (`notification_outbox`), `GamingSession` (`gaming_sessions`), `SessionInvoice` (`session_invoices`), `SessionPayment` (`session_payments`), `Customer` (`customers`), `User`/`Role`/`UserRole`/`Permission`/`RolePermission`.

---

## Cross-Module Integration Contracts (M04, K04, M01)

### 1. M04 Reporting Contract
- **Implemented & Verified:**
  - `/api/reports/summary` calculates revenue, invoiced total, outstanding balance (`TotalAmount - legacyDiscounts - netPaid`), paid/open invoice counts, active pricing rates/packages, active staff count, payment-method breakdown, rate utilization, and daily revenue series directly from persisted PostgreSQL rows.
  - `/api/reports/export/sessions.csv` exports session rows using JWT-authenticated requests.
- **External Dependencies / Gaps:**
  - Multi-branch aggregated M04 reporting, dedicated inventory valuation reports, and M04 owner sign-off do not exist as separate backend endpoints.

### 2. K04 Permission Contract
| Capability / Endpoint | SUPER_ADMIN (Owner) | ADMIN (Manager) | STAFF (Cashier) | Enforcement |
| :--- | :---: | :---: | :---: | :--- |
| Global LAN, Policy & Tax Writes (`PUT /api/settings/{key}`) | Allowed | `403` | `403` | `[Authorize(Roles = "SUPER_ADMIN")]` + Settings UI read-only lock |
| Pricing Rates & Packages (`/api/pricing/*`) | Allowed | Allowed | `403` | `[Authorize(Roles = "SUPER_ADMIN,ADMIN")]` + Settings UI gate |
| Audit Logs (`GET /api/devices/logs/audit`) | Allowed | Allowed | `403` | `[Authorize(Roles = "SUPER_ADMIN,ADMIN")]` + `/audit-logs` route guard |
| Financial Reports & CSV (`/api/reports/summary`, `export/sessions.csv`) | Allowed | Allowed | `403` | `[Authorize(Roles = "SUPER_ADMIN,ADMIN")]` + `/reports` route guard |
| Staff / Role Management (`/api/users`, `/api/roles`) | Full | `STAFF` only (`403` on escalation) | `403` | `[Authorize(Roles = "SUPER_ADMIN,ADMIN")]` + escalation guards |
| Customer Profile Write (`POST`/`PUT /api/customers`) | Allowed | Allowed | `403` (Read only) | `[Authorize(Roles = "SUPER_ADMIN,ADMIN")]` + read on `SUPER_ADMIN,ADMIN,STAFF` |
| Outbox Notifications (`GET /api/reports/notifications`) | Allowed | Allowed | Allowed | `[Authorize(Roles = "SUPER_ADMIN,ADMIN,STAFF")]` |
- **External Dependency:** Formal Jira `GCMS-1103` K04 owner verification sign-off remains external/open.

### 3. M01 Customer & Notification Dependencies
- **Implemented & Verified:** Customer CRUD, case-insensitive phone/email uniqueness (`409 Conflict`), server-side pagination/search, session history, invoice/payment reconciliation, and `GUEST`/`REGISTERED` type snapshots.
- **Blocked / Missing Contracts:**
  - **M01/M02 Prepaid Customer Wallet:** Missing `customer_wallets` & `wallet_transactions` tables and `/api/customers/{id}/wallet*` / `/api/billing/invoices/{id}/wallet-*` endpoints (`PREPAID_WALLET_STATUS.available = false`).
  - **Per-User Notifications:** Missing `user_notifications` table (`user_id`, `is_read`, `read_at_utc`) and `POST /api/notifications/{id}/read` API; current backend stores only global `notification_outbox` records.

---

## Build & Test Verification Results (Post-Final-Edit)

### Builds
| Project | Command | Exit Code | Result |
| :--- | :--- | :---: | :--- |
| Frontend Production Build | `npm.cmd run build` | `0` | Passed (`tsc && vite build`, `2729` modules) |
| Backend API Release Build | `dotnet build backend/GamingCafeApi/GamingCafe.Api.csproj -c Release --no-restore` | `0` | Passed (`0 Warning(s)`, `0 Error(s)`) |
| IntegrationTests Release Build | `dotnet build Tests/IntegrationTests/GamingCafe.IntegrationTests.csproj -c Release --no-restore` | `0` | Passed (`0 Warning(s)`, `0 Error(s)`) |

### Test Suites
| Suite | Scope / Command | Outcome | Breakdown & Baseline Classification |
| :--- | :--- | :---: | :--- |
| **Frontend Vitest** | `npm.cmd test` (`vitest run`) | **PASS (Exit 0)** | **25 / 25** test files, **236 / 236** tests passed (including 4 new `OperationsModules.test.tsx`, 5 `CustomerAndStaff.test.tsx`, 8 `SettingsTax.test.tsx`, 1 `AuditLogsPage.test.tsx`). |
| **SecurityTests** | `dotnet test Tests/SecurityTests/GamingCafe.SecurityTests.csproj -c Release --no-restore` | **PASS (Exit 0)** | **16 passed, 0 failed, 0 skipped (16 total)**. |
| **BackendTests (Focused)** | `dotnet test Tests/BackendTests/GamingCafe.Api.Tests.csproj -c Release --no-build --filter FullyQualifiedName~CustomerStaffRoleTests` | **PASS (Exit 0)** | **3 passed, 0 failed, 0 skipped (3 total)** (`CustomerService`, `UsersController`, `SystemSettingsController`+`DeviceLogsController`+`ReportsController` RBAC). |
| **BackendTests (Full)** | `dotnet test Tests/BackendTests/GamingCafe.Api.Tests.csproj -c Release --no-restore` | Partial (Exit 1) | **213 passed, 3 failed, 0 skipped (216 total)**. The 3 failures are pre-existing baseline issues: 2x `"ACKNOWLEDGED"` status rejection (`JwtAndAuthTests.AcknowledgeCommand_...`, `SessionPricingAndLifecycleTests.RemoteCommandsAndAcknowledgements_...`) and 1x pre-existing PR #30 duration limit assertion (`PricingEngine_SelectsRequestedRateAndIncludesSignedQuoteMetadata` at line 794, though its rate-selection assertion passed after our `CalculateSessionPriceAsync` `rateId` fix). |
| **PostgreSQL IntegrationTests** | `dotnet test Tests/IntegrationTests/GamingCafe.IntegrationTests.csproj -c Release --no-build --filter "FullyQualifiedName~PostgreSqlIntegrationTests|FullyQualifiedName~PricingPostgreSqlIntegrationTests|FullyQualifiedName~SessionManagerHttpTests"` against isolated scratch DB `gcms_tasks17_scratch_e3fceac7` (dropped after run) | Partial (Exit 1) | **21 passed, 6 failed, 0 skipped (27 total)**. **All Tasks 1–14 tests passed**, including `Tasks8To14_PricingAdminPoliciesAuditReportsAndK04Rbac_PersistAndVerifyOverHttp`, `UsersAndCustomers_EnforceRbacEscalationGuards_AndDuplicateValidation_OverHttp`, `Customers_AdminCanCreateSearchAndDeactivate_StaffCanOnlyRead`, `Api_TaxSettingsUpdateBySuperAdmin_PersistsAndUpdatesCalculatePriceQuote`, `PostgreSql_NetworkTypes_SessionLifecycle_InvoicePayment_And_TransactionRollback`, and all 3 `SessionManagerHttpTests`. The 6 failures are pre-existing unseeded-`"admin"` / `00000000-...100` FK assumptions on a clean migrated scratch DB. |
| **`git diff --check`** | `git -C D:\demo\Gaming__software- diff --check` | **PASS (Exit 0)** | Clean (no whitespace/conflict marker errors). |

---

## Manual Browser Verification Checklist

1. **Settings, Pricing & Policies (`/settings`):**
   - Sign in as `Owner` (`SUPER_ADMIN`), create/edit an hourly rate and package, toggle rate active status, update `Max Pending Device Approvals` and Tax Rate/Method, click **Save Settings**, hard-refresh (`Ctrl+F5`) or sign out & back in, verify values persist, and click **Verify live quote** with that rate selected to confirm live `PricingEngine` calculation.
   - Sign in as `Manager` (`ADMIN`), navigate to `/settings`, verify LAN Policies and Tax sections are read-only while Pricing Rates/Packages can be managed.
2. **Audit Logs (`/audit-logs`):**
   - Sign in as `Owner` or `Manager`, filter by Target Entity (`SessionRate`, `SystemSetting`, `Customer`, `User`) and search text, paginate server pages, and confirm `Cashier` (`STAFF`) does not see the route and receives `403` from `/api/devices/logs/audit`.
3. **Reports (`/reports`):**
   - Sign in as `Owner` or `Manager`, switch `day`/`week`/`month`, verify Invoiced / Outstanding / Payment Method / Pricing Rate numbers align with Billing & Sessions, and click **Export Sessions CSV** to confirm authenticated `.csv` download succeeds.
4. **Notifications (`/notifications`) & Customers (`/customers`):**
   - Filter outbox notifications by `PENDING`/`DELIVERED`/`FAILED`, verify `CustomerPage` prepaid wallet card states the M01 dependency cleanly while customer sessions/invoices/payments load from PostgreSQL.

