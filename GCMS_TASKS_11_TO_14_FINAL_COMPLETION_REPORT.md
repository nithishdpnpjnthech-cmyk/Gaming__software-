# GCMS – Tasks 11–14 Final Completion Report (Notifications, M04 Reporting, K04 Permissions & Customer Wallet)

- **Project:** Gaming Café Management System (GCMS)
- **Repository:** `D:\demo\Gaming__software-`
- **Branch:** `Dev-amr`
- **Base Commit:** `c226887` (`feat: complete customer staff and tax settings integration`)
- **Date:** 2026-12-09
- **Working Tree State:** Uncommitted implementation & verification changes preserved on `Dev-amr` (no commits, no pushes, no branch switches, production `gamingcafe_` DB untouched).

---

## 1. Executive Task Classification

| Task | Scope | Technical Implementation | External Dependency / Sign-Off Status | Overall Status |
| :--- | :--- | :--- | :--- | :--- |
| **Task 11** | User Notification Integration | **COMPLETE** | None — implemented end-to-end with PostgreSQL persistence (`user_notifications`), recipient isolation, outbox fanout, API & UI. | **COMPLETE** |
| **Task 12** | M04 Reporting Integration | **COMPLETE** | External M04 owner alignment/sign-off for any separate multi-branch/cost-basis contract (`cost_price` not present on `pos_products`). | **COMPLETE (GCMS-native M04)** — External M04 owner sign-off pending |
| **Task 13** | K04 Permission Contract Integration | **COMPLETE** | External Jira `GCMS-1103` owner review & formal sign-off remains external/open. | **COMPLETE (Technical)** — `GCMS-1103` owner sign-off pending |
| **Task 14** | M01/M02 Customer Wallet Integration | **COMPLETE (GCMS-native)** | External M01/M02 module owner contract sign-off / cross-module wallet sync remains external if an external M01/M02 service is later introduced. | **COMPLETE (GCMS-native Prepaid Wallet)** — External M01/M02 sign-off pending |

---

## 2. Database Schema & Safe Migration Details

