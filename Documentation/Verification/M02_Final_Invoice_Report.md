# M02 – Finalize One Invoice Per Eligible Session

Branch `m02/invoice-finalization` (worktree `Gaming__software-m02`), cut from `origin/Development/review` @ `8c4155a`. Committed locally only — not pushed.
Verification date: 2026-12-08. All database work ran on the isolated drill cluster `127.0.0.1:5456` (databases `gcms_m02_it_final`, `gcms_branch_stage1_test_m02final`). The developer/production database (`GamingCafeDB`, port 5433) was never touched.

> **Update — merged into `Dev-manju` (2026-12-08).** Dev-manju makes the tax method configurable (`billing.tax_method` = `INCLUSIVE` or `EXCLUSIVE`, snapshotted on each invoice as `tax_method_snapshot`). M02 was adapted: each line records its source invoice's method (no snapshot = `INCLUSIVE`, the rule those invoices were issued under) and its tax is recomputed with Dev-manju's `PricingCalculator.ApplyTax`, which must reproduce the invoice total; the header method is `INCLUSIVE`, `EXCLUSIVE` or `MIXED`. The migration's CHECKs follow: line `total = subtotal − discount (+ tax when EXCLUSIVE)`, and the source-invoice guard also freezes `tax_method_snapshot`. `PricingEngine.IncludedGst` was dropped (Dev-manju's pricing engine replaced the inline formulas it served). Sections below describe the original branch; the walkthrough HTML/PDF and its screenshots were captured there (`GST_INCLUSIVE`, now `INCLUSIVE`).

## 1. Audit report (state before M02)

| Area | Finding |
|---|---|
| Invoice model | One `session_invoices` row is issued at session start and one per extension (prepaid, purchased-duration billing). Nothing combined them into one final invoice; there were no line items. |
| Existing finalization | Karthik's `session_invoice_finalizations` (commit `3465e7d`) writes one completion record per session (unique `session_id`) inside the completion transaction. It records which invoice ids existed, but has no amounts, no lines and no immutability. M02 builds on it rather than duplicating it. |
| Pricing / tax | `PricingEngine` prices from settings/rates/packages; GST is *inclusive*: `tax = round(total × rate / (100 + rate), 2)`. The rate comes from setting `billing.tax_percent` (no default) and is snapshotted on each invoice (`tax_percentage_snapshot`). |
| Mutation paths | `OfferService.ApplyOfferToInvoiceAsync` could change an issued invoice's amounts at any time. `UpdateInvoiceAsync` exists but has no callers. Nothing prevented SQL edits of billed amounts. |
| Duplicates | Nothing prevented more than one "final" document per session (there was none). |
| Build | `Development/review` head did not build: a bad merge (`2cd6846`) left 4 CS0103 errors in `AgentWorkerService.cs`. Repaired in a separate commit (`9ab9f59`) by restoring the block from `0caf5a1` — outside M02 scope but required to build/test anything. |

## 2. Changed files and purpose

