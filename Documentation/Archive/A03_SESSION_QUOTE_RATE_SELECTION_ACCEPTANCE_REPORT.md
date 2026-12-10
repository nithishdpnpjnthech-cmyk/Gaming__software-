# A03 – Session Quote & Rate Selection UI Acceptance Report

**Project:** Gaming Café Management System (GCMS)  
**Subtask:** A03 – Connect the Session Quote and Rate Selection UI  
**Repository:** `D:\demo\Gaming__software-`  
**Branch:** `Dev-amr` (HEAD commit `38283f5`, local changes preserved uncompressed/uncommitted as instructed)  
**Date:** `2026-12-08`  

---

## 1. Requirements Checklist

| Requirement | Status | API / Implementation Evidence | Test Evidence |
|---|---|---|---|
| **Task 1 – Audit existing implementation** | **COMPLETE** | Audited `SessionsPage.tsx`, `StartForm.tsx`, `session-billing-api.ts`, `BillingPage.tsx`, `BillingController.cs`, `SessionsController.cs`, `Services.cs`, `BillingService.cs`. | Documented & mapped in this report and `GCMS_TASKS_1_TO_20_COMPLETION_AUDIT.md`. |
| **Task 2 – Customer & guest selection** | **COMPLETE** | `GET /api/customers` search with loading (`Searching customers…`), empty state (`No registered customers found…`), API failure fallback, disabled inactive profiles, `"Use a guest"` switch, and blank-guest-name guard in `SessionsPage.tsx`. | `BillingAndSessions.test.tsx` (`customer search, hourly rate selection...`, `Use a guest`, `customer search loading, empty, and error states and blocks blank guest name`); `SessionManagerHttpTests`. |
| **Task 3 – Approved rate & duration selection** | **COMPLETE** | `GET /api/sessions/rates` & `GET /api/sessions/packages`; UI filters `.filter(r => r.isActive)` & `.filter(p => p.isActive)`; validates integer `1–720` min & presets (`30m`–`180m`); passes `rateId`/`packageId` cleanly. | `BillingAndSessions.test.tsx` (`excludes inactive rates...`), `SessionPricingAndLifecycleTests`, `SessionManagerHttpTests`. |
| **Task 4 – Server-generated quote integration** | **COMPLETE** | `GET /api/sessions/calculate-price` returns `PriceCalculationResultDto` with base amount, discount, GST amount/% , tax policy, `QuotedAtUtc`, `QuoteExpiresAtUtc`, and HMAC `QuoteReference`; displayed cleanly in `SessionsPage.tsx` & `StartForm.tsx`. | `BillingAndSessions.test.tsx`, `StartForm.test.tsx`, `SessionPricingAndLifecycleTests`, `SessionManagerHttpTests`. |
| **Task 5 – Invalid quote blocks session start** | **COMPLETE** | **Frontend:** `validateServerQuote` + `SessionsPage`/`StartForm` block submit when quote fails, loads, has missing `quoteReference`, expires, or mismatches `rateId`/`packageId`/`durationMinutes`. **Backend:** `StartSessionAsync` rejects blank/tampered `QuoteReference` (`ArgumentException` -> `400`) and expired/mismatched selections or `RateId` changes (`SessionConflictException` -> `409`). | `BillingAndSessions.test.tsx` (expired + refresh, quote API failure, missing `quoteReference`, mismatched `rateId`), `StartForm.test.tsx` (`3/3`), `SessionPricingAndLifecycleTests`, `SessionManagerHttpTests` (`400` tampered & `409` mismatch). |
| **Task 6 – Invoice, payment & history integration** | **PARTIALLY COMPLETE** *(Cash & Postpaid complete; Prepaid Wallet & UPI/Card/Split backend absent)* | `SessionInvoice` created on session start; `BillingPage.tsx` & `SessionsPage.tsx` integrate `GET /api/billing/invoices`, `/{id}`, `/payments`, `/cash-confirmations`, `/payment-failures`, `/cash-refunds`, `/void`, `/apply-offer`, idempotency keys & `inFlight` locks. **Prepaid Wallet (Unavailable)** stays disabled (`PREPAID_WALLET_STATUS.available = false`); `UPI`/`CARD`/`SPLIT` have no settlement endpoints. | `BillingPage` (`4/4`), `BillingServiceTests`, `SessionManagerHttpTests` (`6/6`). |
| **Task 7 – Tax policy accuracy** | **COMPLETE** | `PricingEngine` uses server `system_settings` (`billing.tax_percent`), computes `appliedDiscount = Math.Min(discount, base)`, `finalTotal = Math.Round(Math.Max(0, base - appliedDiscount), 2)`, and tax-inclusive GST `finalTotal * taxRate / (100 + taxRate)`. Both `SessionsPage` & `StartForm` display server `taxPolicy` & breakdown without client calculation. | `SessionPricingAndLifecycleTests`, `BillingAndSessions.test.tsx`, `StartForm.test.tsx`. |
| **Task 8 – Tests** | **COMPLETE** | Added frontend & backend tests covering customer loading/empty/error, blank guest blocking, inactive rate exclusion, missing `quoteReference`, rate mismatch, blank backend `QuoteReference`, and tax policy display. | Vitest (`213/217`, `71/71` non-legacy Session Manager, `3/3` StartForm, `4/4` BillingPage); Backend (`131/133`); PostgreSQL HTTP (`6/6`); Security (`16/16`). |
| **Task 9 – Build & verification** | **COMPLETE** | Ran frontend production build (`tsc && vite build`), Backend API Release build, IntegrationTests Release build, SecurityTests, BackendTests, PostgreSQL `SessionManagerHttpTests`, and Vitest after final edits. | Exact counts recorded in Section 6 below. |
| **Task 10 – Documentation & Jira evidence** | **PARTIALLY COMPLETE** *(Report complete; external Jira update pending)* | Created `A03_SESSION_QUOTE_RATE_SELECTION_ACCEPTANCE_REPORT.md` + copy-ready Jira comment (no Jira plugin/credentials connected in this environment). | Verified via `list_plugin_accounts`. |

