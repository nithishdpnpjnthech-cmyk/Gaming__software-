# GCMS – Billing Integration Report (Tasks 11–15)

**Repository:** `D:\demo\Gaming__software-`  
**Branch:** `Dev-amr`  
**Base Commit:** `9b8b3cb` *(local working tree uncommitted, preserved cleanly)*  
**Scope:** Tasks 11–15 (Payment History & Balances, Duplicate/Concurrency Protection, Refund & Void Controls, Cash Drawer & Daily Close, M01/M02 Prepaid Wallet Contract)

---

## 1. Task-by-Task Implementation Status

| Task | Scope | Status | Summary of Implementation |
|---|---|---|---|
| **Task 11** | Payment History & Outstanding Balance | **COMPLETE** | Added filtered invoice & payment history retrieval (`GET /api/billing/invoices` filters: `status`, `customerId`, `sessionId`, `search`, `fromUtc`, `toUtc`; `GET /api/billing/invoices/payments` feed with invoice, customer, session/PC, method, type, reference, actor, status, timestamp) and upgraded `BillingPage` with an **Invoices / Payment history** toggle, filter bar, and backend-computed `PaidAmount` / `RemainingBalance`. |
| **Task 12** | Duplicate Payment Prevention & Transaction Validation | **COMPLETE** | Reused `session_payments.idempotency_key` unique index and `SessionInvoice` EF Core concurrency tokens (`InvoiceStatus`, `UpdatedAtUtc`), hardened `ConfirmCashAsync` & `ConfirmCashRefundAsync` with PostgreSQL `IsolationLevel.Serializable` transactions + `DbUpdateException` idempotency race recovery (retrying with the same key returns the original record; concurrent different-key over-payments fail cleanly with `409 Conflict`), validated positive `<= remaining` 2-decimal amounts, and guarded UI submissions via synchronous `inFlight` refs. |
| **Task 13** | Refund & Void Controls | **COMPLETE** | Added optional `Reason` & `Reference` persistence (`PaymentReference` + `AuditLogs`) on `ConfirmCashRefundAsync` (`POST /api/billing/invoices/{id}/cash-refunds`), enforced full-cash-balance and single-refund rules, implemented `VoidInvoiceAsync` (`POST /api/billing/invoices/{id}/void`) transitioning unpaid `ISSUED` invoices with zero net paid to `CANCELLED` (preserving payment failure history and auditing `INVOICE_VOIDED`), and wired confirmation + `ADMIN`/`SUPER_ADMIN` UI RBAC in `BillingPage`. |
| **Task 14** | Cash Drawer & Daily Closing | **COMPLETE** | Verified existing backend `CashDrawerService` + `BusinessModulesController` (`/api/cash-drawer/*`) entities (`CashDrawerShifts`, `CashDrawerMovements`), added `GetReconciliationSummaryAsync` (`GET /api/cash-drawer/reconciliation`) reconciling live `SessionPayments` (`CASH` `PAID` / `REFUNDED`), shift adjustments, and daily net cash totals, hardened `CloseShiftAsync` with `Serializable` transaction, and updated `CashDrawer` UI with live reconciliation cards, `Cashier`/`STAFF` adjustment gating, and closing confirmation. |
| **Task 15** | M01/M02 API Contract Coordination | **BLOCKED (UI Honest / Contract Ready)** | Confirmed no M01/M02 wallet schema or API exists on the backend yet. Kept **Prepaid Wallet (Unavailable)** disabled with a clear backend-dependency notice across `SessionsPage`, `StartForm`, and `BillingPage`. Authored the full M01/M02 integration contract below for backend/wallet owners. *(No coordination or external sign-off is claimed.)* |

---

## 2. Files Changed

### Backend & Shared
- `backend/GamingCafeApi/Services/BillingService.cs` — Extended `ListInvoicesAsync` filters; added `ListPaymentsAsync` & `VoidInvoiceAsync`; added PostgreSQL `IsolationLevel.Serializable` + `DbUpdateException` idempotent race recovery on `ConfirmCashAsync` & `ConfirmCashRefundAsync`; added refund `reason`/`reference` persistence; hardened `RecordPaymentFailureAsync` idempotency mismatch checks.
- `backend/GamingCafeApi/Controllers/BillingController.cs` — Extended `GET /api/billing/invoices` filters; added `GET /api/billing/invoices/payments`; added `Reason`/`Reference` to `CashConfirmation` and `[Authorize(Roles = "SUPER_ADMIN,ADMIN")] POST /api/billing/invoices/{id}/void`; enriched invoice `Payments` with `PaymentType`, `PaymentReference`, `RecordedByUserId`, `RecordedByUsername`, `CreatedAt`.
- `backend/GamingCafeApi/Services/FinanceAndOperationsServices.cs` — Added `GetReconciliationSummaryAsync`, `CashDrawerReconciliationDto`, `CashDrawerShiftReconciliationDto`; wrapped `CloseShiftAsync` in `IsolationLevel.Serializable` on Npgsql.
- `backend/GamingCafeApi/Controllers/BusinessModulesController.cs` — Added `GET /api/cash-drawer/reconciliation`.