| File | Purpose |
|---|---|
| `Models/SessionFinalInvoice.cs` (new) | `SessionFinalInvoice` header + `SessionFinalInvoiceLine`; every property `init`-only. |
| `Services/FinalInvoiceComposer.cs` (new) | Pure eligibility checks + composition of header and lines from the invoices' snapshots; deterministic number `FIN-yyyyMMdd-<12 hex of session id>`. |
| `Services/InvoiceFinalizationService.cs` (new) | Get / idempotent finalize: row lock on the session, re-check, compose, insert + audit in one transaction; unique-violation → returns the existing invoice. |
| `Controllers/FinalInvoicesController.cs` (new) | `GET`/`POST api/billing/sessions/{sessionId}/final-invoice`. |
| `Data/Migrations/20261208120000_SessionFinalInvoices.cs` (new) | Tables, constraints, immutability and consistency triggers (raw SQL, like the branch's other migrations). |
| `Data/GamingCafeDbContext.cs` | DbSets + mappings; `SaveChanges` refuses Modified/Deleted final-invoice entities. |
| `Repositories/Repositories.cs` | `SaveLifecycleChangesAsync`: on COMPLETED, adds the final invoice in the same transaction as the completion record; if ineligible, audits `FINAL_INVOICE_DEFERRED` and still completes. |
| `Services/Services.cs` | (original branch) `PricingEngine.IncludedGst` extracted. On Dev-manju: not needed; lines use `PricingCalculator.ApplyTax`. |
| `Services/FinanceAndOperationsServices.cs` | Offers are refused on an invoice that is a final-invoice line. |
| `Data/DatabaseSchemaCompatibility.cs` | New tables/indexes/triggers added to the startup schema check. |
| `Program.cs` | Registers `InvoiceFinalizationService`. |
| `Tests/BackendTests/FinalInvoiceComposerTests.cs` (new) | 20 unit tests. |
| `Tests/IntegrationTests/M02FinalInvoiceTests.cs` (new) | 7 PostgreSQL integration tests. |
| `Tests/IntegrationTests/PackagedMigrationTests.cs` | Expects the new migration. |

No API was removed; no unrelated module was changed.

## 3. Implementation summary

* **When**: a session's final invoice is created inside the session-completion transaction (end, expiry, any path that sets COMPLETED). Cancelled sessions never get one.
* **Pricing/tax**: nothing is re-priced and no price or rate is hard-coded. Each line copies its source invoice's subtotal, discount, total and `tax_percentage_snapshot`; line tax = `PricingCalculator.ApplyTax(subtotal − discount, snapshotRate, snapshotMethod)` — the same calculation used when the invoice was issued. Header = sums of lines. Cancelled source invoices are excluded.
* **Eligibility** (all must hold, otherwise 409 with reasons / deferred audit): session COMPLETED with end time; completion record exists, matches, is COMPLETED, and its invoice-id set equals the session's invoices; ≥1 billable invoice; one 3-letter currency; tax snapshot present, 0–100, ≤2 dp; amounts non-negative, ≤2 dp, discount ≤ subtotal, total = subtotal − discount (plus tax for EXCLUSIVE); tax method INCLUSIVE or EXCLUSIVE.
* **Duplicates**: unique `session_id`, `finalization_id`, `final_invoice_number` on the header; unique `source_invoice_id` and `(final_invoice_id, line_number)` on lines. API path takes `SELECT … FOR UPDATE` on the session row, re-checks, and on a unique violation rolls back and returns the existing invoice (`Created=false`).
* **Immutability**: BEFORE UPDATE/DELETE and TRUNCATE triggers on both tables raise SQLSTATE `GCM02`; EF `SaveChanges` refuses modifications/deletions; once an invoice is a final line, a trigger on `session_invoices` blocks changes to its amounts, tax snapshot, currency, number and session (status/payment changes remain allowed); offers are refused.
* **Atomicity**: header, lines and audit commit together; deferred constraint triggers check at commit that the header equals its lines, every line belongs to the same session, and session + completion record are COMPLETED.

## 4. Database changes and migration

Migration `20261208120000_SessionFinalInvoices` (applied on a fresh DB from zero with `dotnet ef database update`):
* `session_final_invoices` (header) and `session_final_invoice_lines` with CHECK constraints (currency format, tax method `INCLUSIVE`/`EXCLUSIVE` (header also `MIXED`), non-negative amounts, `line_count > 0`, `total = subtotal − discount (+ tax when EXCLUSIVE)`, `tax ≤ total`, `line_subtotal = round(quantity × unit_price, 2)`, line type SESSION/EXTENSION, rate 0–100) and the unique constraints above; FKs `ON DELETE RESTRICT`.
* Functions `gcms_reject_final_invoice_change`, `gcms_check_final_invoice`, `gcms_guard_finalized_source_invoice` and 7 triggers.
* `Down` refuses to run if any final invoice exists (it would discard financial records); otherwise drops everything.
* No existing data is modified. Existing completed sessions are not back-filled (see Blockers).

## 5. API endpoints (roles SUPER_ADMIN, ADMIN, STAFF)

| Method | Route | Responses |
|---|---|---|
| GET | `/api/billing/sessions/{sessionId}/final-invoice` | 200 invoice with lines · 404 none |
| POST | `/api/billing/sessions/{sessionId}/final-invoice` | 201 created · 200 `alreadyFinalized: true` (same invoice) · 404 unknown session · 409 `{message, reasons[]}` not eligible · 401 unauthenticated |

## 6. Test results (Release build, executed)

Build: `dotnet build GamingCafe.slnx -c Release` — **0 warnings, 0 errors**.

| Suite | Before M02 (baseline, same base commit) | After M02 |
|---|---|---|
| Unit (`GamingCafe.Api.Tests`) | 126 total, 2 failed | 146 total, **144 passed, 2 failed** (the same 2 baseline tests) |
| Integration (`GamingCafe.IntegrationTests`, PostgreSQL) | 143 total, 16 failed | 150 total, **131 passed, 19 failed** |
| M02 tests | – | **27/27 passed** (20 unit + 7 integration) |

Integration failures after M02, explained:
* 14 are baseline failures, unchanged (DeviceFlowHttpTests agent-journal/command deadline, PostgreSqlIntegrationTests ×4, AdminSessionSnapshot, K01Layout, StationMigration, …). 2 baseline failures passed this run.
* 5 differ from the baseline list: 4 `DeviceFlowHttpTests.ConnectedAgent_*` cases and `K01DeviceLifecycleTests`. The failing `ConnectedAgent` case set changed between consecutive runs; rerun in isolation, those classes plus `ObservedLockRecoveryTests` gave **30/30 passed**. They are concurrency-sensitive under the full parallel run, not M02 regressions.

M02 scenarios covered: successful finalization (session + extension lines, totals, tax); exactly one invoice per session; repeated completion and repeated POST; 12 concurrent finalize requests → 1 created, all return the same id, 1 audit row; immutability via SQL UPDATE/DELETE/TRUNCATE (`GCM02`), via EF, and of source-invoice amounts/tax snapshot, while cash payment of the source invoice still works; unknown (404), active and cancelled (409), unauthenticated (401); calculations (18% → 13.73 / 7.63 / 21.36, per-invoice rates, cancelled excluded, rounding); rollback of API finalization on an injected line-insert failure and retry; rollback of the whole session completion on the same failure; DB rejects a header that does not match its lines at commit.

A first run exposed a real defect (PL/pgSQL trigger read `NEW.final_invoice_id` on header rows → 42703); it was fixed in the migration and the database recreated from scratch before the reported runs.

## 7. Database verification evidence (`gcms_m02_it_final` after the runs)

* Latest migration: `20261208120000_SessionFinalInvoices`.
* 3 unique constraints on the header, 2 on lines; 7 triggers present (consistency triggers deferrable, initially deferred).
* `final_invoices = 87, sessions = 87, duplicates = 0`.
* Header vs. sum of lines mismatches: `0`.
* Sample: `FIN-20261208-94BD2A06EA99` — line 1 SESSION 60.00 @ 18% tax 9.15; line 2 EXTENSION 30.00 tax 4.58.
* Live probe `UPDATE session_final_invoice_lines …` → `ERROR: GCM02: Finalized invoice records are immutable`.
* 5 of 92 completed sessions have no final invoice, all expected: 3 are M02 test fixtures that deliberately defer finalization (audited `FINAL_INVOICE_DEFERRED`, reason "no tax rate snapshot"), 2 are rows an existing test inserts directly as COMPLETED without a completion record (the legacy case below).

## 8. Blockers / open points

1. **Legacy completed sessions** (completed before `session_invoice_finalizations` existed, or written without the lifecycle) have no completion record and are rejected as not eligible. Back-filling them needs a business decision and a data migration; not done.
2. **Deferred sessions** (e.g. an invoice with no tax snapshot) complete normally and are audited; they need the data corrected, then `POST …/final-invoice`.
3. **Branch base**: built on `Development/review`, which contains Karthik's finalization work. `Dev-manju` does not contain it and has 13 merge conflicts with `Development/review`; merge order must be agreed.
4. **Base build repair** (`9ab9f59`) is outside M02 scope and should be reviewed by the owner of `AgentWorkerService`.
5. **Pre-existing failing tests** (2 unit, ~14 integration, plus concurrency-sensitive DeviceFlow/K01 cases) remain; they are unrelated to M02.
6. Not pushed and no PR, per instruction.

## 9. Acceptance criteria

| Criterion | Status | Evidence |
|---|---|---|
| Eligible completed session gets an invoice using server-side pricing/tax rules | Met | Snapshot-based lines, `PricingCalculator.ApplyTax` (inclusive, exclusive, mixed); integration + unit calculation tests |
| Exactly one invoice per session, repeated and concurrent requests | Met | Unique constraints, row lock, conflict handling; concurrency test; DB duplicates = 0 |
| Existing invoice returned instead of a duplicate | Met | POST 200 `alreadyFinalized`, `Created=false` |
| Line items immutable, pricing/tax snapshot preserved, no silent modification | Met | `GCM02` triggers, EF guard, source-invoice guard, offer refusal; tests + live probe |
| Atomic save, rollback on failure, invalid sessions rejected | Met | Rollback tests (API and completion path), deferred consistency check, 404/409 tests |
| Release build, unit + integration tests on a test DB, DB verification | Met | Sections 6–7 |
| No hard-coded prices/tax, no existing API removed, unrelated modules untouched | Met | Code review of diff |
| Legacy sessions finalized | Not met / out of scope | Blocker 1 |
