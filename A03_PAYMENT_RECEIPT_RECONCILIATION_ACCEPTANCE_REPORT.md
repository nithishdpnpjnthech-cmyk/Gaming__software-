# A03 – Payment Recording, Receipts & Reconciled Totals Acceptance Report

**Project:** Gaming Café Management System (GCMS)  
**Subtask:** A03 – Connect Payment Recording, Receipts and Reconciled Totals  
**Assignee:** Amrutha A  
**Repository:** `D:\demo\Gaming__software-`  
**Branch:** `Dev-amr` (HEAD commit `316ba20`, local A03 additions preserved uncommitted as instructed)  
**Date:** `2026-12-08`  

---

## 1. Initial Audit & Requirement-to-Code Mapping

| Requirement Area | Initial State Found | Audit Classification | Gaps Addressed in This Pass |
|---|---|---|---|
| **1. Cash & Postpaid Payments** | `BillingController` (`/cash-confirmations`, `/payment-failures`) + `BillingService` + `BillingPage.tsx` + `SessionsPage.tsx` working cleanly. | **COMPLETE** *(improved ref persistence)* | Wired optional `reference` persistence from `BillingController.ConfirmCash` & `BillingPage.tsx` into `ConfirmCashAsync`. |
| **2. Prepaid Wallet & M01/M02** | Zero `customer_wallets` / `wallet_transactions` tables or wallet APIs exist; UI safely disabled. | **BLOCKED** | Kept disabled (`PREPAID_WALLET_STATUS.available = false`); documented full dependency checklist. |
| **3. UPI / Card / Split Settlement** | Only generic enum/string values on `GamingSession.PaymentMethod`; zero settlement endpoints on `BillingController`. | **BLOCKED / PARTIAL** | Disabled `UPI`, `CARD`, and `SPLIT` explicitly in `SessionsPage` selector & documented in `BillingPage`. |
| **4. Receipt View & Print** | `toInvoiceReceipt` + shared `ReceiptDialog.tsx` (`shared-ui/src/`) & `receipt.css` (`@media print` isolation). | **COMPLETE** *(enhanced completeness)* | Added customer phone, session ID, `taxPolicy`, explicit `Amount Paid`, `Outstanding Balance` (`0.00` on full payment), and per-payment timestamps in `ReceiptDialog` & PDF export. |
| **5. Outstanding Balance & Reconciliation** | Backend computes `PaidAmount`, `RemainingBalance`, and live/daily `/api/cash-drawer/reconciliation`. | **COMPLETE** | Verified end-to-end against real PostgreSQL 16 HTTP transactions. |
| **6. Refund & Void Controls + RBAC** | `[Authorize(Roles = "SUPER_ADMIN,ADMIN")]` on `/cash-refunds` and `/void`; `STAFF` returns `403`. | **COMPLETE** | Verified `ADMIN`, `SUPER_ADMIN`, and `STAFF` authorization & audit records. |
| **7. Duplicate Submission & Concurrency** | Unique index `session_payments.idempotency_key`, EF concurrency tokens, Npgsql `IsolationLevel.Serializable` + UI `inFlight` & persistent keys. | **COMPLETE** | Verified duplicate-key replay + `Task.WhenAll` concurrent over-pay `409 Conflict` on PostgreSQL 16. |
| **8. Errors & UI Refresh** | `BillingPage` previously showed raw `err.response?.data?.message || ...`; `applyOffer`/`handleVoid` didn't reload payments tab. | **COMPLETE** *(fixed)* | Upgraded `BillingPage.tsx` to use `readApiError` (network/403/409/400 differentiation) and reload active views cleanly. |

---

## 2. Requirements Checklist