---

## 2. Files Changed in This A03 Pass

- [backend/GamingCafeApi/Services/Services.cs](file:///D:/demo/Gaming__software-/backend/GamingCafeApi/Services/Services.cs) — Updated `GamingSessionService.StartSessionAsync` so explicitly supplied blank/whitespace `QuoteReference` is rejected with `ArgumentException` (`400 BadRequest`), and enforced `quoted.RateId != pricing.RateId` check (`409 Conflict`) to block sessions whenever the resolved pricing rate changed since quote creation.
- [frontend/GamingCafeAdmin/src/types/index.ts](file:///D:/demo/Gaming__software-/frontend/GamingCafeAdmin/src/types/index.ts) — Added `rateId`, `packageId`, and `currency` fields to `PriceQuote`.
- [frontend/GamingCafeAdmin/src/services/session-billing-api.ts](file:///D:/demo/Gaming__software-/frontend/GamingCafeAdmin/src/services/session-billing-api.ts) — Hardened `validateServerQuote` to require non-empty `quoteReference`, integer duration (`1–720`), and matching `rateId`/`packageId` alongside `pricingType`, `durationMinutes`, and `quoteExpiresAtUtc`.
- [frontend/GamingCafeAdmin/src/pages/SessionsPage.tsx](file:///D:/demo/Gaming__software-/frontend/GamingCafeAdmin/src/pages/SessionsPage.tsx) — Filtered `rates` & `packages` to active items only; added `customerSearchLoading`, empty-result message, blank-guest guard, `quoteLoading` & negative-discount guard, non-expired invalid-quote alert + `"Refresh quote"` action, and blocked submit while quotes load/error/mismatch.
- [frontend/GamingCafeAdmin/AdminDashboard/src/features/sessions/components/StartForm.tsx](file:///D:/demo/Gaming__software-/frontend/GamingCafeAdmin/AdminDashboard/src/features/sessions/components/StartForm.tsx) — Filtered active rates/packages, passed `rateId`/`packageId` into `validateServerQuote`, rendered discount + server `taxPolicy` (`Tax inclusive (...)`), and surfaced non-expired invalid quote errors + `"Refresh quote"`.
- [frontend/GamingCafeAdmin/src/pages/__tests__/BillingAndSessions.test.tsx](file:///D:/demo/Gaming__software-/frontend/GamingCafeAdmin/src/pages/__tests__/BillingAndSessions.test.tsx) — Updated baseline mock quote fixture with `quoteReference` and added 3 A03 tests (customer loading/empty/error + blank guest block; inactive rate exclusion + tax/discount + quote failure retry/block; missing `quoteReference` + `rateId` mismatch blocking).
- [frontend/GamingCafeAdmin/AdminDashboard/src/features/sessions/components/StartForm.test.tsx](file:///D:/demo/Gaming__software-/frontend/GamingCafeAdmin/AdminDashboard/src/features/sessions/components/StartForm.test.tsx) — Updated baseline mock quote fixture with `quoteReference` and added A03 test verifying `taxPolicy` display & `rateId` mismatch blocking on `StartForm`.
- [Tests/BackendTests/SessionPricingAndLifecycleTests.cs](file:///D:/demo/Gaming__software-/Tests/BackendTests/SessionPricingAndLifecycleTests.cs) — Added blank `QuoteReference` (`"   "`) rejection and alternate-rate mismatch rejection assertions to `StartSession_ValidatesSignedQuoteAndRejectsTamperedExpiredOrChangedRates`.
- [Tests/IntegrationTests/SessionManagerHttpTests.cs](file:///D:/demo/Gaming__software-/Tests/IntegrationTests/SessionManagerHttpTests.cs) — Added `409 Conflict` HTTP assertion when session parameters mismatch the signed `QuoteReference`.
- [A03_SESSION_QUOTE_RATE_SELECTION_ACCEPTANCE_REPORT.md](file:///D:/demo/Gaming__software-/A03_SESSION_QUOTE_RATE_SELECTION_ACCEPTANCE_REPORT.md) — This report.

---

## 3. API Endpoints Verified

- **Customers:** `GET /api/customers?search=&offset=&limit=`
- **Rates & Packages:** `GET /api/sessions/rates`, `GET /api/sessions/packages`
- **Quote & Session Start:** `GET /api/sessions/calculate-price`, `POST /api/sessions/start`
- **Invoices, Payments & History:** `GET /api/billing/invoices`, `GET /api/billing/invoices/{id}`, `GET /api/billing/invoices/payments`, `POST /api/billing/invoices/{id}/cash-confirmations`, `POST /api/billing/invoices/{id}/payment-failures`, `POST /api/billing/invoices/{id}/cash-refunds`, `POST /api/billing/invoices/{id}/void`, `POST /api/billing/invoices/{invoiceId}/apply-offer`
- **Cash Drawer:** `GET /api/cash-drawer/current`, `GET /api/cash-drawer/shifts`, `GET /api/cash-drawer/reconciliation`

---

## 4. Invalid Quote Blocking Proof & Tax Policy Verification

1. **Missing `quoteReference`:** `validateServerQuote` rejects null/blank `quoteReference` (`Quote reference is missing. Refresh the quote before starting the session.`); `SessionsPage` and `StartForm` keep the submit button disabled. Backend `StartSessionAsync` rejects blank `QuoteReference` with `ArgumentException` (`400 BadRequest`).
2. **Failed / Errored Quote API:** Both `SessionsPage` (including `GST rate not set` / network failures) and `StartForm` disable submission, show the server error message, and render `"Retry quote"` / Settings link without calling `POST /api/sessions/start`.
3. **Expired Quote:** `validateServerQuote` compares `quoteExpiresAtUtc` against live clock (`useClock()`); once expired (`secondsRemaining <= 0`), submit stays disabled until operator clicks `"Refresh quote"`. Backend `StartSessionAsync` rejects expired `ExpiresAtTicks` with `409 Conflict`.
4. **Tampered Quote:** HMAC-SHA256 verification in `SessionQuoteSigner.TryValidate` rejects tampered `QuoteReference` with `400 BadRequest` (verified in `SessionManagerHttpTests` and `SessionPricingAndLifecycleTests`).
5. **Mismatched Selection (`rateId` / `packageId` / `durationMinutes`):** Frontend `validateServerQuote` checks `pricingType`, `durationMinutes`, `rateId`, and `packageId` against the returned quote; backend `StartSessionAsync` rejects `PricingType`, `PackageId`, `RateId` (`pricing.RateId` and `request.RateId`), `DurationMinutes`, `DiscountAmount`, `TotalAmount`, or `GstPercentage` mismatches with `409 Conflict`.
6. **Tax Policy Accuracy:** `PricingEngine` pulls `billing.tax_percent` from `system_settings` and applies tax-inclusive GST (`finalTotal * taxRate / (100 + taxRate)`), returning `"Tax inclusive (<rate>%)"` rendered directly in `SessionsPage` and `StartForm` alongside INR (`₹`) currency formatting without client recalculation.

---

## 5. Remaining Dependencies & Blockers

1. **M01/M02 Prepaid Customer Wallet (Blocked):** Zero `customer_wallets` / `wallet_transactions` tables and zero wallet balance, top-up, prepaid debit, wallet refund, or ledger APIs exist on the backend. `Prepaid Wallet (Unavailable)` remains safely disabled (`PREPAID_WALLET_STATUS.available = false`).
2. **Non-Cash Payment Settlement (`UPI`, `CARD`, `SPLIT`):** `StartSessionAsync` accepts those labels on `GamingSession.PaymentMethod`, **but** `BillingController`/`BillingService` only implement `PaymentMethod = "CASH"` confirmations and refunds (`cash-confirmations`, `payment-failures`, `cash-refunds`).
3. **Pre-existing Unrelated Baseline Test Failures:** `2` backend tests (`JwtAndAuthTests.AcknowledgeCommand_EnforcesWakeScheduledAndDistinctFailureRejectedUnsupportedRules`, `SessionPricingAndLifecycleTests.RemoteCommandsAndAcknowledgements_DoNotAlterActiveOrPausedSessionTimers` sending `"ACKNOWLEDGED"` rejected since commit `0caf5a1`) and `4` frontend tests (`live.test.ts:23`, `RemoteCommands.test.tsx:428,442`, legacy `/sessions` `BillingAndSessions.test.tsx:787`) predate this work and remain tracked outside A03.
4. **Jira External Integration:** No Jira plugin account is connected (`list_plugin_accounts`: none); external Jira update remains pending.

---

## 6. Exact Build & Test Verification Results (After Final Edits)

### Builds
- **Frontend Production Build (`npm.cmd run build` -> `tsc && vite build`):** Exit `0`, `✓ 2728 modules transformed`, `✓ built in 5.36 s`.
- **Backend API Release Build (`dotnet build backend\GamingCafeApi\GamingCafe.Api.csproj -c Release --no-restore`):** Exit `0`, `0 Warning(s), 0 Error(s)` (`5.44 s`).
- **IntegrationTests Release Build (`dotnet build Tests\IntegrationTests\GamingCafe.IntegrationTests.csproj -c Release --no-restore`):** Exit `0`, `0 Warning(s), 0 Error(s)` (`3.96 s`).

### Automated Tests
- **SecurityTests (`Tests\SecurityTests\GamingCafe.SecurityTests.csproj -c Release --no-restore`):** **16 passed, 0 failed, 0 skipped** (`9 s`).
- **PostgreSQL HTTP IntegrationTests (`Tests\IntegrationTests\GamingCafe.IntegrationTests.csproj -c Release --no-build --filter 'FullyQualifiedName~SessionManagerHttpTests'`, isolated scratch DB `gcms_a03_scratch_*`):** **6 passed, 0 failed, 0 skipped** (`3 s`).
- **Backend Unit Tests (`Tests\BackendTests\GamingCafe.Api.Tests.csproj -c Release --no-restore`):** **131 passed, 2 failed, 0 skipped** (`133 total`, `2 s`). All pricing, signed quote validation, billing, and cash drawer tests pass; only the `2` pre-existing `Status = "ACKNOWLEDGED"` command tests fail.
- **Frontend Vitest Suite (`npm.cmd test` -> `vitest run`):** **213 passed, 4 failed, 0 skipped** (`217 total` across `22` test files: `19 passed, 3 failed`, `10.09 s`).
  - `BillingPage`: `4/4` passed
  - Non-legacy `Session Manager`: `71/71` passed (only legacy `/sessions` line `787` failed)
  - `StartForm.test.tsx`: `3/3` passed
  - `BusinessModules.test.tsx`: `6/6` passed
  - Remaining `4` failures are all verified pre-existing baseline failures (`live.test.ts:23`, `RemoteCommands.test.tsx:428,442`, `BillingAndSessions.test.tsx:787`).

---

## 7. Copy-Ready Jira Completion Comment for A03

```text
A03 – Connect Session Quote & Rate Selection UI (Verification & Hardening Complete)

Branch: Dev-amr | Commit Base: 38283f5 (+ uncommitted A03 hardening & test additions)

Completed & Verified:
- Customer & Guest Selection: Wired `GET /api/customers` search with loading/empty/error states, disabled inactive profiles, `"Use a guest"` walk-in switch, and blank-guest submission guard.
- Approved Rates & Packages: Filtered active rates/packages (`GET /api/sessions/rates`, `/packages`), integer duration validation (1–720m), and consistent `rateId`/`packageId` propagation.
- Server Quote & Tax Policy: Connected `GET /api/sessions/calculate-price` showing server base amount, discount, GST amount/%, `"Tax inclusive (...)"` policy, expiry countdown, and `QuoteReference` in both Session Manager (`SessionsPage`) and Quick Start (`StartForm`) without client calculations.
- Invalid Quote Blocking (Frontend & Backend):
  * Frontend `validateServerQuote` + form guards block submit on loading/failed quotes, missing `quoteReference`, expiry, or `rateId`/`packageId`/`durationMinutes` mismatch.
  * Backend `GamingSessionService.StartSessionAsync` rejects blank/tampered `QuoteReference` (`400 BadRequest`) and expired/mismatched quotes or resolved `RateId` changes (`409 Conflict`).
- Invoice, Cash & Postpaid Billing: Integrated persisted `SessionInvoice`, partial/full Cash confirmation, Postpaid `ISSUED` workflows, Payment History filters, idempotency keys, and Cash Drawer reconciliation; kept `Prepaid Wallet (Unavailable)` disabled pending M01/M02.

Verification (Executed After Final Edits):
- Backend API Release Build: 0 warnings, 0 errors
- IntegrationTests Release Build: 0 warnings, 0 errors
- Frontend Production Build (`tsc && vite build`): Succeeded (2728 modules, 5.36s)
- SecurityTests: 16/16 passed
- PostgreSQL HTTP IntegrationTests (`SessionManagerHttpTests`, isolated DB): 6/6 passed
- Backend Unit Tests (`GamingCafe.Api.Tests`): 131/133 passed (0 A03/billing failures; 2 pre-existing `Status = "ACKNOWLEDGED"` failures from `0caf5a1`)
- Frontend Vitest: 213/217 passed (BillingPage 4/4, StartForm 3/3, non-legacy Session Manager 71/71; 4 pre-existing baseline failures in `live.test.ts`, `RemoteCommands.test.tsx`, legacy `/sessions`)

Remaining External Blockers:
- M01/M02 Prepaid Customer Wallet backend schema (`customer_wallets`, `wallet_transactions`) and wallet top-up/debit/refund endpoints are not yet provisioned (`UPI`/`CARD`/`SPLIT` settlement endpoints also absent).

Note: Pending final commit & live physical UI/UAT check before closing A03.
```

