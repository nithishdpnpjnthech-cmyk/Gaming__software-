# Billing Regression Fix Report

**Date:** 3 December 2026  
**Scope:** Authorized investigation and resolution of the 5 pre-existing billing test failures and concurrency hardening (kept separate from K01 device/layout changes for review).

---

## 1. Root Cause Analysis of the Five Failed Tests

In commit `d85a30d` (`Fix GCMS session pricing, validation, timer updates and frontend layout` on `main`), the approved GCMS billing model was updated to require **explicit cash payment confirmation** (`BillingService.ConfirmCashAsync`) and **explicit cash refund confirmation** (`BillingService.ConfirmCashRefundAsync`). Under that contract:
- `StartSessionAsync` issues a `SessionInvoice` with `InvoiceStatus = "ISSUED"` and `GamingSession.PaymentStatus = "PENDING"`, without creating an automatic `SessionPayment` or `SESSION_PAID` event.
- `ExtendSessionAsync` / `ReviewExtensionRequestAsync` issues an extension `SessionInvoice` (`"ISSUED"`) without creating an automatic `EXTENSION_PAYMENT`.
- `CancelSessionAsync` requires net confirmed paid balance (`netPaid == 0`) before cancellation and transitions unpaid `"ISSUED"` / `"PARTIALLY_PAID"` invoices to `"CANCELLED"` without fabricating a `"CN-"` credit note or automatic `"REFUND"` payment.

Commit `d85a30d` updated the active solution tests (`Tests/BackendTests/SessionPricingAndLifecycleTests.cs` and `Tests/IntegrationTests/PostgreSqlIntegrationTests.cs`), **but left the duplicate standalone test projects (`Tests/GamingCafe.Api.Tests` and `Tests/GamingCafe.IntegrationTests`) on the pre-`d85a30d` automatic-payment/automatic-refund assertions**.

### Exact Failure Inventory (Before Fix)

| # | Test Name | Project | Expected (Outdated) | Actual (Approved `d85a30d`) | Root Cause |
|---|---|---|---|---|---|
| 1 | `TransactionIdempotencyAndRefundSign_ConformsToFinancialLedgerRules` | `Tests/GamingCafe.Api.Tests` (`SessionPricingAndLifecycleTests.cs`) | 2 auto transactions (`INITIAL_PAYMENT`, `REFUND`) after `StartSessionAsync` + `CancelSessionAsync` | 0 transactions (`{empty}`) | Historical expectation assumed automatic payment/refund |
| 2 | `SessionLifecycleEvents_RecordsChronologicalMilestones` | `Tests/GamingCafe.Api.Tests` (`SessionPricingAndLifecycleTests.cs`) | 6 events including `SESSION_PAID` | 5 events (`CREATED`, `STARTED`, `PAUSED`, `RESUMED`, `TERMINATED`) | Historical expectation assumed automatic `SESSION_PAID` at start |
| 3 | `InvoiceAndPayment_AreGeneratedAndLinkedOnStartAndExtension` | `Tests/GamingCafe.Api.Tests` (`SessionPricingAndLifecycleTests.cs`) | `inv1.InvoiceStatus == "PAID"` on start + auto `EXTENSION_PAYMENT` | `inv1.InvoiceStatus == "ISSUED"` + no auto payments | Historical expectation assumed automatic payment at start and extension |
| 4 | `Cancellation_GeneratesCreditNoteInvoice_AndNegativePayment` | `Tests/GamingCafe.Api.Tests` (`SessionPricingAndLifecycleTests.cs`) | 2 invoices including `"CN-"` credit note + negative `"REFUND"` | 1 invoice (`InvoiceStatus = "CANCELLED"`) + 0 payments | Historical expectation assumed automatic refund on unpaid cancel |
| 5 | `PostgreSql_NetworkTypes_SessionLifecycle_InvoicePayment_And_TransactionRollback` | `Tests/GamingCafe.IntegrationTests` (`PostgreSqlIntegrationTests.cs`) | 3 auto rows (`INITIAL_PAYMENT`, `EXTENSION_PAYMENT`, `REFUND`) in `session_transactions`; also assumed hardcoded admin ID `...0100` | 0 rows / `InvalidOperationException` on cancel while unpaid (and FK failure if `...0100` unseeded) | Historical expectation assumed automatic payment/refund + unseeded admin FK |

---

## 2. Implementation Audit & Concurrency Hardening