### Frontend
- `frontend/GamingCafeAdmin/src/types/index.ts` — Enriched `InvoicePayment` (`paymentType`, `paymentReference`, `recordedByUserId`, `recordedByUsername`, `createdAt`) and added `PaymentHistoryRecord`.
- `frontend/GamingCafeAdmin/src/services/session-billing-api.ts` — Fixed `applyOfferToInvoice` body to `{ code }` (matching backend `ApplyOfferRequest`), added `listPaymentHistory`, invoice filter params, `voidInvoice`, and refund `reason`/`reference` params.
- `frontend/GamingCafeAdmin/src/pages/SessionsPage.tsx` — Fixed real-server response handling after `confirmCashPayment` and `applyOfferToInvoice` (refetches `getInvoice` rather than overwriting `InvoiceDetail` with payment/offer sub-records), added persistent per-attempt cash idempotency keys, and normalized UTF-8 encoding.
- `frontend/GamingCafeAdmin/src/pages/BillingPage.tsx` — Added Invoices/Payment history view tabs, filter bar (`search`, `status`, `paymentStatus`, `paymentMethod`, `customerId`, `sessionId`, `fromDate`, `toDate`), enriched per-payment row details, synchronous `inFlight` double-click prevention, refund `reason`/`reference` input, `Void invoice` control (`ADMIN`/`SUPER_ADMIN`), and fixed `apply-offer` payload `{ code }`.
- `frontend/GamingCafeAdmin/AdminDashboard/src/services/modulesApi.ts` — Added `CashDrawerReconciliationDto`, `CashDrawerShiftReconciliationDto`, and `cashDrawerApi.reconciliation()`.
- `frontend/GamingCafeAdmin/AdminDashboard/src/features/operations/CashDrawer.tsx` — Added live shift cash receipts/refunds & daily closing totals, `Owner`/`Manager` role gating for adjustments, and explicit confirmation + `inFlight` protection on shift close.

### Tests
- `Tests/BackendTests/BillingServiceTests.cs` — Added `PaymentHistory_And_InvoiceFilters_FilterByCustomerSessionStatusSearchAndDate`, `InvalidAmounts_And_MismatchedIdempotencyKeys_AreRejected`, and `VoidInvoice_And_RefundWithReason_PreserveHistoryAndEnforceGuards`.
- `Tests/BackendTests/BusinessModulesTests.cs` — Added `CashDrawer_ReconciliationSummary_CombinesSessionCashPaymentsRefundsAndMovements`.
- `Tests/IntegrationTests/SessionManagerHttpTests.cs` — Added `BillingWorkflow_ConcurrentPayments_RbacVoidAndRefund_AndCashDrawerReconciliationOverHttp` and extended `PricingQuoteToSessionStartAndPartialThenFullCashInvoiceWorkflow_PersistsAndValidatesOverHttp` with `/api/billing/invoices/payments` assertions.
- `frontend/GamingCafeAdmin/src/pages/__tests__/BillingAndSessions.test.tsx` — Added BillingPage filter, payment history tab, and STAFF vs ADMIN void/refund RBAC tests; aligned `apply-offer` expectation to `{ code }`.
- `frontend/GamingCafeAdmin/AdminDashboard/src/features/__tests__/BusinessModules.test.tsx` — Added `CashDrawer` daily reconciliation & cancel-close safety test.

---

## 3. APIs & DTOs Added or Reused

- **Reused & Extended:**
  - `GET /api/billing/invoices` — optional `offset`, `limit`, `sessionId`, `status`, `customerId`, `search`, `fromUtc`, `toUtc`
  - `GET /api/billing/invoices/{id}` — includes `PaidAmount`, `RemainingBalance`, session/customer/station/plan metadata, and `Payments`
  - `POST /api/billing/invoices/{id}/cash-confirmations` — `CashConfirmation(Amount, IdempotencyKey, AllowPartial, Reason?, Reference?)`
  - `POST /api/billing/invoices/{id}/payment-failures` — `PaymentFailureRequest(Amount, IdempotencyKey, Reason)`
  - `POST /api/billing/invoices/{id}/cash-refunds` — `[Authorize(Roles = "SUPER_ADMIN,ADMIN")]`, persists `PaymentReference` + audit `reason`/`reference`
  - `POST /api/billing/invoices/{invoiceId}/apply-offer` — `{ code }`
  - `GET /api/cash-drawer/current`, `GET /api/cash-drawer/shifts`, `POST /api/cash-drawer/shifts/open`, `POST /api/cash-drawer/shifts/{id}/movements`, `POST /api/cash-drawer/shifts/{id}/close`
