# GCMS – Tasks 1–7 Customer, Staff, Roles and Tax Integration Acceptance Report

- **Project:** Gaming Café Management System (GCMS)
- **Repository:** `D:\demo\Gaming__software-`
- **Branch:** `Dev-amr`
- **HEAD Commit:** `8ac892e` (`Merge pull request #30 from nithishdpnpjnthech-cmyk/Dev-amr`)
- **Date:** 2026-12-09
- **Working Tree State:** Uncommitted changes only (no commit, no push, no branch switch)

---

## Executive Summary & Task Classification

| Task | Scope | Classification | Summary Evidence |
| :--- | :--- | :--- | :--- |
| **Task 1** | Customer Creation, Search and Update | **COMPLETE** | `customerPage.tsx`, `CustomerController`, `CustomerService` wired to real `/api/customers`; trims names, prevents duplicate phone/email (`409 Conflict`), refreshes list on save. |
| **Task 2** | Customer Validation and Pagination | **COMPLETE** | Server-side `offset`/`limit` pagination with page-size selector (`10`, `25`, `50`), page indicator, required/phone/email validation, duplicate/empty/loading/error UI states. |
| **Task 3** | Customer Session and Payment History | **COMPLETE** | `customerPage.tsx` loads persisted `/api/customers/{id}/sessions`, `/api/billing/invoices?customerId=`, and `/api/billing/invoices/payments?customerId=` with server-derived paid/balance totals and manual refresh. |
| **Task 4** | Staff Listing, Creation and Update | **COMPLETE** | `UsersController` (`GET`/`POST`/`PUT` `/api/users`, `PUT /api/users/{id}/status`) & `UsersPage.tsx` support search, filtering, pagination, creation, editing, activation/deactivation, and PostgreSQL persistence. |
| **Task 5** | User and Role Management | **COMPLETE** | Role mapping `SUPER_ADMIN → Owner`, `ADMIN → Manager`, `STAFF → Cashier` across `UsersPage.tsx` & `RolesPage.tsx`; `PUT /api/users/{id}/roles` & `PUT /api/users/{id}` validate permitted roles, block unauthorized escalation, protect self/last-`SUPER_ADMIN`, and write audit logs. |
| **Task 6** | Role-Based Permission Validation | **COMPLETE** | Backend (`[Authorize]`, `IsCallerSuperAdmin()` guards) and frontend UI gating verified with unit, security (`16/16`), Vitest (`232/232`), and PostgreSQL HTTP integration tests (`401`/`403` enforcement). |
| **Task 7** | Tax Settings Integration | **COMPLETE** | `SettingsPage.tsx` loads/saves real `billing.*` settings via `/api/settings`, refreshes after save, restricts updates to `SUPER_ADMIN`, shows read-only summary to non-`SUPER_ADMIN`, and verifies live server quotes via `GET /api/sessions/calculate-price` (`PricingEngine`). |

> [!NOTE]
> Live interactive browser click-through against the running Kestrel/Vite UI was not requested or executed against the production `gamingcafe_` database; all API, persistence, RBAC, and tax-quote behaviors were verified via automated frontend Vitest tests, backend xUnit tests, security tests, Release/production builds, and real PostgreSQL 16 HTTP integration tests on an isolated scratch database.

---

## Completed Frontend Changes