Added additive EF Core migration [20261209140000_UserNotificationsAndCustomerWallets.cs](file:///D:/demo/Gaming__software-/backend/GamingCafeApi/Data/Migrations/20261209140000_UserNotificationsAndCustomerWallets.cs) with reversible `Down()` DDL and zero destructive operations:

1. **`user_notifications`** ([UserNotification](file:///D:/demo/Gaming__software-/backend/GamingCafeApi/Models/Entities.cs)):
   - `id uuid PK`, `recipient_user_id uuid NOT NULL FK -> users(id) ON DELETE CASCADE`, `source_outbox_id uuid NULL FK -> notification_outbox(id) ON DELETE SET NULL`, `title`, `message`, `notification_type`, `entity_type`, `entity_id`, `metadata_json`, `status ('UNREAD'|'READ')`, `is_read boolean`, `created_at_utc timestamptz`, `read_at_utc timestamptz`.
   - Unique index `uq_user_notifications_outbox_recipient (source_outbox_id, recipient_user_id)` prevents duplicate inbox notifications from repeated outbox fanout.
   - Check constraint `ck_user_notifications_read_consistency` guarantees `status`, `is_read`, and `read_at_utc` remain consistent.
2. **`customer_wallets`** ([CustomerWallet](file:///D:/demo/Gaming__software-/backend/GamingCafeApi/Models/Entities.cs)):
   - `id uuid PK`, `customer_id uuid NOT NULL UNIQUE FK -> customers(id) ON DELETE RESTRICT`, `currency varchar(10) ('^[A-Z]{3}$')`, `balance numeric(12,2) CHECK (balance >= 0)`, `status ('ACTIVE'|'FROZEN')`, `created_at_utc`, `updated_at_utc`, `row_version`.
3. **`wallet_transactions`** ([WalletTransaction](file:///D:/demo/Gaming__software-/backend/GamingCafeApi/Models/Entities.cs)):
   - Immutable ledger (`TOP_UP`, `DEBIT`, `REFUND`, `REVERSAL`), `amount > 0`, `balance_before >= 0`, `balance_after >= 0`, `payment_method ('CASH'|'WALLET')`, `idempotency_key`, `invoice_id`, `session_id`, `session_payment_id`, `related_wallet_transaction_id`, `recorded_by_user_id`, `created_at_utc`.
   - Unique constraint `uq_wallet_transactions_wallet_idempotency (wallet_id, idempotency_key)` and arithmetic check `ck_wallet_transactions_balance_math`.
4. **Compatibility & Migration Checks Updated:**
   - Added `user_notifications`, `customer_wallets`, `wallet_transactions` to [DatabaseSchemaCompatibility.cs](file:///D:/demo/Gaming__software-/backend/GamingCafeApi/Data/DatabaseSchemaCompatibility.cs).
   - Mapped `Branch`, `UserNotification`, `CustomerWallet`, `WalletTransaction`, and PostgreSQL `BranchId` shadow properties on `Device`, `SessionRate`, `SessionPackage`, `GamingSession`, and `Customer` in [GamingCafeDbContext.cs](file:///D:/demo/Gaming__software-/backend/GamingCafeApi/Data/GamingCafeDbContext.cs).
   - Updated [PackagedMigrationTests.cs](file:///D:/demo/Gaming__software-/Tests/IntegrationTests/PackagedMigrationTests.cs) expected migration sequence to include `20261209140000_UserNotificationsAndCustomerWallets`.
   - **Note on Production DB (`gamingcafe_`):** Not modified during this task; all migration execution ran exclusively on disposable scratch PostgreSQL 16 databases (`gcms_tasks17_scratch_*`), which were dropped after testing.

---

## 3. Task-by-Task Implementation Details & Files Changed

### Task 11 – Persistent User Notification Inbox
- **Backend Service:** `NotificationService` in [NotificationsAndWalletServices.cs](file:///D:/demo/Gaming__software-/backend/GamingCafeApi/Services/NotificationsAndWalletServices.cs)
  - Idempotently fans out `AdminDashboard` `NotificationOutbox` events into per-user inbox records (filtering admin-only financial/settings alerts to `SUPER_ADMIN`/`ADMIN`, operational alerts to `SUPER_ADMIN`/`ADMIN`/`STAFF`).
  - Strict recipient isolation (`RecipientUserId == currentUserId`) on listing, unread counts, single `MarkRead`, and `MarkAllRead`.
- **Background Fanout:** Updated [NotificationOutboxDispatcher.cs](file:///D:/demo/Gaming__software-/backend/GamingCafeApi/BackgroundServices/NotificationOutboxDispatcher.cs) to materialize `UserNotification` rows atomically alongside outbox delivery.
- **API Controller:** [NotificationsController.cs](file:///D:/demo/Gaming__software-/backend/GamingCafeApi/Controllers/NotificationsController.cs) (`[Authorize(Roles = "SUPER_ADMIN,ADMIN,STAFF")]`):
  - `GET /api/notifications` (`offset`, `limit`, `status=ALL|UNREAD|READ`, `type`)
  - `GET /api/notifications/unread-count`
  - `POST /api/notifications/{id:guid}/read` (returns `404` for another user's ID or nonexistent ID)
  - `POST /api/notifications/read-all`
- **Frontend:**
  - Created [notifications-api.ts](file:///D:/demo/Gaming__software-/frontend/GamingCafeAdmin/src/services/notifications-api.ts).
  - Updated [NotificationsPage.tsx](file:///D:/demo/Gaming__software-/frontend/GamingCafeAdmin/src/pages/NotificationsPage.tsx) to show `My Inbox` (with unread count, `ALL`/`UNREAD`/`READ` filter, type search, Mark Read, Mark All Read) plus admin-only `Outbox Delivery Log` tab.
  - Updated [App.tsx](file:///D:/demo/Gaming__software-/frontend/GamingCafeAdmin/AdminDashboard/src/App.tsx) to query `/notifications/unread-count` and sync live shell bell badge via `gcms:notifications-changed`.

### Task 12 – M04 Multi-Branch & Inventory Reporting
- **Backend Controller:** Updated [ReportsController.cs](file:///D:/demo/Gaming__software-/backend/GamingCafeApi/Controllers/ReportsController.cs) (all endpoints restricted to `[Authorize(Roles = "SUPER_ADMIN,ADMIN")]`):
  - `GET /api/reports/branches`: Lists branches from persisted `branches` table.
  - `GET /api/reports/summary?range=&branchId=&fromUtc=&toUtc=`: Filters payments, invoices, sessions, devices, customers, rates, packages, and POS orders by optional `branchId` and custom UTC date window (`400 BadRequest` on inverted dates), and returns `branchBreakdown`, `posOrderCount`, `posSalesTotal`, `invoicedTotal`, `outstandingBalanceTotal`, `paymentMethodBreakdown`, `rateBreakdown`, and `dailySeries`.
  - `GET /api/reports/inventory?fromUtc=&toUtc=&categoryId=&movementType=&offset=&limit=`: Aggregates real `pos_products`, `pos_categories`, `pos_orders`, and `pos_stock_movements` (`SALE`, `RESTOCK`, `ADJUSTMENT`, `REVERSAL`). Explicitly reports `stockRetailValue` (`SellingPrice * StockQuantity`) and `costValuationAvailable: false` (`valuationBasisNote`), because `pos_products` has no unit purchase cost column.
  - `GET /api/reports/export/sessions.csv` & `GET /api/reports/export/inventory.csv`: CSV exports matching report filters with formula-injection neutralization.
- **Frontend:** Updated [ReportsPage.tsx](file:///D:/demo/Gaming__software-/frontend/GamingCafeAdmin/src/pages/ReportsPage.tsx) with branch dropdown, `From date` / `To date` controls, `Branch Breakdown` table, `POS Sales` display, `POS Inventory & Stock Movements` metrics/tables/filter, retail valuation honesty note, and `Export Inventory CSV`.

### Task 13 – K04 Permission Matrix Alignment & `GCMS-1103` Sign-Off Checklist
- **Backend Matrix & RBAC Hardening:**
  - Added `PermissionMatrixCatalog.All` and `GET /api/roles/matrix` in [AuthControllers.cs](file:///D:/demo/Gaming__software-/backend/GamingCafeApi/Controllers/AuthControllers.cs), synchronized across all backend endpoints (`Customer Read & History`, `Customer Create & Update`, `Staff Management`, `Role Assignment`, `Tax Settings`, `Pricing Rates & Packages`, `Business Policies`, `Audit Logs`, `Notifications`, `Financial Reports`, `Inventory Reports`, `Wallet Operations`, `Refunds & Voids`).
  - Hardened `ReportsController.GetNotifications` (`/api/reports/notifications`) to `[Authorize(Roles = "SUPER_ADMIN,ADMIN")]` so `STAFF` cannot read system-wide outbox diagnostics, while keeping `/api/notifications` (`RecipientUserId`-isolated personal inbox) open to `STAFF+`.
- **Frontend Matrix:** Updated [RolesPage.tsx](file:///D:/demo/Gaming__software-/frontend/GamingCafeAdmin/src/pages/RolesPage.tsx) to render the K04 Backend & UI Capability Matrix (`Owner`, `Manager`, `Cashier`).
- **Owner Sign-Off Checklist (`GCMS-1103` — External Approval Pending):**
  1. Confirm `STAFF` (`Cashier`) receives `403 Forbidden` on `/api/users`, `/api/roles/*`, `/api/pricing/*` writes, `/api/settings` writes, `/api/devices/logs/audit`, `/api/reports/*`, `/api/customers` POST/PUT, `/api/billing/invoices/*/cash-refunds|wallet-refunds|void`, and `/api/customers/*/wallet/top-ups`.
  2. Confirm `ADMIN` (`Manager`) cannot escalate roles to `SUPER_ADMIN` or deactivate `SUPER_ADMIN` accounts.
  3. Confirm self-demotion and last-`SUPER_ADMIN` safeguards cannot be bypassed.
  4. Record formal K04 owner approval directly on Jira `GCMS-1103` after external review.

### Task 14 – Customer Prepaid Wallet (GCMS-Native Implementation)
- **Backend Service & DI:** Added `CustomerWalletService` in [NotificationsAndWalletServices.cs](file:///D:/demo/Gaming__software-/backend/GamingCafeApi/Services/NotificationsAndWalletServices.cs) and registered both `NotificationService` and `CustomerWalletService` in [Program.cs](file:///D:/demo/Gaming__software-/backend/GamingCafeApi/Program.cs).
  - Enforces PostgreSQL `IsolationLevel.Serializable` with retry on serialization failure (`40001`/`40P01`) and unique violation idempotency replay.
  - Rejects guest sessions (`CustomerId == null`), inactive customers, frozen wallets (`FROZEN`), negative/zero/3-decimal amounts, and debits exceeding wallet balance or remaining invoice balance.
  - Writes immutable `WalletTransaction`, matching `SessionPayment` (`PaymentMethod = "WALLET"`), updated `SessionInvoice` / `GamingSession` statuses, `AuditLog`, and `NotificationOutbox`.
- **API Controller:** [WalletController.cs](file:///D:/demo/Gaming__software-/backend/GamingCafeApi/Controllers/WalletController.cs):
  - `GET /api/customers/{customerId:guid}/wallet` (`SUPER_ADMIN,ADMIN,STAFF`)
  - `GET /api/customers/{customerId:guid}/wallet/transactions` (`SUPER_ADMIN,ADMIN,STAFF`)
  - `POST /api/customers/{customerId:guid}/wallet` (`SUPER_ADMIN,ADMIN`)
  - `POST /api/customers/{customerId:guid}/wallet/top-ups` (`SUPER_ADMIN,ADMIN`)
  - `POST /api/billing/invoices/{invoiceId:guid}/wallet-debits` (`SUPER_ADMIN,ADMIN,STAFF`)
  - `POST /api/billing/invoices/{invoiceId:guid}/wallet-refunds` (`SUPER_ADMIN,ADMIN`, requires reason)
- **Frontend:**
  - Created [wallet-api.ts](file:///D:/demo/Gaming__software-/frontend/GamingCafeAdmin/src/services/wallet-api.ts).
  - Enabled `PREPAID_WALLET_STATUS.available = true` in [session-billing-api.ts](file:///D:/demo/Gaming__software-/frontend/GamingCafeAdmin/src/services/session-billing-api.ts).
  - Integrated wallet provisioning, cash top-up form, and wallet transaction ledger in [customerPage.tsx](file:///D:/demo/Gaming__software-/frontend/GamingCafeAdmin/src/pages/customerPage.tsx).
  - Integrated `Pay with Prepaid Wallet` and `Refund to Prepaid Wallet` in [BillingPage.tsx](file:///D:/demo/Gaming__software-/frontend/GamingCafeAdmin/src/pages/BillingPage.tsx).
  - Enabled `WALLET_NOW` settlement for registered customers (keeping guests disabled cleanly, and `UPI`/`CARD`/`SPLIT` disabled until gateway settlement exists) in [SessionsPage.tsx](file:///D:/demo/Gaming__software-/frontend/GamingCafeAdmin/src/pages/SessionsPage.tsx).

---

## 4. Test & Build Verification (Observed Post-Final-Edit)

### Builds
| Artifact | Command | Result |
| :--- | :--- | :--- |
| Backend API Release | `dotnet build D:\demo\Gaming__software-\backend\GamingCafeApi\GamingCafe.Api.csproj -c Release` | **PASS** (`0 Warning(s)`, `0 Error(s)`) |
| IntegrationTests Release | `dotnet build D:\demo\Gaming__software-\Tests\IntegrationTests\GamingCafe.IntegrationTests.csproj -c Release` | **PASS** (`0 Warning(s)`, `0 Error(s)`) |
| Frontend Production Bundle | `npm.cmd run build` (`tsc && vite build`) | **PASS** (`2731 modules transformed`, built in `5.50s`) |

### Automated Test Suites
| Suite | Scope / Notes | Result |
| :--- | :--- | :--- |
| **Frontend Vitest** | `npm.cmd test -- --run` (includes updated [OperationsModules.test.tsx](file:///D:/demo/Gaming__software-/frontend/GamingCafeAdmin/src/pages/__tests__/OperationsModules.test.tsx), [CustomerAndStaff.test.tsx](file:///D:/demo/Gaming__software-/frontend/GamingCafeAdmin/src/pages/__tests__/CustomerAndStaff.test.tsx), [BillingAndSessions.test.tsx](file:///D:/demo/Gaming__software-/frontend/GamingCafeAdmin/src/pages/__tests__/BillingAndSessions.test.tsx)) | **PASS**: `25/25` files, `239/239` tests passed (`0 failed`) |
| **SecurityTests** | `dotnet test D:\demo\Gaming__software-\Tests\SecurityTests\GamingCafe.SecurityTests.csproj -c Release` (includes [K04AuthorizationMatrixTests.cs](file:///D:/demo/Gaming__software-/Tests/SecurityTests/K04AuthorizationMatrixTests.cs)) | **PASS**: `19/19` passed (`0 failed`, `0 skipped`) |
| **BackendTests (Full)** | `dotnet test D:\demo\Gaming__software-\Tests\BackendTests\GamingCafe.Api.Tests.csproj -c Release` (includes [NotificationsAndWalletTests.cs](file:///D:/demo/Gaming__software-/Tests/BackendTests/NotificationsAndWalletTests.cs)) | `216 passed, 3 failed, 0 skipped (219 total)`. **Zero new regressions**: all 3 `NotificationsAndWalletTests`, `CustomerStaffRoleTests`, and `BusinessModulesTests` passed; the 3 failures are pre-existing baseline failures (`AcknowledgeCommand_EnforcesWakeScheduledAndDistinctFailureRejectedUnsupportedRules`, `RemoteCommandsAndAcknowledgements_DoNotAlterActiveOrPausedSessionTimers`, `PricingEngine_SelectsRequestedRateAndIncludesSignedQuoteMetadata`). |
| **PostgreSQL Integration (Focused Tasks 11–14 + HTTP Cash)** | `run_pg_tests.ps1` applying all 18 EF migrations (including `20261209140000_UserNotificationsAndCustomerWallets`) on isolated scratch PostgreSQL 16 DB (`gcms_tasks17_scratch_a0629844`, dropped after run), running `Tasks11To14PostgreSqlTests|SchemaCompatibilityTests|SessionManagerHttpTests` | **PASS**: `9 passed, 0 failed, 1 skipped` (`SchemaCompatibilityTests.GuardRejectsPendingAndMissingObjectsAndAcceptsMigratedSchema` skipped by `BranchFoundationFact` guard when unset). All 3 tests in [Tasks11To14PostgreSqlTests.cs](file:///D:/demo/Gaming__software-/Tests/IntegrationTests/Tasks11To14PostgreSqlTests.cs) (user inbox isolation, M04 branch/inventory reports + K04 HTTP `401`/`403` matrix, and wallet top-up + `Serializable` concurrent debit + refund) passed on live PostgreSQL 16. |
| **PostgreSQL Integration (Broader PG Suite on Unseeded Scratch DB)** | Earlier run including legacy `PostgreSqlIntegrationTests` & `PricingPostgreSqlIntegrationTests` against unseeded scratch DB | `24 passed, 6 failed, 1 skipped (31 total)`; all 6 legacy failures were missing pre-seeded `"admin"` / `00000000-...-0100` user row FK assumptions on an empty migrated DB. |
| **Git Diff Whitespace Check** | `git diff --check` | **PASS** (no whitespace/conflict marker errors) |

---

## 5. Manual Browser Verification Checklist (Not Executed Automatically)

No live Playwright/browser end-to-end run was executed in this turn; perform the following manual UI walkthrough after applying migration `20261209140000_UserNotificationsAndCustomerWallets` cleanly to a test environment:
1. Sign in as `Owner`/`Manager`, confirm bell badge matches `/notifications` inbox count, mark individual and all notifications read, refresh, and verify read state persists.
2. Switch to `Cashier` (`STAFF`), confirm `/notifications` shows only `Cashier` inbox (no `Outbox Delivery Log` tab) and restricted routes (`/reports`, `/roles`, `/audit-logs`, `/settings`) remain blocked.
3. On `/reports`, filter by Branch and custom date range, verify Branch Breakdown & POS Inventory metrics + `Export Sessions CSV` / `Export Inventory CSV`.
4. On `/roles`, verify `K04 Backend & UI Capability Matrix` renders cleanly.
5. On `/customers`, provision wallet and top up cash; on `/sessions/manage`, select the registered customer, confirm `Prepaid Wallet` settlement option is enabled (and disabled for walk-in guests), start quoted session, settle via `Pay with Prepaid Wallet`; on `/billing`, verify wallet ledger, payment history, receipt print, and `Refund to Prepaid Wallet`.