- **Added:**
  - `GET /api/billing/invoices/payments` — paginated ledger rows (`PaymentHistoryRecord`) filterable by `invoiceId`, `sessionId`, `customerId`, `status`, `paymentMethod`, `search`, `fromUtc`, `toUtc`
  - `POST /api/billing/invoices/{id}/void` — `[Authorize(Roles = "SUPER_ADMIN,ADMIN")]`, `VoidInvoiceRequest(Reason)`
  - `GET /api/cash-drawer/reconciliation` — `CashDrawerReconciliationDto` (`ActiveShift` breakdown + daily totals)

---

## 4. Database Migrations

- **None created.** Voiding an unpaid invoice reuses the existing PostgreSQL schema status `'CANCELLED'` permitted by the `session_invoices.invoice_status` check constraint (`'DRAFT','ISSUED','PAID','PARTIALLY_PAID','CANCELLED','REFUNDED'`) and `gaming_sessions.payment_status` (`'PENDING','PAID','PARTIALLY_PAID','REFUNDED'`) in `Database/Scripts/04_business_session_schema.sql`, preserving full schema compatibility without destructive changes.
- All existing migrations through `20261207140000_SessionInvoiceFinalization` applied cleanly on an isolated PostgreSQL 16 scratch database (`gcms_tasks11_15_test_e2ead784`, dropped cleanly after verification).

---

## 5. Role and Permission Behavior

| Action | `STAFF` (`Cashier`) | `ADMIN` (`Manager`) | `SUPER_ADMIN` (`Owner`) | Enforcement |
|---|---|---|---|---|
| View Invoices & Payment History | Allowed | Allowed | Allowed | `[Authorize(Roles = "SUPER_ADMIN,ADMIN,STAFF")]` |
| Confirm Cash / Record Failure / Apply Offer | Allowed | Allowed | Allowed | `[Authorize(Roles = "SUPER_ADMIN,ADMIN,STAFF")]` |
| Refund Cash (`POST /cash-refunds`) | **403 Forbidden** / UI hidden | Allowed | Allowed | `[Authorize(Roles = "SUPER_ADMIN,ADMIN")]` |
| Void Unpaid Invoice (`POST /void`) | **403 Forbidden** / UI hidden | Allowed | Allowed | `[Authorize(Roles = "SUPER_ADMIN,ADMIN")]` |
| Open / Close Cash Drawer Shift | Allowed | Allowed | Allowed | `BusinessModulesController` |
| Record Drawer Adjustment (`ADDITION`/`WITHDRAWAL`) | **403 Forbidden** / UI hidden | Allowed | Allowed | `[Authorize(Roles = "SUPER_ADMIN,ADMIN")]` |

---

## 6. Build & Test Results (Executed After Final Edits)

- **Backend Release Build** (`dotnet build backend/GamingCafeApi/GamingCafe.Api.csproj -c Release --no-restore`): **Succeeded** (`0 Warning(s), 0 Error(s)`).
- **Integration Test Build** (`dotnet build Tests/IntegrationTests/GamingCafe.IntegrationTests.csproj -c Release --no-restore`): **Succeeded** (`0 Warning(s), 0 Error(s)`).
- **Frontend Production Build** (`npm.cmd run build` -> `tsc && vite build`): **Succeeded** (`✓ built in 5.61s`).
- **Security Tests** (`Tests/SecurityTests/GamingCafe.SecurityTests.csproj`): **16 passed, 0 failed, 0 skipped** (`16/16`).
- **Backend Unit Tests** (`Tests/BackendTests/GamingCafe.Api.Tests.csproj`): **131 passed, 2 failed, 0 skipped** (`133 total`).
  - Every `BillingServiceTests`, `BusinessModulesTests`, pricing, quote validation, void, refund, invalid-amount, idempotency, and `CashDrawer` reconciliation test passed.
  - The 2 failures (`JwtAndAuthTests.AcknowledgeCommand_EnforcesWakeScheduledAndDistinctFailureRejectedUnsupportedRules` and `SessionPricingAndLifecycleTests.RemoteCommandsAndAcknowledgements_DoNotAlterActiveOrPausedSessionTimers`) are verified pre-existing R01/R02 baseline mismatches sending legacy `Status = "ACKNOWLEDGED"` rejected since commit `0caf5a1`.
