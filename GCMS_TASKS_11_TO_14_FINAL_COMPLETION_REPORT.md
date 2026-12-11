# GCMS Tasks 11–14 final completion report

10 December 2026 · `Dev-amr` · starting and final HEAD `04f2bf4` · 15 ahead, 0 behind `origin/Dev-amr`.

| Task | Status | Work and open acceptance |
|---|---|---|
| 11 · API coordination | PENDING EXTERNAL APPROVAL | Recorded routes, DTOs, role boundaries, persistence, failure responses and exact decisions for Manjunath. Verified conversion against the current contract. [API coordination](GCMS_API_COORDINATION_TASK_11.md) |
| 12 · Module coordination | PARTIALLY COMPLETED | Revalidated wallet persistence and existing POS and session billing. Jira identifies Manjunath as M05 and M06 assignee, both To Do with zero visible comments or issue links. J01 remains In Progress and its earlier shell review is recorded. M01, Project Lead/M05, M06 and current J01 approvals remain open. [Module coordination](GCMS_MODULE_COORDINATION_TASK_12.md) |
| 13 · Persistence verification | PARTIALLY COMPLETED | Actual login, booking conversion, duplicate suppression, invoice linkage and database re-fetch passed. Membership, loyalty and standalone POS invoice persistence remain blocked by external contracts. [Persistence matrix](GCMS_PERSISTENCE_VERIFICATION_TASK_13.md) |
| 14 · Testing and documentation | PARTIALLY COMPLETED | Completed builds, suites and failure analysis. Two backend and three security baseline failures remain. |

## Implementation and persistence

Booking conversion previously committed session creation before saving the booking link. Conversion now locks the booking row and commits the existing session start, session invoice, booking update and audit together on PostgreSQL. Edit, confirm and cancel participate in booking row locking. Existing post-commit session actions are deferred until the database commit. A repeated conversion follows the existing 409 state contract. [Booking service](backend/GamingCafeApi/Services/BookingsGamesTournamentsServices.cs) · [Session service](backend/GamingCafeApi/Services/Services.cs)

The conversion integration test logs in through `POST /api/auth/login` as Staff. It verifies 409 for a pending booking, 400 for a confirmed booking above the hourly session limit, and one 200 plus one 409 for concurrent valid conversions. The failed 400 leaves the confirmed booking with zero sessions. Direct database reads confirm exactly one session for the booking's device, the saved `CONVERTED` status and session UUID, and the linked session invoice with an 18% rate snapshot and matching total. The fresh booking GET returns the persisted session UUID. The session invoice belongs to the existing gaming session billing flow. [Integration test](Tests/IntegrationTests/Tasks11To14PostgreSqlTests.cs)

Wallet top-up replay returns the stored transaction ID. Concurrent debit accepts one operation, and the refund restores the persisted balance. Stock and POS assertions verify safe replays, cancellation reversal, stock conflict containment, and fresh API reads. [Integration test suite](Tests/IntegrationTests/Tasks11To14PostgreSqlTests.cs)

The final selected suite used `gcms_pos_test_730256653c854ca0b52983f6a2dc79c8`. Migrations and seed succeeded and the harness dropped the database. The initial conversion run used and dropped `gcms_pos_test_f7c75f0fda0842af9f655b791c96ae50`. Production `gamingcafe_` stayed outside all test runs.

## Live browser verification

**COMPLETED for the recorded role and reload checks.** Chrome ran the real Vite frontend and ASP.NET API with temporary Owner, Manager and Cashier accounts in `gcms_pos_test_e1cb8a4869f0492e95fe51bd8a29adfe`. Each role signed in through the rendered form, visited the dashboard shell, bookings, Food & POS and Session Manager, opened the customer directory through the legacy member link, reloaded the customer page and signed out through the shell. After reload, browser network events showed successful fresh GETs of the customer's wallet and transaction history. Each role saw INR 137.00 and ledger reference `BROWSER-GCMS`. PostgreSQL independently returned balance 137.00 and one ledger entry.

Cashier saw restricted Settings access and no user-management navigation or customer save button. Authenticated API requests returned 403 for Cashier user listing, customer creation, wallet credit and POS category creation. Settings reads returned 200 for all roles. A settings write returned 200 for Owner and 403 for Manager and Cashier. Requests without an authenticated session returned 401. The legacy member link resolved to Customers without rendering a membership plan or loyalty-point ledger. The browser run checked route access and wallet readback. Conversion, POS writes, inventory concurrency and session invoice persistence were verified in the PostgreSQL integration suite.

