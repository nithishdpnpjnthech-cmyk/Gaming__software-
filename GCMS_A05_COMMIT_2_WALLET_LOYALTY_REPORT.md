# GCMS A05 Commit 2 — Wallet and loyalty

10 December 2026 · `D:\demo\Gaming__software-` · `Dev-amr` · starting and final HEAD `37baf69` · 17 ahead of `origin/Dev-amr`.

| Workstream | Status | Result |
|---|---|---|
| Task 3 · Wallet | Technically complete, formal sign-off pending | Existing wallet operations were verified. Customer wallet UI updates are scoped to the selected customer, top-up follows the existing two-decimal contract, and live customer snapshots omit fabricated wallet values. |
| Task 4 · Loyalty | Blocked by M05 contract and Project Lead approval | There is no approved loyalty service or ledger. Removed the remaining local points calculation. Authenticated loyalty deep links resolve to an unavailable state. |

## Starting state and prior work

`git status`, `git log -5 --oneline` and `git diff --stat` showed a clean checkout with Commit 1 already committed at `37baf69 feat: complete A05 scope review and membership access controls`. Prior implementation and acceptance closure are in `2d3ec50`. Commit 1's membership access restrictions and legacy Customers redirect were retained. [Commit 1 report](GCMS_A05_COMMIT_1_SCOPE_AND_MEMBERSHIP_REPORT.md)

## Wallet implementation and audit

- Customer wallet API exposes wallet read, optional provisioning, transaction list, and cash top-up. Session billing exposes wallet debit and wallet refund against an existing invoice. Owner and Manager can provision, top up and refund, and all three roles can read and debit eligible session invoices. Inactive and frozen accounts, unsupported amounts, sync conflicts and insufficient balances are handled by the existing server contract. [WalletController](backend/GamingCafeApi/Controllers/WalletController.cs)
- EF Core maps wallets to customers and records typed entries with before/after balances and wallet/customer references. Settlement entries link to the session invoice and payment. PostgreSQL uses a unique per-wallet idempotency key, and the service runs writes in serializable transactions. Top-up reuse returns the original entry. Debit and refund reconcile their payment and invoice within the transaction. [Model mappings](backend/GamingCafeApi/Data/GamingCafeDbContext.cs) · [Wallet migration](backend/GamingCafeApi/Data/Migrations/20261209140000_UserNotificationsAndCustomerWallets.cs) · [Wallet service](backend/GamingCafeApi/Services/NotificationsAndWalletServices.cs)
- Customers already obtains balance and ledger from the API, distinguishes loading, unavailable and unprovisioned states, and re-fetches after confirmed writes. Billing and Session Manager already use the existing wallet settlement client. This pass added an immediate wallet write guard, rejected unsupported fractional amounts before sending them, and kept late results or errors from appearing on another customer's screen. Automatically generated retry keys remain tied to the customer and amount. Switching customers clears the draft top-up fields. The live dashboard adapter omits wallet values; Customers and Billing use dedicated wallet responses. [Customer UI](frontend/GamingCafeAdmin/src/pages/customerPage.tsx) · [Wallet client](frontend/GamingCafeAdmin/src/services/wallet-api.ts) · [Live adapter](frontend/GamingCafeAdmin/AdminDashboard/src/services/live.ts)
- The current selected PostgreSQL suite verified the same-ID top-up replay, two simultaneous debits with one success and one conflict, 20 INR after debit, then 200 INR and three persisted ledger entries after refund. The suite also checks STAFF 403 for top-up and refund. [PostgreSQL tests](Tests/IntegrationTests/Tasks11To14PostgreSqlTests.cs)

## Loyalty audit and approval