- **PostgreSQL HTTP Integration Tests** (`Tests/IntegrationTests/GamingCafe.IntegrationTests.csproj`, filter `SessionManagerHttpTests` on isolated PostgreSQL 16 DB): **6 passed, 0 failed, 0 skipped** (`6/6`), verifying end-to-end signed quotes, session start, invoice retrieval, payment history, partial/full cash payments, concurrent overpay `409` protection, RBAC `403` + ADMIN void/refund flows, and cash drawer reconciliation.
- **Frontend Tests** (`npm.cmd test` -> `vitest run`): **206 passed, 4 failed** across **22 test files** (`19 passed, 3 failed`).
  - `BillingPage` (`3/3`), `StartForm.test.tsx` (`2/2`), `BusinessModules.test.tsx` (`5/5`), and all `67/67` non-legacy `Session Manager` tests passed.
  - The 4 failures are verified pre-existing baseline failures unrelated to billing/pricing: `live.test.ts:23` (`mergeSessionReads` not wired in `live.ts` since `2cd6846`), `RemoteCommands.test.tsx:418,437` (removed receipt copy `'Agent receipt confirmed. Waiting for the execution outcome.'`), and legacy `BillingAndSessions.test.tsx:735` (`endTimeUtc` overridden while `remainingSeconds: 3500` stays live).

---

## 7. Cash Drawer & Daily Closing Availability Decision

**Available & Server-Backed (Integrated).** Existing `CashDrawerShift` and `CashDrawerMovement` PostgreSQL tables plus `CashDrawerService` and `BusinessModulesController` (`/api/cash-drawer/*`) already implement shift open, movements, duplicate-open prevention, single-close transition (`OPEN` -> `CLOSED`), and `SessionPayments` closing reconciliation. Task 14 extended this approved contract with live/daily reconciliation (`GET /api/cash-drawer/reconciliation`), Npgsql `Serializable` closing protection, role gating in the UI (`CashDrawer.tsx`), and explicit closing confirmation.

---

## 8. M01/M02 Integration Contract (Prepaid Customer Wallet)

*(Prepared from existing `Customer`, `SessionInvoice`, `SessionPayment`, and `BillingController` patterns; no wallet implementation exists in backend/DB yet, and owner coordination has not yet occurred.)*

### 8.1 Database Schema Requirements
1. **`customer_wallets`**:
   - `id uuid PK`, `customer_id uuid NOT NULL UNIQUE REFERENCES customers(id) ON DELETE RESTRICT`, `balance numeric(10,2) NOT NULL DEFAULT 0 CHECK (balance >= 0)`, `currency varchar(10) NOT NULL DEFAULT 'INR'`, `is_frozen boolean NOT NULL DEFAULT false`, `updated_at_utc timestamptz NOT NULL DEFAULT NOW()` *(with `updated_at_utc` or PostgreSQL `xmin` concurrency token)*.
2. **`wallet_transactions`**:
   - `id uuid PK`, `wallet_id uuid NOT NULL REFERENCES customer_wallets(id) ON DELETE RESTRICT`, `customer_id uuid NOT NULL REFERENCES customers(id) ON DELETE RESTRICT`, `transaction_type varchar(30) NOT NULL CHECK (transaction_type IN ('TOP_UP','DEBIT','REFUND','ADJUSTMENT'))`, `amount numeric(10,2) NOT NULL CHECK (amount <> 0)`, `balance_before numeric(10,2) NOT NULL`, `balance_after numeric(10,2) NOT NULL`, `invoice_id uuid REFERENCES session_invoices(id) ON DELETE RESTRICT`, `session_id uuid REFERENCES gaming_sessions(id) ON DELETE RESTRICT`, `idempotency_key varchar(128) NOT NULL UNIQUE`, `recorded_by_user_id uuid NOT NULL REFERENCES users(id) ON DELETE RESTRICT`, `reference varchar(100)`, `reason varchar(300)`, `created_at_utc timestamptz NOT NULL DEFAULT NOW()`.

### 8.2 Proposed Backend Endpoints & Authorization