- [customerPage.tsx](file:///D:/demo/Gaming__software-/frontend/GamingCafeAdmin/src/pages/customerPage.tsx)
  - Added `pageSize` selector (`10`, `25`, `50`) and page indicator (`Page {pageNumber} ({customers.length} shown)`).
  - Added client validation for required customer name, phone regex (`^[+\d\s()-]{7,20}$`), and email regex, plus backend error display via `readApiError`.
  - Integrated persisted **Invoice history** (`listInvoices({ customerId })`) and **Payment history** (`listPaymentHistory({ customerId })`) alongside **Session history** (`/customers/{id}/sessions`) with a **Refresh history** trigger and server-derived paid/remaining balances (`resolveInvoicePaidAmount`, `resolveInvoiceRemainingBalance`).
- [UsersPage.tsx](file:///D:/demo/Gaming__software-/frontend/GamingCafeAdmin/src/pages/UsersPage.tsx)
  - Added role display labels: `SUPER_ADMIN (Owner)`, `ADMIN (Manager)`, `STAFF (Cashier)`.
  - Added `loading`, `loadError`, and `feedback` banners using `readApiError`.
  - Added **Edit Staff Account** modal (`PUT /api/users/{id}`) supporting email updates, role updates, and active status toggling, with UI escalation gating so `ADMIN` (`Manager`) cannot modify `SUPER_ADMIN`/`ADMIN` accounts or assign privileged roles.
  - Added password length (`>= 8`) and email format validation; refreshes staff list after create, update, or status toggle.
- [RolesPage.tsx](file:///D:/demo/Gaming__software-/frontend/GamingCafeAdmin/src/pages/RolesPage.tsx)
  - Added `loading` and `error` (`readApiError`) feedback states and `UI Role: Owner` / `Manager` / `Cashier` subtitles per role card.
- [SettingsPage.tsx](file:///D:/demo/Gaming__software-/frontend/GamingCafeAdmin/src/pages/SettingsPage.tsx)
  - Added `unquote` helper, `loadError` banner, `loadSettings()`, and automatic refresh after `handleSave` / `saveTax`.
  - Added read-only **Current Tax Configuration (Read-Only)** panel for non-`SUPER_ADMIN` users.
  - Added **Verify live quote** trigger calling `fetchSessionPriceQuote` (`GET /api/sessions/calculate-price`) and rendering server-returned rate name, base amount, tax percentage/method (`INCLUSIVE`/`EXCLUSIVE`), tax amount, and total quote (or `verifyQuoteError` alert on failure).
- [types/index.ts](file:///D:/demo/Gaming__software-/frontend/GamingCafeAdmin/src/types/index.ts)
  - Added `taxMethod?: string` and `roundingRule?: string` to `PriceQuote`.
- [api-error.ts](file:///D:/demo/Gaming__software-/frontend/GamingCafeAdmin/src/services/api-error.ts)
  - Updated `readApiError` to also inspect `.response` on response-shaped API error objects cleanly alongside `isAxiosError`.
- Tests added/updated:
  - [CustomerAndStaff.test.tsx](file:///D:/demo/Gaming__software-/frontend/GamingCafeAdmin/src/pages/__tests__/CustomerAndStaff.test.tsx)
  - [SettingsTax.test.tsx](file:///D:/demo/Gaming__software-/frontend/GamingCafeAdmin/src/pages/__tests__/SettingsTax.test.tsx)

---

## Completed Backend Changes

- [customerService.cs](file:///D:/demo/Gaming__software-/backend/GamingCafeApi/Services/customerService.cs)
  - Hardened `SaveAsync`: trims `Name`/`Phone`/`Email`, rejects blank names (`ArgumentException`), enforces case-insensitive uniqueness for non-empty `Phone` and `Email` excluding self (`InvalidOperationException`), and translates unique constraint `DbUpdateException` into `InvalidOperationException`.
- [customerController.cs](file:///D:/demo/Gaming__software-/backend/GamingCafeApi/Controllers/customerController.cs)
  - Maps `ArgumentException` to `400 BadRequest` and `InvalidOperationException` (duplicate phone/email) to `409 Conflict` in `SaveAsync`.
- [AuthControllers.cs](file:///D:/demo/Gaming__software-/backend/GamingCafeApi/Controllers/AuthControllers.cs) (`UsersController`)
  - `GET /api/users`: added optional `search`, `role`, `isActive`, `offset`, `limit` (`1..100`) filtering while keeping array response compatibility.
  - `POST /api/users`: validates username (`3..100`), password (`>= 8`), email format, permitted roles (`SUPER_ADMIN`, `ADMIN`, `STAFF`), blocks `ADMIN` from assigning `ADMIN`/`SUPER_ADMIN` (`403 Forbidden`), rejects duplicates (`409 Conflict`), logs `USER_CREATED`, returns created DTO (`201 Created`).
  - `PUT /api/users/{id:guid}` & `PUT /api/users/{id:guid}/roles`: allows updating email, active status, and assigned roles with `Role` navigation populated cleanly on `UserRole`, enforces `ADMIN` escalation guards (`403`), prevents self-deactivation and removing/deactivating the last active `SUPER_ADMIN` (`409 Conflict`), and writes `USER_UPDATED` audit log entries.
  - `PUT /api/users/{id:guid}/status`: enforces escalation guards (`403`), self-deactivation and last active `SUPER_ADMIN` guards (`409`), and writes `USER_STATUS_UPDATED` audit log entries.
- Pre-existing PR #30 (`8ac892e`) merge defect repairs required for compilation and test execution:
  - [SharedDtos.cs](file:///D:/demo/Gaming__software-/client/GamingCafeClientShared/DTOs/SharedDtos.cs): removed duplicate `Description` property on `SessionRateDto`.
  - [Services.cs](file:///D:/demo/Gaming__software-/backend/GamingCafeApi/Services/Services.cs): aligned `IPricingEngine.CalculateSessionPriceAsync` and `IGamingSessionService.CalculatePriceAsync` with optional `Guid? rateId = null`, added `IConfiguration? configuration = null` parameter on `GamingSessionService` constructor, removed duplicate `Description` initializer in `GetRatesAsync`.
  - [BillingService.cs](file:///D:/demo/Gaming__software-/backend/GamingCafeApi/Services/BillingService.cs): restored optional filter parameters on `ListInvoicesAsync`, restored `reference` parameter and `Serializable` transaction handling on `ConfirmCashAsync`/`RecordCashAsync`/`RecordCashRefundAsync` with ambient transaction guard (`db.Database.CurrentTransaction == null`), and forwarded `reason`/`reference` to `RecordCashRefundAsync`.
  - [AdminSessionSnapshotTests.cs](file:///D:/demo/Gaming__software-/Tests/IntegrationTests/AdminSessionSnapshotTests.cs), [BusinessModulesTests.cs](file:///D:/demo/Gaming__software-/Tests/BackendTests/BusinessModulesTests.cs), [SessionPricingAndLifecycleTests.cs](file:///D:/demo/Gaming__software-/Tests/BackendTests/SessionPricingAndLifecycleTests.cs), [SessionManagerHttpTests.cs](file:///D:/demo/Gaming__software-/Tests/IntegrationTests/SessionManagerHttpTests.cs): repaired merge-conflicted test compilation errors from `8ac892e`.
- Backend & Integration tests added:
  - [CustomerStaffRoleTests.cs](file:///D:/demo/Gaming__software-/Tests/BackendTests/CustomerStaffRoleTests.cs)
  - [PostgreSqlIntegrationTests.cs](file:///D:/demo/Gaming__software-/Tests/IntegrationTests/PostgreSqlIntegrationTests.cs) (`UsersAndCustomers_EnforceRbacEscalationGuards_AndDuplicateValidation_OverHttp`)
  - [PricingPostgreSqlIntegrationTests.cs](file:///D:/demo/Gaming__software-/Tests/IntegrationTests/PricingPostgreSqlIntegrationTests.cs) (`Api_TaxSettingsUpdateBySuperAdmin_PersistsAndUpdatesCalculatePriceQuote`)

---

## Database Verification & Schema Notes

- **No new EF Core migrations were needed.** Existing PostgreSQL tables (`customers`, `users`, `roles`, `user_roles`, `system_settings`, `audit_logs`, `gaming_sessions`, `session_invoices`, `session_payments`, `pricing_quotes`) already support all Tasks 1–7 entities and constraints.
- **Production database `gamingcafe_` was left completely untouched.**
- All PostgreSQL verification ran against an ephemeral isolated scratch database (`gcms_tasks17_scratch_315aea4a`) created on PostgreSQL 16, migrated via `dotnet ef database update --no-build --configuration Release` through `20261208120000_SessionFinalInvoices`, and dropped after test completion.

---

## APIs Integrated & Verified

- **Customers:** `GET /api/customers?search=&offset=&limit=`, `POST /api/customers`, `PUT /api/customers/{id}`, `GET /api/customers/{id}/sessions`
- **Customer Invoices & Payments:** `GET /api/billing/invoices?customerId=`, `GET /api/billing/invoices/payments?customerId=`
- **Staff & Roles:** `GET /api/users?search=&role=&isActive=&offset=&limit=`, `POST /api/users`, `PUT /api/users/{id}`, `PUT /api/users/{id}/roles`, `PUT /api/users/{id}/status`, `GET /api/roles`
- **Tax Settings & Quote Verification:** `GET /api/settings`, `PUT /api/settings/{key}`, `GET /api/settings/billing/validation`, `GET /api/sessions/calculate-price`

---

## Build & Test Results

### Builds
| Project | Command | Exit Code | Result |
| :--- | :--- | :---: | :--- |
| Frontend (`GamingCafeAdmin`) | `npm.cmd run build` | `0` | Passed (`tsc && vite build`, `2728` modules) |
| Backend API (`GamingCafe.Api`) | `dotnet build backend/GamingCafeApi/GamingCafe.Api.csproj -c Release --no-restore` | `0` | Passed (`0 Warning(s)`, `0 Error(s)`) |
| Integration Tests | `dotnet build Tests/IntegrationTests/GamingCafe.IntegrationTests.csproj -c Release --no-restore` | `0` | Passed (`0 Warning(s)`, `0 Error(s)`) |

### Automated Test Suites (Post-Final-Edit)
| Suite | Command / Filter | Result | Breakdown / Notes |
| :--- | :--- | :---: | :--- |
| **Frontend Vitest** | `npm.cmd test` (`vitest run`) | **PASS (Exit 0)** | **24 / 24** test files, **232 / 232** tests passed (includes 5 new `CustomerAndStaff.test.tsx` tests and 8 `SettingsTax.test.tsx` tests). |
| **SecurityTests** | `dotnet test Tests/SecurityTests/GamingCafe.SecurityTests.csproj -c Release --no-restore` | **PASS (Exit 0)** | **16 passed, 0 failed, 0 skipped (16 total)**. |
| **BackendTests (Focused)** | `dotnet test Tests/BackendTests/GamingCafe.Api.Tests.csproj -c Release --no-build --filter FullyQualifiedName~CustomerStaffRoleTests` | **PASS (Exit 0)** | **2 passed, 0 failed, 0 skipped (2 total)** (`CustomerService_ValidatesRequiredName_AndRejectsDuplicatePhoneOrEmail`, `UsersController_EnforcesRoleEscalationGuards_AndLastSuperAdminProtection`). |
| **BackendTests (Full)** | `dotnet test Tests/BackendTests/GamingCafe.Api.Tests.csproj -c Release --no-restore` | Partial (Exit 1) | **212 passed, 3 failed, 0 skipped (215 total)**. All 3 failures are pre-existing baseline/merge issues: 2x `"ACKNOWLEDGED"` status rejection (`JwtAndAuthTests.AcknowledgeCommand_...`, `SessionPricingAndLifecycleTests.RemoteCommandsAndAcknowledgements_...`) and 1x pre-existing PR #30 `PricingEngine` rate selection issue (`PricingEngine_SelectsRequestedRateAndIncludesSignedQuoteMetadata`: returns `"Test rate"` instead of requested `"VIP RTX 4090"`). |
| **PostgreSQL IntegrationTests** | `dotnet test Tests/IntegrationTests/GamingCafe.IntegrationTests.csproj -c Release --no-build --filter "FullyQualifiedName~PostgreSqlIntegrationTests|FullyQualifiedName~PricingPostgreSqlIntegrationTests|FullyQualifiedName~SessionManagerHttpTests"` (isolated scratch DB `gcms_tasks17_scratch_315aea4a`) | Partial (Exit 1) | **19 passed, 7 failed, 0 skipped (26 total)**. **All Tasks 1–7 integration tests passed:** `UsersAndCustomers_EnforceRbacEscalationGuards_AndDuplicateValidation_OverHttp`, `Customers_AdminCanCreateSearchAndDeactivate_StaffCanOnlyRead`, `Api_TaxSettingsUpdateBySuperAdmin_PersistsAndUpdatesCalculatePriceQuote`, and all 3 `SessionManagerHttpTests`. The 7 pre-existing failures are environment/assumption mismatches on a freshly migrated scratch DB: 5x FK violation on unseeded `00000000-...100` (`audit_logs_user_id_fkey` / `pricing_quotes_created_by_user_id_fkey`), 1x `Sequence contains no elements` for unseeded `Username == "admin"`, and 1x parallel execution interference in `PostgreSql_NetworkTypes_SessionLifecycle_InvoicePayment_And_TransactionRollback` (`NetPaymentsAsync()` observed `460.00m` instead of `280.00m` due to `SessionManagerHttpTests`'s `180.00m` concurrent payment). |

---

## Remaining Blockers / Notes

1. **Pre-existing `BackendTests` failures (3):** Unrelated to Tasks 1–7 (`"ACKNOWLEDGED"` command ack status rejection x2, `PricingEngine` `rateId` selection returning default `"Test rate"` x1 from PR #30 merge `8ac892e`).
2. **Pre-existing `IntegrationTests` data assumptions (7):** Six pre-existing tests assume an `"admin"` user / `00000000-0000-0000-0000-000000000100` user already seeded in the target database, and one asserts global `NetPaymentsAsync()` assuming sequential execution with `SessionManagerHttpTests`.
3. **Production DB untouched:** Pending EF Core migrations on the separate local `gamingcafe_` database (if any remain from previous tasks) were not touched or modified during Tasks 1–7 testing.

