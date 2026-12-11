# M02 – Payment Recording and Reconciliation

GCMS · Owner: Manjunath · Due 8 Dec 2026 · Verified 9 Dec 2026
Branch `Dev-manju`, based on `origin/Development/review` @ `8ac892e`. Committed locally only, not pushed.
All database work ran on the isolated drill cluster `127.0.0.1:5456`. The developer/production database `GamingCafeDB` (port 5433) was never touched.

**Status:** implemented and verified. Acceptance passed (record → retry → reconcile, BALANCED). Every M02 test passes, and the M02 change adds no new failure to the existing suites. The M01, K02 and M03 owners have not been contacted yet, and no reviewer has approved this work (§9, §11).

## 1. Audit (state before M02)

| Area | Finding |
|---|---|
| Payment ledger | `session_payments` is append-only: `trg_session_payments_immutability` blocks UPDATE and DELETE. Payments were written only by `BillingService.ConfirmCashAsync` (CASH only) and `ConfirmCashRefundAsync` (whole-invoice cash refund). There was no UPI or card recording, no references, no receipts, no voids or corrections, and no daily reconciliation record. |
| Idempotency | The key was globally unique (`idempotency_key`), but a retry with a *different* amount or method under the same key silently returned the first row. There was no payload check. |
| Settlement rows | A full settlement was written as a positive `ADJUSTMENT` row. Discounts were also `ADJUSTMENT` rows (negative), so the two could not be told apart from the type alone. |
| Concurrency | Concurrent writers on one invoice relied on serializable retries; nothing at the database level blocked overpayment. |
| Cash drawer | `CashDrawerService` already had shifts, opening balance, movements (additions/withdrawals) and expected-vs-counted close. M02 reuses it rather than duplicating it. |
| Invoices | Invoices are issued by the session lifecycle (K02/A03), and final invoices by M02 (#29). M02 payments attach to existing invoices and create none. |
| Build | The merged head (`8ac892e`) did not compile. There was a duplicate `Description`, an unused `_configuration`, `rateId` interface drift, A03 quote fields dropped from `PriceCalculationResultDto`, and a mangled `AdminSessionSnapshotTests`. These were repaired minimally to build, and are listed separately below. |

## 2. Modified files

**New**
| File | Purpose |
|---|---|
| `backend/GamingCafeApi/Models/PaymentRecords.cs` | `PaymentLedgerTypes` (types, CASH/UPI/CARD, reference rule), `PaymentReceipt`, `PaymentReconciliation` entities. |
| `backend/GamingCafeApi/Services/PaymentLedger.cs` | Pure ledger math (balance, outstanding, statuses), request fingerprint (SHA-256), `CafeClock` (business day in Asia/Kolkata). |
| `backend/GamingCafeApi/Services/PaymentReconciliationService.cs` | Day-end preview and recording. |
| `backend/GamingCafeApi/Controllers/PaymentsController.cs` | Payment, refund, void, adjustment, receipt and reconciliation endpoints (§3). |
| `backend/GamingCafeApi/Data/Migrations/20261209100000_PaymentRecordingAndReconciliation.cs` | Schema (§4). |
| `Tests/BackendTests/PaymentLedgerTests.cs` | 17 unit cases. |
| `Tests/IntegrationTests/M02PaymentRecordingTests.cs` | 10 PostgreSQL/HTTP integration tests, each class on its own freshly migrated database. |
| `Documentation/Verification/M02_Payment_Recording_Report.md`, `M02_Payment_Evidence/*` | This report and the evidence. |

**Changed**
| File | Change |
|---|---|
| `Services/BillingService.cs` | Rewritten around one transactional write path. `ConfirmCashAsync`, `ConfirmCashRefundAsync`, `RecordPaymentFailureAsync` and `VoidInvoiceAsync` keep their signatures and routes and now use that path. |
| `Controllers/BillingController.cs` | Invoice response uses the ledger. `paidAmount` = net received and `remainingBalance` = outstanding, as before. New fields `settledAmount`, `refundedAmount` and `amountDue`. Each payment shows `relatedPaymentId`, `reason` and `receiptNumber`. |
| `Models/Entities.cs`, `Data/GamingCafeDbContext.cs` | New payment columns, receipt and reconciliation mappings. |
| `Data/DatabaseSchemaCompatibility.cs` | Startup check requires the new tables, columns and unique indexes. |
| `Services/FinanceAndOperationsServices.cs` | The cash drawer's cash-in sums exclude legacy discount rows, which never moved cash. |
| `Program.cs` | Registers `PaymentReconciliationService`. |
| Tests: `SessionPricingAndLifecycleTests.cs`, `PostgreSqlIntegrationTests.cs`, `PackagedMigrationTests.cs` | Expect `INITIAL_PAYMENT` for settlements. Add the new migration to the expected migration list. |
| Build repair (not M02 logic): `Services/Services.cs`, `client/GamingCafeClientShared/DTOs/SharedDtos.cs`, `Tests/BackendTests/BusinessModulesTests.cs`, `Tests/IntegrationTests/AdminSessionSnapshotTests.cs` | Compile fixes described in §1. A03's quote fields are restored as contract fields only, with no behaviour. |

## 3. Payment API

Base route `api/billing`, JWT required. Responses look like `{ replayed, payment, receipt, invoice: { invoiceTotal, amountDue, settled, refunded, netReceived, outstanding, invoiceStatus } }`. A replay also sets the header `Idempotent-Replayed: true`.

| Method & route | Role | Body | Notes |
|---|---|---|---|
| `POST invoices/{invoiceId}/payments` | STAFF+ | `amount, paymentMethod (CASH/UPI/CARD), idempotencyKey, reference?, allowPartial` | UPI and CARD require `reference`. Overpayment → 409. A partial payment requires `allowPartial`. |
| `GET invoices/{invoiceId}/balance` | STAFF+ | | Ledger balance. |
| `GET invoices/{invoiceId}/receipts` | STAFF+ | | All receipts of the invoice. |
| `POST payments/{paymentId}/refunds` | ADMIN | `amount, idempotencyKey, reason, reference?` | Cannot exceed what remains on that payment. |
| `POST payments/{paymentId}/void` | ADMIN | `idempotencyKey, reason` | Full reversal. Allowed once, and only while the payment has no refund or correction. |
| `POST payments/{paymentId}/adjustments` | ADMIN | `amount (signed), idempotencyKey, reason` | Correction linked to a payment. |
| `GET payments/{paymentId}/receipt`, `GET receipts/{receiptNumber}` | STAFF+ | | Receipt lookup. |
| `GET reconciliation/daily?date=yyyy-MM-dd` | ADMIN | | Preview, or the recorded result for that date. |
| `POST reconciliation/daily` | ADMIN | `businessDate, notes?` | Records the day once. Refused for a future date, an already-recorded date, or a day with an open shift. |

Existing routes `invoices/{id}/cash-confirmations`, `cash-refunds`, `void` and `payment-failures` are unchanged for callers.

Error codes:
- `IDEMPOTENCY_KEY_REUSED` → 409 (same key, different payload)
- business-rule conflicts → 409
- validation errors → 400
- role failures → 403
- unexpected database errors → 500, with the transaction rolled back

## 4. Migration `20261209100000_PaymentRecordingAndReconciliation`

Raw SQL, matching the branch's other migrations.

- `session_payments`:
  - new columns `request_fingerprint` (64 hex characters), `related_payment_id` (FK with RESTRICT, cannot point to itself) and `reason`;
  - type check now includes `VOID`;
  - sign check: REFUND and VOID rows are negative;
  - reversal rows require a reason and a target;
  - UPI and CARD money-in rows require a reference (`NOT VALID`, so legacy rows are untouched);
  - one VOID per payment (`uq_session_payments_single_void`).
- Trigger `trg_session_payments_ledger_check` locks the target row with `FOR NO KEY UPDATE` and enforces two rules:
  - a refund, void or correction never exceeds what remains on its payment;
  - a fingerprinted money-in row never overpays its invoice.

  This backstops the service, so even raw SQL cannot overpay.
- `payment_receipts`:
  - one receipt per payment (`uq_payment_receipts_payment`);
  - unique `receipt_number` `RCPT-yyyyMMdd-NNNNNN`, from sequence `payment_receipt_number_seq`;
  - trigger `trg_payment_receipts_check` requires that the amount, method, reference and invoice match the payment;
  - immutable.
- `payment_reconciliations`:
  - unique per `business_date`;
  - CHECKs that the net and cash arithmetic adds up and that the status matches it;
  - immutable.
- Down refuses to run if any M02 data exists, so history is never deleted.

Verified: Up → Down → Up applied cleanly with psql, the migration applies on fresh databases through `dotnet ef database update`, and the packaged-migration tests pass.

## 5. Idempotency evidence

- The key is unique in the database. The service stores a SHA-256 fingerprint of the canonical payload (operation, target, amount, method, reference, reason, allowPartial).
- Every write runs in one ReadCommitted transaction that first locks the session row and then the invoice row (`FOR NO KEY UPDATE`, in the same order as the session lifecycle). A request that loses a race finds the winner by key and returns its result.
- A retry returns the original payment and receipt and writes nothing new. A reused key with a different payload returns 409. Legacy rows without a fingerprint are compared field by field.
- Integration test `ConcurrentRequests_NeverDuplicateOrOverpay`:
  - 8 parallel requests with the same key produce 1 row and 1 receipt, and only one response is not a replay;
  - 6 parallel full payments with different keys produce exactly 1 success and 5 conflicts;
  - 6 parallel one-third slices produce exactly 3 successes, so the invoice is never overpaid.
- Live run, invoice INV-20261209-1F7C7564 (₹60): the first call returned 200 with `replayed:false`. The retry returned 200 with header `Idempotent-Replayed: true`, the same payment id and the same receipt RCPT-20261209-000001. The same key with a different payload returned 409 `IDEMPOTENCY_KEY_REUSED`. The database holds `rows_for_retried_key = 1`. See `M02_Payment_Evidence/acceptance_run_2026-12-09.txt`.

## 6. Partial payments, refunds, voids, adjustments, receipts

- **Balance:**
  - settled = money in − voids ± corrections;
  - outstanding = max(0, amount due − settled);
  - net received = settled − refunds;
  - refunds do not reopen the balance;
  - legacy discount rows reduce the amount due.
- **Invoice status:** ISSUED, then PARTIALLY_PAID, then PAID, or REFUNDED. Session status is derived from its invoices.
- **Reversals:** refunds, voids and corrections are new rows linked to the original payment. The original row never changes, because the ledger is immutable. Each reversal carries a reason, the actor, a timestamp, an audit-log entry and its own receipt. Reversals require the ADMIN role.
- **Receipts:** each payment row gets exactly one receipt, created in the same transaction. The receipt shows the invoice total, settled, refunded and outstanding amounts after that payment. A retry returns the same receipt.
- **Rollback:** a test-only failing trigger on `payment_receipts` makes the insert fail. The API returns 500 and no payment, receipt, audit entry or status change persists. The retry then succeeds.

## 7. Reconciliation evidence (live run, 9 Dec 2026, Asia/Kolkata day)

| Check | Value |
|---|---|
| Invoices | 2 invoices totalling ₹120.00; settled ₹120.00; outstanding ₹0 |
| Payments | 3 rows (CASH 60, UPI 30 ref `UPI-ACCEPT-001`, CARD 30 ref `CARD-ACCEPT-001`); payments total ₹120.00; net collected ₹120.00 |
| Receipts | 3 receipts totalling ₹120.00; payments without a receipt: 0 |
| By method | cash ₹60, UPI ₹30, card ₹30 |
| Cash drawer | opening ₹1000 + cash ₹60 = expected ₹1060; counted ₹1060; difference ₹0.00 |
| Result | **BALANCED**, recorded by admin. A second record for the same day returned 409. |

The integration test `DayEnd_ReportsADiscrepancy_WhenCountedCashDiffers` covers the case where counted cash differs from expected cash, which is recorded as DISCREPANCY with the difference.

## 8. Test results (Release build, isolated PostgreSQL 17 test database `gcms_dm_it_pay4`)

| Suite | Baseline (upstream head with build repair only) | With M02 |
|---|---|---|
| Unit (`GamingCafe.Api.Tests`) | 213 tests, 209 passed, 4 failed | 230 tests, 226 passed, **4 failed (the same 4)** |
| Integration (`GamingCafe.IntegrationTests`) | 190 tests, 145 passed, 22 failed, 23 M03 skipped | 200 tests, 160 passed, 17 failed, 23 M03 skipped |
| M02 unit (`PaymentLedgerTests`) | n/a | 17 of 17 passed |
| M02 integration | n/a | 10 of 10 passed |

The remaining failures are all upstream and outside M02:
- **A03 signed quote** (4 unit tests, plus `PricingQuoteToSessionStart…`): `QuoteReference` and the quote's signing were dropped by merge `5723525`, and the quote total is `40` where the test expects `180`. The baseline fails with the identical message.
- **Device commands / SignalR agent** (`DeviceFlowHttpTests`, `ObservedLockRecovery`, `K01*`, `StationMigration`): these fail on timing and file locks (`command-journal.bin` in use, ack ordering), and the failing set changes between runs both before and after M02.
- **Packaged/station migrations** (`Upgrade_RefusesAnIncompleteExistingStationStage`, `ExtensionCrossingExpiry…`, `PostgreSql_NetworkTypes…`): these fail the same way in the baseline.

Two regressions found during verification were fixed:
1. A completion-vs-cash-settlement race deadlocked. Payments now lock session then invoice with `FOR NO KEY UPDATE`, and database aborts map to a retryable 409.
2. The payment tests' cash payments leaked into another suite's open cash-drawer shift. The payment tests now run on their own database.

The affected suites (`SessionManagerHttpTests`, `SessionCompletionLockTests`, M02) were rerun 3 times and passed every time except the A03 baseline test.

## 9. Coordination

| Owner | Contract touched | Status |
|---|---|---|
| M01 (wallet / customers) | WALLET is not a recordable method in M02, so `POST …/payments` refuses it. When M01 exposes a wallet debit, it should call this endpoint with its own key. | **Pending.** No contact made from this session. |
| K02 (session lifecycle) | Session completion and payments now lock session → invoice in the same order. `SessionPaymentStatus` is derived from invoice statuses. Settlements are typed `INITIAL_PAYMENT` / `EXTENSION_PAYMENT` instead of `ADJUSTMENT`. | **Pending review.** K02 code was not modified; the lifecycle tests pass. |
| M03 (reports / finance) | Reports should count `VOID` and treat `ADJUSTMENT` with a `related_payment_id` as a correction and without one as a legacy discount. The cash drawer already does this. | **Pending.** `ReportsController` and the dashboard queries were not changed. |
| A03 (pricing quote) | Signed-quote regression from merge `5723525` (above). | **Blocker to report to the A03 owner.** Out of M02 scope. |

## 10. Restrictions honoured

- Amounts come from invoices and settings; nothing is hardcoded.
- No payment gateway: UPI and CARD are recorded with a manual reference.
- No new invoice functionality.
- History is never deleted. The ledger is append-only and the Down migration refuses to run when data exists.
- Every write is authorized (STAFF or ADMIN) and audited in the same transaction.
- No M01, K02 or M03 code was changed beyond the minimal compile repair.
- Every result above comes from an actual run; the raw summaries are in `M02_Payment_Evidence/test_results_summary.txt`.

## 11. Commit and review

- Local commit on `Dev-manju`, not pushed and with no PR.
- Reviewer approval: **not obtained.**