| Operation | Route | Auth Roles | Request DTO | Response DTO | Error Codes |
|---|---|---|---|---|---|
| Get Balance | `GET /api/customers/{customerId}/wallet` | `SUPER_ADMIN,ADMIN,STAFF` | — | `WalletBalanceDto { walletId, customerId, balance, currency, isFrozen, updatedAtUtc }` | `404` Customer/wallet not found |
| Top-Up | `POST /api/customers/{customerId}/wallet/top-ups` | `SUPER_ADMIN,ADMIN,STAFF` *(cash/verified)* | `{ amount, paymentMethod, idempotencyKey, reference?, notes? }` | `WalletTransactionDto` + updated balance | `400` Invalid amount/key, `404` Customer not found, `409` Frozen wallet / idempotency conflict |
| Debit for Invoice | `POST /api/billing/invoices/{invoiceId}/wallet-debits` | `SUPER_ADMIN,ADMIN,STAFF` | `{ customerId, amount, idempotencyKey, allowPartial? }` | `{ payment: SessionPaymentDto, walletTransaction: WalletTransactionDto, remainingBalance }` | `400` Invalid amount, `404` Invoice/customer missing, `409` Insufficient balance / invoice not payable / ownership mismatch |
| Wallet Refund | `POST /api/billing/invoices/{invoiceId}/wallet-refunds` | `SUPER_ADMIN,ADMIN` | `{ amount, idempotencyKey, reason, reference? }` | `{ refundPayment, walletTransaction }` | `403` Non-admin, `409` Non-wallet / excess / duplicate refund |
| Ledger History | `GET /api/customers/{customerId}/wallet/transactions` | `SUPER_ADMIN,ADMIN,STAFF` | Query: `offset, limit, fromUtc?, toUtc?` | `WalletTransactionDto[]` | `400` Invalid pagination, `404` Customer not found |

### 8.3 Transactional & Ownership Rules Required from M01/M02 Owners
- **Single Atomic Transaction:** `wallet-debits` and `wallet-refunds` must execute inside one PostgreSQL `IsolationLevel.Serializable` (or `SELECT ... FOR UPDATE` on `customer_wallets` + `session_invoices`) transaction updating `customer_wallets.balance`, inserting `wallet_transactions`, inserting `session_payments` (`PaymentMethod = 'WALLET'`), updating `session_invoices.invoice_status` & `gaming_sessions.payment_status`, and writing `audit_logs` + `notification_outbox`.
- **Ownership Validation:** Invoice's `Session.CustomerId` must equal request `customerId` (anonymous/guest sessions cannot debit a wallet).
- **Idempotency:** Unique index on `wallet_transactions.idempotency_key` matching `session_payments.idempotency_key` rules (exact replay returns committed result; parameter mismatch returns `409 Conflict`).
- **UI Enablement Gate:** `PREPAID_WALLET_STATUS.available` in `session-billing-api.ts` remains `false` until M01/M02 schema migrations and endpoints above are implemented and HTTP-tested.

---

## 9. Screens & Workflows Verified

- **Billing (`BillingPage`):** Invoices table with Customer/Station, Paid & Balance columns, filter bar (`search`, `status`, `customerId`, `sessionId`, `fromDate`, `toDate`), **Payment history** ledger view, Invoice details with per-payment actor/reference/type, Offer code redemption, Cash confirmation (partial/full) with idempotency keys & double-click locks, Failure recording, Refund with reason (`ADMIN`/`SUPER_ADMIN`), Void unpaid invoice (`ADMIN`/`SUPER_ADMIN`), and disabled Prepaid Wallet status.
- **Session Manager (`SessionsPage`):** Customer search + guest fallback, approved rates & packages, server quote breakdown & expiry validation, post-start Session Invoice modal with `GET /api/billing/invoices/{id}` refresh after cash settlement and offer application.
- **Cash Drawer (`CashDrawer`):** Open shift, live `SessionPayments` cash receipts & refunds, daily cash reconciliation cards, `Owner`/`Manager` movement adjustments, and confirmed shift close.

---

## 10. Final Summary Status Table

| Area / Requirement | Final Status |
|---|---|
| Task 11 – Payment History & Outstanding Balance | **COMPLETE** |
| Task 12 – Duplicate Payment Prevention & Concurrency | **COMPLETE** |
| Task 13 – Refund & Void Controls | **COMPLETE** |
| Task 14 – Cash Drawer & Daily Closing | **COMPLETE** |
| Task 15 – M01/M02 Prepaid Wallet Integration | **BLOCKED** *(backend wallet ledger pending M01/M02 owners; contract documented, UI safely disabled)* |
| Customer Wallet Balance & Debit UI Execution | **NOT IMPLEMENTED** *(intentionally blocked pending M01/M02 backend contract above)* |