| Section | Description | Final Status | Notes |
|---|---|---|---|
| **§1** | Git safety & initial audit on `Dev-amr` | **COMPLETE** | Preserved `316ba20` cleanly; audited all backend/frontend files. |
| **§2** | Approved payment workflows (`CASH`, `POSTPAID`, `WALLET`, `UPI`/`CARD`/`SPLIT`) | **PARTIAL** | Cash & Postpaid **COMPLETE**; Prepaid Wallet **BLOCKED** (M01/M02 absent); `UPI`/`CARD`/`SPLIT` settlement endpoints **BLOCKED / NOT IMPLEMENTED**. |
| **§3** | Receipt view & print from persisted invoice/payment data | **COMPLETE** *(automated print spy verified; live physical thermal print UAT manual)* | Persisted fields, tax policy, paid/outstanding balance, payment refs & timestamps, `@media print` CSS isolation verified. |
| **§4** | Outstanding balance & cash drawer reconciliation | **COMPLETE** | Server-computed totals + `GET /api/cash-drawer/reconciliation` + single-close guard verified on PostgreSQL 16. |
| **§5** | Refund & void permissions (`ADMIN`, `SUPER_ADMIN`, `STAFF`) | **COMPLETE** | UI + `[Authorize]` backend RBAC (`403` for `STAFF`), full-cash refund policy, unpaid `ISSUED` void guard & `AuditLogs`. |
| **§6** | Duplicate submission & transaction safety | **COMPLETE** | PostgreSQL `IsolationLevel.Serializable`, unique `idempotency_key`, concurrency tokens, and UI `inFlight` locks. |
| **§7** | Meaningful errors & UI refresh | **COMPLETE** | `readApiError` distinguishes `"Can't reach the server"`, `403`, `409`, and validation messages; never shows fake success. |
| **§8** | M01/M02 coordination & dependency checklist | **BLOCKED** | Contract ready; external M01/M02 implementation and owner coordination pending. |
| **§9** | Controlled 14-step transaction acceptance test (isolated PostgreSQL) | **COMPLETE** *(steps 1–14 Cash/Postpaid/Refund/Drawer)* | Live HTTP Kestrel + PostgreSQL 16 scratch DB `gcms_a03_ctrl_5838ec88` passed all steps; Wallet step blocked by M01/M02. |
| **§10** | Automated tests & Release/production builds | **COMPLETE** | All builds pass (`0` errors); all billing/receipt/cash/HTTP/security tests pass (`4` FE + `2` BE pre-existing baseline failures separated). |
| **§11** | Documentation & Jira-ready evidence | **PARTIAL** *(report complete; external Jira update pending)* | `A03_PAYMENT_RECEIPT_RECONCILIATION_ACCEPTANCE_REPORT.md` created; no Jira plugin connected (`list_plugin_accounts`: none). |

---

## 3. Files Changed