The guarded harness launched the Release API with `dotnet bin/Release/net10.0/GamingCafe.Api.dll --urls http://127.0.0.1:15268`, Vite with `node node_modules/vite/bin/vite.js --host 127.0.0.1 --port 15173 --strictPort`, and a temporary Chrome DevTools client with Node. The isolated headless Chrome process needed its internal sandbox disabled to run inside the workspace runner; browser requests stayed on loopback. The temporary processes stopped and the database was dropped. Earlier browser attempts also ran on disposable databases, which the harness dropped.

## Failure analysis

- **Fixed** `PricingEngine_SelectsRequestedRateAndIncludesSignedQuoteMetadata`. The hourly limit present in the existing frontend and historical backend was missing from the current server path. Restored the shared 720-minute check for hourly pricing. Package pricing retains its existing branch. Booking conversion maps its validation failure to HTTP 400. The independent pricing reproduction passed after the fix.
- **Unchanged** `AcknowledgeCommand_EnforcesWakeScheduledAndDistinctFailureRejectedUnsupportedRules` and `RemoteCommandsAndAcknowledgements_DoNotAlterActiveOrPausedSessionTimers`. Both independently reproduced the legacy `ACKNOWLEDGED` expectation. Current command processing requires an allowed outcome and preserves R01/R02 correlation and status validation. The repository already documents this contract difference. [Device flow contract](docs/DEVICE-FLOW-CHECK.md) · [Prior K04 verification](Documentation/Verification/Task_1103_K04_Security_Verification.md)
- **Unchanged** all three `TlsCertificateValidationTests` fail during the Windows default-key-storage import of an in-memory PKCS#12 leaf fixture at line 66. Export and import both use the empty-password path. Failure precedes the application HTTPS, hostname, trust, rotation and ACL assertions. This is consistent with a Windows key-store or runner dependency. The precise Windows provisioning dependency could not be isolated. Application TLS, fixture key flags and security assertions were preserved. [TLS fixture](Tests/SecurityTests/TlsCertificateValidationTests.cs)

## Commands and actual results

| Command | Previous | Final |
|---|---:|---:|
| `npm.cmd test` from `frontend/GamingCafeAdmin` | 277 passed | 277 passed, 31 files |
| `npm.cmd run build` from `frontend/GamingCafeAdmin` | Passed | TypeScript and Vite passed |
| `dotnet build backend/GamingCafeApi -c Release` | Passed | Passed, 0 warnings and errors |
| `dotnet test Tests/BackendTests -c Release` | 219 passed, 3 failed | 220 passed, 2 failed |
| `dotnet test Tests/SecurityTests -c Release` | 17 passed, 3 failed | 17 passed, 3 failed |
| `dotnet test Tests/IntegrationTests/GamingCafe.IntegrationTests.csproj -c Release --no-restore --filter 'FullyQualifiedName~PostgreSql\|FullyQualifiedName~M02FinalInvoice'` | 38 passed | 39 passed, 0 failed or skipped |
| `git diff --check` | Passed | Passed |

Independent reproductions used `dotnet test Tests/BackendTests -c Release --no-build --filter FullyQualifiedName~<test name>` for each backend case, and `dotnet test Tests/SecurityTests -c Release --no-build --filter FullyQualifiedName~TlsCertificateValidationTests` for the TLS fixture class. Scratch schema setup used `dotnet ef database update --project backend/GamingCafeApi --configuration Release --no-build` and `psql -f Database/Seeds/02_seeds.sql` against the guarded scratch target. The same backend assembly was run again with `--no-build` to confirm the final backend count. No suite regression was observed.

## External dependencies

Manjunath's recorded API decisions are still required. M01 wallet technical coverage awaits sign-off. Project Lead/M05 approval needs a membership lifecycle and loyalty accrual/redemption/expiry contract. M06 needs the standalone order/payment/invoice reference, number issuance and uniqueness, tax/discount rules and reversal or void behavior. J01 current-build sign-off remains open after the earlier review. No messages or approvals were recorded on behalf of an owner.

## Files and Git

Preserved prior working-tree updates and the historical report reproduced below. This follow-up changes the booking service, conversion controller, hourly pricing service and integration tests. It updates this report and the four reports from the previous run. The prior [Bookings UI](frontend/GamingCafeAdmin/AdminDashboard/src/features/bookings/pages/Bookings.tsx) and historical acceptance cross-references remain in the worktree. Final state is eight modified tracked files and four untracked reports. Nothing was staged, committed, merged, rebased or pushed.

---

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


## External dependency follow-up

The subsequent frontend unavailable-state checks passed 283 Vitest tests and the production build. See the external dependency checklist for approval requests and current release follow-up. [External dependency and sign-off checklist](GCMS_TASKS_11_TO_14_EXTERNAL_DEPENDENCY_CHECKLIST.md)