The server exposes no approved loyalty balance, earn, redeem, expiry or reversal endpoint, DTO, EF entity, migration or ledger. The live adapter already omitted points and tiers. The only remaining accrual in frontend source was an uncalled local checkout helper. This pass removed that calculation and kept fixture points in test fixtures only. There are no production loyalty navigation entries. `/loyalty` and nested URLs now explain that approval is pending. Owner, Manager and Cashier route regressions verify direct access cannot expose earn or redeem actions. [Shell](frontend/GamingCafeAdmin/AdminDashboard/src/App.tsx) · [Route regression](frontend/GamingCafeAdmin/AdminDashboard/src/App.sales.test.tsx) · [Local helper](frontend/GamingCafeAdmin/AdminDashboard/src/services/sessions.ts)

The latest Jira read showed M05 To Do, assigned to Manjunath, with zero visible comments or links. A05 was In Progress, assigned to Amrutha A, with zero visible comments or links. The A05 and M05 descriptions require recorded lead scope approval. No wallet-specific M01 sign-off or written Project Lead approval was found in the reviewed reports and Jira results. Existing technical wallet support remains usable. M01 must confirm the wallet contract and reconciled evidence. The Project Lead must confirm release scope for wallet and loyalty. [M05](https://keerthanpjntech.atlassian.net/browse/GCMS-1114) · [A05](https://keerthanpjntech.atlassian.net/browse/GCMS-1118) · [External dependency checklist](GCMS_TASKS_11_TO_14_EXTERNAL_DEPENDENCY_CHECKLIST.md)

### Jira comment draft for M05 (unsent)

> Manjunath, please record the Project Lead's decision on whether prepaid wallet and loyalty are in A05 scope. If loyalty is approved, please attach the versioned API and persistence contract covering balance and paged ledger reads, eligible earning events and customer eligibility, conversion and rounding, redemption, expiry, reversal and refunds, role permissions, idempotency and concurrent requests. Please include status and error examples and identify the ledger owner. For wallet, please identify the M01 sign-off owner and link the approved provision, top-up, session debit and refund contract. The Admin currently shows an unavailable loyalty state and uses the existing persisted wallet contract.

The live Jira read succeeded. The comment was prepared for review and stays in this report.

## Verification and database safety

| Command | Result |
|---|---|
| `npm.cmd test` in `frontend/GamingCafeAdmin` | 291 passed across 31 files |
| `npm.cmd run build` in `frontend/GamingCafeAdmin` | TypeScript and Vite passed. Existing dependency annotation and chunk size warnings. |
| `dotnet build backend/GamingCafeApi -c Release` | Passed, 0 warnings and errors |
| `dotnet test Tests/BackendTests -c Release` | 223 passed |
| `dotnet test Tests/SecurityTests -c Release` with normal Windows access | 20 passed |
| `dotnet test Tests/IntegrationTests/GamingCafe.IntegrationTests.csproj -c Release --no-restore --filter 'FullyQualifiedName~PostgreSql\|FullyQualifiedName~M02FinalInvoice'` | 39 passed |
| `git diff --check` | Passed |

Integration used the guarded scratch target `gcms_pos_test_ba0731cfb75041349f4496251bd2fd8f`, applied migrations and seeds, and dropped it after the suite. Production `gamingcafe_` was untouched. Loyalty persistence tests await an approved contract.

A separate guarded browser database, `gcms_pos_test_48e153b1c6d441428bee036c504ff341`, backed the Release API on loopback and the current Vite frontend. Owner, Manager and Cashier signed in using the rendered form, opened the wallet, reloaded Customers, and received fresh HTTP 200 wallet and ledger responses. All three saw INR 137.00 and entry reference `A05-RELOAD`. Owner and Manager saw top-up controls. Cashier's direct top-up request returned 403. All three opened `/loyalty/redeem` and saw the pending state. Direct PostgreSQL readback returned 137.00 and one ledger entry. The harness dropped the database and stopped both services. The local headless Chrome process used its runner-compatible sandbox setting on loopback only. The project security configuration stayed untouched.

## Files and Git

Changed customer wallet UI and its regression test, Admin loyalty route and route tests, the live dashboard adapter, the shared member type and the local session helper. The final tracked diff contains seven files, with 65 insertions and 18 deletions. This report is the only untracked file. No backend, database schema or generated release artifacts were changed. Nothing was staged, committed, merged, rebased or pushed.