- [backend/GamingCafeApi/Services/BillingService.cs](file:///D:/demo/Gaming__software-/backend/GamingCafeApi/Services/BillingService.cs) — Added optional bounded `reference` parameter to `ConfirmCashAsync`, persisted `PaymentReference`, and logged `reference` in `AuditLogs`.
- [backend/GamingCafeApi/Controllers/BillingController.cs](file:///D:/demo/Gaming__software-/backend/GamingCafeApi/Controllers/BillingController.cs) — Forwarded `request.Reference` into `ConfirmCashAsync` and included `payment.PaymentReference` in the HTTP `200` response.
- [frontend/GamingCafeAdmin/shared-ui/src/ReceiptDialog.tsx](file:///D:/demo/Gaming__software-/frontend/GamingCafeAdmin/shared-ui/src/ReceiptDialog.tsx) — Extended optional `Receipt` fields (`phone`, `sessionId`, `taxPolicy`, `paidAmount`, `remainingBalance`, `invoiceStatus`, payment `paidAt`) and rendered them in both modal view and client PDF download.
- [frontend/GamingCafeAdmin/src/services/session-billing-api.ts](file:///D:/demo/Gaming__software-/frontend/GamingCafeAdmin/src/services/session-billing-api.ts) — Projected customer phone, session ID, `Tax inclusive (<rate>%)` tax policy, `paidAmount`, `remainingBalance`, and payment `paidAt` timestamps cleanly into `toInvoiceReceipt`; added optional `reference` to `confirmCashPayment`.
- [frontend/GamingCafeAdmin/src/pages/BillingPage.tsx](file:///D:/demo/Gaming__software-/frontend/GamingCafeAdmin/src/pages/BillingPage.tsx) — Added optional cash receipt reference input (`Cash payment reference`), switched API errors to `readApiError(err)` (network/auth/conflict differentiation), refreshed payment history on void/offer when open, and clarified disabled status for Prepaid Wallet / UPI / Card / Split.
- [frontend/GamingCafeAdmin/src/pages/SessionsPage.tsx](file:///D:/demo/Gaming__software-/frontend/GamingCafeAdmin/src/pages/SessionsPage.tsx) — Forwarded cash receipt notes/reference into `confirmCashPayment` and marked `UPI`, `CARD`, and `SPLIT` explicitly disabled alongside `Prepaid Wallet (Unavailable)`.
- [Tests/BackendTests/BillingServiceTests.cs](file:///D:/demo/Gaming__software-/Tests/BackendTests/BillingServiceTests.cs) — Verified `PaymentReference` persistence on `ConfirmCashAsync`.
- [Tests/IntegrationTests/SessionManagerHttpTests.cs](file:///D:/demo/Gaming__software-/Tests/IntegrationTests/SessionManagerHttpTests.cs) — Verified HTTP `paymentReference` persistence, DB `session_payments` count/sum assertions, and filtered `/payments` history.
- [frontend/GamingCafeAdmin/src/pages/__tests__/BillingAndSessions.test.tsx](file:///D:/demo/Gaming__software-/frontend/GamingCafeAdmin/src/pages/__tests__/BillingAndSessions.test.tsx) — Extended persisted partial & full receipt dialog assertions (`phone`, `sessionId`, `Tax inclusive (18%)`, `Amount Paid`, `Outstanding Balance`) and added network-failure retry/idempotency + cash reference persistence test.
- [A03_PAYMENT_RECEIPT_RECONCILIATION_ACCEPTANCE_REPORT.md](file:///D:/demo/Gaming__software-/A03_PAYMENT_RECEIPT_RECONCILIATION_ACCEPTANCE_REPORT.md) — This report.

---

## 4. API Endpoints Verified

- **Customers & Sessions:** `GET /api/customers`, `GET /api/sessions/rates`, `GET /api/sessions/packages`, `GET /api/sessions/calculate-price`, `POST /api/sessions/start`
- **Billing, Payments & Receipts Data:**
  - `GET /api/billing/invoices` (`offset, limit, sessionId, status, customerId, search, fromUtc, toUtc`)
  - `GET /api/billing/invoices/{id}`
  - `GET /api/billing/invoices/payments` (`offset, limit, invoiceId, sessionId, customerId, status, paymentMethod, search, fromUtc, toUtc`)
  - `POST /api/billing/invoices/{id}/cash-confirmations`
  - `POST /api/billing/invoices/{id}/payment-failures`
  - `POST /api/billing/invoices/{id}/cash-refunds` (`SUPER_ADMIN,ADMIN`)
  - `POST /api/billing/invoices/{id}/void` (`SUPER_ADMIN,ADMIN`)
  - `POST /api/billing/invoices/{invoiceId}/apply-offer`
- **Cash Drawer:** `GET /api/cash-drawer/current`, `GET /api/cash-drawer/shifts`, `GET /api/cash-drawer/reconciliation`, `POST /api/cash-drawer/shifts/open`, `POST /api/cash-drawer/shifts/{id}/movements` (`SUPER_ADMIN,ADMIN`), `POST /api/cash-drawer/shifts/{id}/close`

---

## 5. Supported vs. Unsupported Payment Methods

| Payment Method | Backend Support | UI State | Notes |
|---|---|---|---|
| **CASH** | **Supported & Verified** | Enabled (`BillingPage`, `SessionsPage`) | Partial/full payments, failure logging, full refunds, `IdempotencyKey`, optional `PaymentReference`, PostgreSQL `Serializable` concurrency. |
| **POSTPAID** | **Supported & Verified** | Enabled (`Postpaid Invoice (ISSUED)`) | Creates `ISSUED` `SessionInvoice` at session start (`PaymentStatus = PENDING`); settled later via cash payment flows. |
| **PREPAID WALLET** | **Absent (M01/M02)** | Disabled (`Prepaid Wallet (Unavailable)`) | No `customer_wallets` / `wallet_transactions` tables or wallet APIs exist. |
| **UPI / CARD / SPLIT** | **Absent** | Disabled (`Unavailable`) | `GamingSession.PaymentMethod` validates string names only; no `BillingController`/`BillingService` settlement endpoints exist. Never presented as settled. |

---

## 6. Controlled 14-Step Transaction Sequence Evidence (Isolated PostgreSQL 16)

Executed live over HTTP against `GamingCafe.Api.exe` (`http://127.0.0.1:5298`) connected to isolated scratch PostgreSQL 16 database **`gcms_a03_ctrl_5838ec88`** (migrated via EF Core, seeded with synthetic test records, and dropped immediately afterward; production DB `gamingcafe_` untouched):

1. **Step 1 – Test Customer Selection:** `GET /api/customers?search=Controlled` → Customer ID `6a01a29b-25fd-4ee4-bd08-27c4fe20c7f9` (`CTRL-001`, `"Controlled Acceptance Player"`, phone `9876543210`).
2. **Step 2 – Pricing Quote, Session Start & Persisted Invoice:**
   - `GET /api/sessions/calculate-price?pricingType=HOURLY&durationMinutes=60&rateId=541c7faf-0016-4490-9366-a011403f3fa0&discount=20` → `baseAmount: 200.00`, `discountAmount: 20`, `taxAmount: 27.46`, `totalAmount: 180.00`, `taxPolicy: "Tax inclusive (18%)"`, signed `quoteReference`.
   - `POST /api/sessions/start` → Session ID `fd567c02-6fa8-4f01-a631-11b0dede258d` (`ACTIVE`, `paymentStatus: PENDING`).
   - `GET /api/billing/invoices?sessionId=fd567c02-6fa8-4f01-a631-11b0dede258d` → Invoice ID `d2647bbd-9c27-4673-b0c0-e1096e8abc05`, Invoice Number **`INV-20261208-FD567C02`**, `invoiceStatus: ISSUED`, `subtotal: 200.00`, `discountAmount: 20.00`, `taxAmount: 27.46`, `taxPercentageSnapshot: 18.00`, `totalAmount: 180.00`, `paidAmount: 0`, `remainingBalance: 180.00`.
3. **Shift Open:** `POST /api/cash-drawer/shifts/open` (`openingBalance: 500`) → Shift ID `c922d1a4-ac36-4ad5-93e9-0c8b3c178fff`.
4. **Steps 3–5 – Partial Cash Payment (`80.00`):**
   - `POST /api/billing/invoices/d2647bbd-9c27-4673-b0c0-e1096e8abc05/cash-confirmations` (`amount: 80`, `allowPartial: true`, `reference: "CTRL-PART-01"`) → Payment ID **`fefaf5c8-771a-43e5-ad37-7e685093c6dc`**, `paymentStatus: PAID`, `paymentReference: CTRL-PART-01`.
   - `GET /api/billing/invoices/d2647bbd-9c27-4673-b0c0-e1096e8abc05` → `invoiceStatus: PARTIALLY_PAID`, `paidAmount: 80.00`, `remainingBalance: 100.00`, `payments.Count: 1`.
5. **Steps 6–7 – Duplicate Idempotency Replay:** Re-submitted identical request with exact same `idempotencyKey` → returned original Payment ID `fefaf5c8-771a-43e5-ad37-7e685093c6dc`, `paidAmount` stayed `80.00`, payment count stayed `1` (`0` duplicate rows).
6. **Steps 8–9 – Final Cash Settlement (`100.00`):**
   - `POST /api/billing/invoices/d2647bbd-9c27-4673-b0c0-e1096e8abc05/cash-confirmations` (`amount: 100`, `allowPartial: false`, `reference: "CTRL-FINAL-02"`) → Payment ID **`a40fe37b-32be-460b-8e21-20a22c15e354`**.
   - `GET /api/billing/invoices/d2647bbd-9c27-4673-b0c0-e1096e8abc05` → `invoiceStatus: PAID`, `paidAmount: 180.00`, `remainingBalance: 0`.
7. **Steps 10–11 – Payment History & Final Receipt Data:** `GET /api/billing/invoices/payments?sessionId=fd567c02-6fa8-4f01-a631-11b0dede258d` returned both `PAID` records (`100.00` `CTRL-FINAL-02`, `80.00` `CTRL-PART-01`) with `invoiceNumber: INV-20261208-FD567C02`, `recordedByUsername: "ctrl-admin"`, customer, station `CTRL-PC-01`, and UTC timestamps.
8. **Step 12 – Authorized Cash Refund (`ADMIN`):** `POST /api/billing/invoices/d2647bbd-9c27-4673-b0c0-e1096e8abc05/cash-refunds` (`amount: 180`, `reason: "Controlled refund test"`, `reference: "CTRL-REF-01"`) → Refund Payment ID **`8f618c95-1365-4076-92b8-eb16a021f080`**, `invoiceStatus: REFUNDED`, `paidAmount: 0.00`, `paymentReference: CTRL-REF-01`.
9. **Step 13 – Cash Drawer Adjustment & Reconciliation:** `POST /api/cash-drawer/shifts/c922d1a4-ac36-4ad5-93e9-0c8b3c178fff/movements` (`ADDITION`, `50`) → `GET /api/cash-drawer/reconciliation` returned `openingBalance: 500.00`, `cashReceived: 180.00`, `cashRefunded: 180.00`, `additions: 50.00`, `withdrawals: 0`, `expectedClosingCash: 550.00`, `expectedNetCash: 550.00`.
10. **Step 14 – Shift Closing & Duplicate-Close Rejection:** `POST /api/cash-drawer/shifts/c922d1a4-ac36-4ad5-93e9-0c8b3c178fff/close` (`actualClosingCash: 550.00`) → `status: CLOSED`, `expectedClosingCash: 550.00`, `actualClosingCash: 550.00`, `discrepancy: 0.00`. Re-closing returned HTTP **`409 Conflict`**.
11. **PostgreSQL SQL Assertions:** `session_payments` count = `3`, net sum = `0.00` (`+80 +100 -180`), `session_invoices.invoice_status` = `REFUNDED`, `audit_logs` count = `6`.

---

## 7. Duplicate Submission & Concurrency Evidence

- **Same Idempotency Key Replay:** Verified in both the live 14-step controlled HTTP run (same Payment ID returned, `paidAmount` unchanged at `80.00`) and `SessionManagerHttpTests`.
- **Mismatched Idempotency Key Parameters:** Verified in `BillingServiceTests` (`InvalidAmounts_And_MismatchedIdempotencyKeys_AreRejected` throws `InvalidOperationException` / HTTP `409 Conflict`).
- **Concurrent Distinct-Key Full Payments:** Verified in `SessionManagerHttpTests` (`Task.WhenAll` over PostgreSQL 16 under `IsolationLevel.Serializable` produces `1` `200 OK` and `1` `409 Conflict`).
- **Frontend Double-Click / Retry Safety:** `BillingPage` and `SessionsPage` lock submissions via `inFlight` refs and preserve the `crypto.randomUUID()` idempotency key across failed-network retries (`BillingAndSessions.test.tsx`).

---

## 8. Receipt & Print Verification

- **Verified via Vitest (`BillingAndSessions.test.tsx`):**
  - Partial receipt (`INV-2026-305`): renders customer (`Vikram Singh · 9876509999 · Station 11`), session (`sess-305`), plan & duration (`Pro Hourly (60m)`), subtotal (`150.00`), discount (`10.00`), tax + policy (`Tax (Tax inclusive (18%))` `21.36`), total (`140.00`), `Amount Paid` (`60.00`), `Remaining Balance Due` (`80.00`), payment ref (`CASH (PAID · Ref: CASH-305-A)`), payment date/time, and triggers `window.print()` (`1` call).
  - Full receipt (`PAID`): shows `Outstanding Balance` `₹0.00` and `CASH-305-B` reference.
- **CSS Print Isolation (`shared-ui/src/receipt.css`):** `@media print` sets `body:has(.session-receipt-dialog) * { visibility: hidden; }` and restores `visibility: visible` strictly on `.session-receipt-print` (`80mm` `.thermal-receipt`).
- **Distinction vs. Live Hardware UAT:** Browser DOM + CSS print rules + `window.print()` spy pass in automated Vitest; physical thermal printer / interactive browser print preview sign-off remains manual QA UAT.

---

## 9. Refund & Void Authorization Results

- Verified in `SessionManagerHttpTests`, `BillingServiceTests`, and `BillingAndSessions.test.tsx`:
  - `STAFF`: receives **`403 Forbidden`** on `/cash-refunds`, `/void`, and `/cash-drawer/shifts/{id}/movements`; `BillingPage` hides void & refund UI controls (`!canRefund`).
  - `ADMIN` / `SUPER_ADMIN`: voids unpaid `ISSUED` invoice (zero net paid) → `CANCELLED` (preserving `FAILED` payment attempts; duplicate void → `409`; voiding paid invoice → `409`); refunds full confirmed cash payment with reason/ref → `REFUNDED` (duplicate or partial refund → `409`; `AuditLogs` recorded).

---

## 10. Cash Drawer & Daily Closing Reconciliation

- `GET /api/cash-drawer/reconciliation` reconciles `CashDrawerShifts`, `CashDrawerMovements`, and `SessionPayments` (`CASH` + `PAID`/`REFUNDED`) cleanly without frontend-calculated accounting totals.
- `CloseShiftAsync` executes under `IsolationLevel.Serializable`, computes `Discrepancy = ActualClosingCash - ExpectedClosingCash`, transitions shift `OPEN -> CLOSED`, writes `CASH_SHIFT_CLOSED` `AuditLog`, and rejects duplicate close / post-close movements with `409 Conflict`.

---

## 11. M01/M02 Dependency & Coordination Checklist

| M01/M02 Deliverable | Agreed in Contract? | Implemented in Backend/DB? | Owner Confirmation Required |
|---|---|---|---|
| Customer wallet account schema (`customer_wallets`: `balance >= 0`, `is_frozen`, currency, concurrency) | Yes (`TASKS_11_TO_15` §8.1) | **NO** | Confirm table/index DDL & concurrency column |
| Wallet transaction ledger (`wallet_transactions`: `TOP_UP`/`DEBIT`/`REFUND`/`ADJUSTMENT`, before/after balances) | Yes (`TASKS_11_TO_15` §8.1) | **NO** | Confirm retention & immutable trigger rules |
| Get Balance & Ledger APIs (`GET /api/customers/{id}/wallet`, `/wallet/transactions`) | Yes (`TASKS_11_TO_15` §8.2) | **NO** | Confirm DTO fields & `404` behavior |
| Wallet Top-Up API (`POST /api/customers/{id}/wallet/top-ups`) | Yes (`TASKS_11_TO_15` §8.2) | **NO** | Confirm RBAC roles & cash drawer interaction rules |
| Prepaid Session Debit API (`POST /api/billing/invoices/{invoiceId}/wallet-debits`) | Yes (`TASKS_11_TO_15` §8.2) | **NO** | Confirm atomic TX with `session_payments` & `session_invoices` |
| Wallet Refund / Reversal API (`POST /api/billing/invoices/{invoiceId}/wallet-refunds`) | Yes (`TASKS_11_TO_15` §8.2) | **NO** | Confirm `SUPER_ADMIN,ADMIN` RBAC & partial wallet refund policy |
| Idempotency & Ownership (`wallet_transactions.idempotency_key`, `Session.CustomerId == customerId`) | Yes (`TASKS_11_TO_15` §8.3) | **NO** | Confirm `409 Conflict` behavior & guest blocking |
| PostgreSQL HTTP Integration Tests for Wallet E2E | Specified | **NO** | Required before setting `PREPAID_WALLET_STATUS.available = true` |

*(Copy-ready coordination message for M01/M02 owners is included below.)*

---

## 12. Exact Build & Test Verification Results (After Final Edits)

### Builds
- **Frontend Production Build (`npm.cmd run build` -> `tsc && vite build` in `frontend/GamingCafeAdmin`):** Exit `0`, `✓ 2728 modules transformed`, `✓ built in 56.13 s`.
- **Backend API Release Build (`dotnet build backend\GamingCafeApi\GamingCafe.Api.csproj -c Release --no-restore`):** Exit `0`, `0 Warning(s), 0 Error(s)` (`5.25 s`).
- **IntegrationTests Release Build (`dotnet build Tests\IntegrationTests\GamingCafe.IntegrationTests.csproj -c Release --no-restore`):** Exit `0`, `0 Warning(s), 0 Error(s)` (`3.61 s`).

### Test Suites
- **SecurityTests (`dotnet test Tests\SecurityTests\GamingCafe.SecurityTests.csproj -c Release --no-restore`):** **16 passed, 0 failed, 0 skipped** (`9 s`).
- **PostgreSQL HTTP IntegrationTests (`SessionManagerHttpTests` on isolated DB `gcms_a03p_scratch_*`):** **6 passed, 0 failed, 0 skipped** (`3 s`).
- **Backend Unit Tests (`dotnet test Tests\BackendTests\GamingCafe.Api.Tests.csproj -c Release --no-restore`):** **131 passed, 2 failed, 0 skipped** (`133` total, `2 s`). All billing, cash confirmation, payment reference, refund, void, and cash drawer reconciliation tests pass; the `2` failures (`JwtAndAuthTests.cs:382`, `SessionPricingAndLifecycleTests.cs:729`) are pre-existing `Status = "ACKNOWLEDGED"` command tests rejected since commit `0caf5a1`.
- **Frontend Vitest (`npm.cmd test` -> `vitest run`):** **214 passed, 4 failed, 0 skipped** (`218` total across `22` files: `19 passed, 3 failed`, `29.35 s`). `BillingPage` (`5/5`), `StartForm.test.tsx` (`3/3`), `BusinessModules.test.tsx` (`6/6`), and non-legacy `Session Manager` (`71/71`) all pass; the `4` failures are pre-existing baseline failures (`live.test.ts:23`, `RemoteCommands.test.tsx:428,442`, legacy `/sessions` `BillingAndSessions.test.tsx:787`).

---

## 13. Remaining Blockers

1. **M01/M02 Prepaid Customer Wallet Absent:** Tables and wallet APIs are not provisioned yet (`Prepaid Wallet (Unavailable)` disabled in UI).
2. **UPI / Card / Split Settlement Absent:** No settlement endpoints exist on `BillingController` beyond Cash & Postpaid invoice flows.
3. **Interactive Browser Print / Thermal Receipt UAT:** Verified in DOM + `@media print` CSS + `window.print()` spy; manual physical printer check pending.
4. **Jira External Integration:** No Jira plugin/credentials connected (`list_plugin_accounts`: none); Jira comment requires manual posting.

---

## 14. Copy-Ready M01/M02 Coordination & Jira Completion Comment

### M01/M02 Owner Coordination Message
```text
Hi M01/M02 team,
The A03 billing/payments UI (`BillingPage`, `SessionsPage`, `StartForm`, `ReceiptDialog`, `CashDrawer`) is complete and verified against PostgreSQL 16 for Cash, Postpaid, Refunds, Voids, and Shift Reconciliation. `Prepaid Wallet (Unavailable)` stays safely disabled (`PREPAID_WALLET_STATUS.available = false`).

To unblock Prepaid Wallet checkout, please confirm/implement:
1. Tables: `customer_wallets` (unique `customer_id`, `balance >= 0`, `is_frozen`, concurrency token) & `wallet_transactions` (unique `idempotency_key`, `TOP_UP`/`DEBIT`/`REFUND`/`ADJUSTMENT`, before/after balances).
2. Endpoints: `GET /api/customers/{id}/wallet`, `GET .../transactions`, `POST .../top-ups`, `POST /api/billing/invoices/{invoiceId}/wallet-debits` (atomic `Serializable` TX creating `session_payments` + `wallet_transactions` with ownership check `Session.CustomerId == customerId`), and `POST /api/billing/invoices/{invoiceId}/wallet-refunds` (`ADMIN`/`SUPER_ADMIN`).
3. PostgreSQL HTTP integration tests verifying concurrency, idempotent replay, and ownership enforcement.
```

### Jira-Ready Completion Comment (A03 Payments, Receipts & Reconciliation)
```text
A03 – Payment Recording, Receipts & Reconciled Totals (Verification & Acceptance Update)

Branch: Dev-amr | Base Commit: 316ba20 (+ uncommitted A03 receipt/reference/error hardening & tests)

Completed & Verified:
- Cash & Postpaid Settlement: Verified persisted `SessionInvoice` (`ISSUED`/`PARTIALLY_PAID`/`PAID`), partial & full cash confirmations with optional `PaymentReference` persistence, `readApiError` network/auth/conflict error differentiation, idempotency keys & PostgreSQL `IsolationLevel.Serializable` concurrency.
- Persisted Receipt & Print Isolation: Upgraded `toInvoiceReceipt` + `ReceiptDialog` (`shared-ui`) to display customer phone, session ID, rate/duration, subtotal, discount, GST amount & `Tax inclusive` policy, `Amount Paid`, `Outstanding Balance` (`0.00` when settled), payment references & timestamps, and refunds; `@media print` isolates `.session-receipt-print`.
- Refund, Void & Cash Drawer Reconciliation: Verified `ADMIN`/`SUPER_ADMIN` RBAC (`403` for `STAFF`) on `/cash-refunds`, `/void`, and drawer adjustments, plus live `SessionPayments` cash/refund reconciliation (`GET /api/cash-drawer/reconciliation`) and `409` duplicate-close protection.
- Controlled 14-Step PostgreSQL Transaction Test (Isolated DB `gcms_a03_ctrl_5838ec88`): Passed E2E over live Kestrel HTTP (Customer -> Quote `180.00` -> `INV-20261208-FD567C02` -> Partial Cash `80.00` -> Same-Key Replay = original ID `fefaf5c8...`, no double-credit -> Final Cash `100.00` -> Payment History -> Cash Refund `180.00` -> Reconciliation `550.00` -> Closed Shift `discrepancy: 0.00` & Duplicate Close `409`).

Build & Test Results (Executed After Final Edits):
- Frontend Production Build (`tsc && vite build`): Passed (2728 modules, 56.13s)
- Backend API & IntegrationTests Release Builds: 0 warnings, 0 errors
- SecurityTests: 16/16 passed
- PostgreSQL HTTP IntegrationTests (`SessionManagerHttpTests`, isolated DB): 6/6 passed
- Backend Unit Tests (`GamingCafe.Api.Tests`): 131/133 passed (0 billing/A03 failures; 2 pre-existing "ACKNOWLEDGED" command failures)
- Frontend Vitest: 214/218 passed (BillingPage 5/5, StartForm 3/3, BusinessModules 6/6, non-legacy Session Manager 71/71; 4 pre-existing baseline failures)

External Blockers Remaining:
- M01/M02 Prepaid Customer Wallet schema/APIs & UPI/CARD/SPLIT settlement endpoints are not yet provisioned (`Prepaid Wallet (Unavailable)` remains disabled). Live physical thermal printer preview remains manual UAT.
```