During audit of `BillingService.cs`, `BillingController.cs`, `GamingCafeDbContext.cs`, and `Services.cs`:
1. **Concurrent Partial Payment Concurrency Gap Fixed:**
   - `SessionInvoice.InvoiceStatus` had `.IsConcurrencyToken()`, whereas `SessionInvoice.UpdatedAtUtc` did not. Two concurrent `ConfirmCashAsync(..., allowPartial: true)` calls against an already `PARTIALLY_PAID` invoice could both observe `InvoiceStatus == "PARTIALLY_PAID"` and commit overlapping partial payments.
   - **Fix (`backend/GamingCafeApi/Data/GamingCafeDbContext.cs`):** Added `.IsConcurrencyToken()` to `SessionInvoice.UpdatedAtUtc`.
   - **Fix (`backend/GamingCafeApi/Services/BillingService.cs`):** Ensured `now` strictly advances past `invoice.UpdatedAtUtc` by at least 10 ticks (1 microsecond for PostgreSQL `timestamptz`) on `ConfirmCashAsync` and `ConfirmCashRefundAsync` so consecutive mutations never reuse the same timestamp token.
2. **Payment Failure State Validation Fixed:**
   - **Fix (`backend/GamingCafeApi/Services/BillingService.cs`):** `RecordPaymentFailureAsync` now rejects invoices whose status is not `"ISSUED"` or `"PARTIALLY_PAID"` (or whose session is `"CANCELLED"`).

---

## 3. Test Reconciliation & Regression Coverage

- Reconciled all 4 tests in `Tests/GamingCafe.Api.Tests/SessionPricingAndLifecycleTests.cs` and 1 test in `Tests/GamingCafe.IntegrationTests/PostgreSqlIntegrationTests.cs` to verify the approved explicit-cash and explicit-refund lifecycle (and seed the test admin inside the rolled-back transaction + clean up `DeviceJwt_IsBlockedFromAdminSessionsController_With403Forbidden`).
- Added unit regression tests in `Tests/BackendTests/BillingServiceTests.cs` (`PaymentFailure_OnPaidOrCancelledInvoice_IsRejected_AndRefundUpdatesSessionStatus`).
- Added real PostgreSQL concurrency regression tests in `Tests/IntegrationTests/PostgreSqlIntegrationTests.cs` for concurrent partial cash confirmations (`allowPartial: true`) and concurrent cash refunds with distinct idempotency keys.

### Before / After Results
- **Before:** Active solution passed; standalone `GamingCafe.Api.Tests` 18 passed / 4 failed; standalone `GamingCafe.IntegrationTests` 4 passed / 1 failed.
- **After:**
  - `Tests/BackendTests/GamingCafe.Api.Tests.csproj`: **63/63 passed**
  - `Tests/IntegrationTests/GamingCafe.IntegrationTests.csproj`: **13/13 passed**
  - `Tests/GamingCafe.Api.Tests/GamingCafe.Api.Tests.csproj`: **23/23 passed**
  - `Tests/GamingCafe.IntegrationTests/GamingCafe.IntegrationTests.csproj`: **5/5 passed**

---

## 4. Files in Billing Review Package (Separate from K01)

- `backend/GamingCafeApi/Data/GamingCafeDbContext.cs` (line 773 `UpdatedAtUtc.IsConcurrencyToken()`)
- `backend/GamingCafeApi/Services/BillingService.cs`
- `Tests/BackendTests/BillingServiceTests.cs`
- `Tests/IntegrationTests/PostgreSqlIntegrationTests.cs` (concurrent partial cash & concurrent refund regression cases)
- `Tests/GamingCafe.Api.Tests/SessionPricingAndLifecycleTests.cs`
- `Tests/GamingCafe.IntegrationTests/PostgreSqlIntegrationTests.cs`

## Task 6 development decision

The user-provided **GCMS — Task 6: Technical Development Authorization and M02 Decision** authorizes local implementation and isolated testing of purchased-duration closeout. Formal M02 owner and Project Head approvals are pending.

Manual end and natural expiry record a closeout against the original start and extension invoices. Successful cancellation records a separate terminal outcome and retains the existing cancellation rules. The closeout stores invoice identifiers and leaves subsequent authorized settlement available. It does not snapshot invoice balances, which can change through later payments or refunds.

Phase 21 describes an unused-time refund policy. That policy remains an outstanding M02 business decision. The proposed Task 6 implementation retains purchased-duration charges and explicit payment and refund confirmation. Shared and production migrations, release, and formal closure await approval.
