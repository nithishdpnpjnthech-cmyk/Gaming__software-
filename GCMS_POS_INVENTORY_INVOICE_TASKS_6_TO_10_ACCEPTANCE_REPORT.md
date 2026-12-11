# GCMS Tasks 6–10 acceptance report

**Date** 10 December 2026  
**Repository** `D:\demo\Gaming__software-`  
**Branch** `Dev-amr`, 14 commits ahead of `origin/Dev-amr`  
**HEAD** `ad804d4 feat: finalize customer and booking integrations`

The initial pass began with a clean working tree. The follow-up started with those changes present and kept them in the working tree for review. Food & POS quotes carts against the live catalog, records orders with safe retries, and reloads persisted orders and stock. The follow-up fixed stale catalog updates during restocking, removed a misleading shell link, and stopped showing a wallet balance before the server responds. POS invoice issuance still requires the M06 contract.

See the [consolidated Tasks 1–14 acceptance report](GCMS_FINAL_TASKS_11_TO_14_ACCEPTANCE_REPORT.md) for current status and verification evidence.

## Task status

| Task | Status | Implementation and acceptance |
| --- | --- | --- |
| 6. POS order management | SIGN-OFF PENDING | The existing Food & POS page shows product prices, availability, cart quantities, optional active customers, and order history. Checkout sends a server-quoted total and a request ID. A retry after a lost response or a same-tab reload reuses the submitted payload and returns the recorded order. Existing POS lifecycle states are `PAID` and `CANCELLED`. The payment selection records how the operator received payment. |
| 7. Inventory and stock | SIGN-OFF PENDING | Checkout, manual adjustments, and cancellation lock PostgreSQL product rows in a consistent order. Cancellation also locks the order row. Stock, order lines, stock movements, and audit records commit together. Insufficient stock returns HTTP 409 with `code`, `productId`, `requestedQuantity`, and `availableQuantity`. Food & POS refreshes the catalog, order history, and movement history after a successful write. A restock sends a stock delta and preserves current product metadata. |
| 8. POS invoice integration | BLOCKED | Existing invoice issuance requires a gaming session and its billing and payment records. Standalone POS records contain order-line price snapshots and operator-recorded payment status. The contract for linking those orders to payment records and invoices, including tax, discounts, invoice numbering, and issuance eligibility, remains pending. Existing session billing and invoice views are available from Billing & POS. |
| 9. Navigation cleanup | COMPLETE | Removed the demo group checkout and the simulated Top players loyalty leaderboard. Station selection and single-station booking remain in the Gaming Floor shell. Food & POS stays in Sales. Catalog maintenance, restock, and cancellation controls match the API's SUPER_ADMIN and ADMIN authorization. |
| 10. Server response consistency | PARTIALLY COMPLETE | POS pricing comes from the quote and persisted order responses. Existing booking availability and conflict feedback remain active. Customer wallet status and balance render after a matching server response. POS tax and discount breakdowns, membership plans, and loyalty balances depend on approved contracts. |

## APIs, storage, and authorization

| Route | Change | Access |
| --- | --- | --- |
| `POST /api/pos/orders/quote` | New read-only quote for a cart. Validates products, available stock, quantities, and server prices. Returns line snapshots and the total. | SUPER_ADMIN, ADMIN, STAFF |
| `POST /api/pos/orders` | Reused with optional `requestId` and `expectedTotal`. The app always sends both. The existing order primary key stores the request ID, and replay verifies the operator, customer, session, cart, payment method, and quoted total. Older API callers can still submit without a request ID. | SUPER_ADMIN, ADMIN, STAFF |
| `GET /api/pos/categories`, `/products`, `/orders`, `/stock-movements` | Reused for catalog, order history, and stock movements. | SUPER_ADMIN, ADMIN, STAFF |
| `POST /api/pos/categories`, `POST /api/pos/products`, `PUT /api/pos/products/{id}`, `POST /api/pos/orders/{id}/cancel` | Reused for authorized catalog maintenance, inventory adjustments, and order reversals. The existing product update accepts a delta-only stock adjustment. Full catalog updates still accept name, price, and availability together. | SUPER_ADMIN, ADMIN |
| `GET /api/bookings/availability` and existing booking and wallet endpoints | Existing integrations continue to provide availability, conflicts, and persisted wallet balances. | Existing endpoint-specific role rules |

The POS continues to use `pos_categories`, `pos_products`, `pos_orders`, `pos_order_items`, `pos_stock_movements`, and the existing audit log. No entity, table, or migration changes were required. The invoice controller, invoice rules, and previous booking and wallet implementations were left intact.

## Navigation audit

| Surface | Outcome |
| --- | --- |
| Floor group checkout | Removed the local-only form and multi-select affordance. Floor station booking opens the existing `/bookings` route with a station preselection. The retired form had no standalone route. |
| Public `/display` | Removed Top players, which used placeholder loyalty points. Existing live sessions and tournament cards remain. |
| Membership and loyalty | The existing `/members` compatibility path opens server-backed Customers. There is no membership-plan or loyalty route, sidebar entry, or points display in these workflows. |
| `/design-system` | Existing development-only route and navigation remain gated to Owner and Manager. Production includes neither a route nor a menu entry. |
| Sales and approved operations | `/food`, `/billing`, `/bookings`, `/customers`, and the existing staff-role route guards remain available through the shared shell. |
| Backend operations header link | Removed a link that redirected to the same shell's overview. Existing bookmarked `operations.html#/…` redirects remain available. |

## Changed files

| Area | Files |
| --- | --- |
| Backend | `backend/GamingCafeApi/Controllers/BusinessModulesController.cs`, `backend/GamingCafeApi/Services/FinanceAndOperationsServices.cs` |
| Food & POS | `AdminDashboard/src/features/food/pages/Food.tsx`, `AdminDashboard/src/services/modulesApi.ts` |
| Navigation and display | `AdminDashboard/src/App.tsx`, `AdminDashboard/src/features/operations/Display.tsx`, `AdminDashboard/src/features/floor/pages/Floor.tsx`, `AdminDashboard/src/features/floor/components/ArenaDetails.tsx`, new `floorStatus.ts` beside `ArenaDetails.tsx`, removed `GroupBooking.tsx` in that same directory |
| Customer wallet | `src/pages/customerPage.tsx` |
| Frontend tests | `AdminDashboard/src/App.sales.test.tsx`, `AdminDashboard/src/features/__tests__/BusinessModules.test.tsx`, `AdminDashboard/src/features/floor/pages/Floor.test.tsx`, `src/pages/__tests__/CustomerAndStaff.test.tsx` |
| Backend and security tests | `Tests/BackendTests/BusinessModulesTests.cs`, `Tests/SecurityTests/K04AuthorizationMatrixTests.cs` |
| PostgreSQL tests | `Tests/IntegrationTests/Tasks11To14PostgreSqlTests.cs` |

Frontend paths in the table are relative to `frontend/GamingCafeAdmin`.

## External approvals

- M06 and A05 call for a recorded scope decision and coordination on product, stock, cancellation, and invoice/payment rules. The follow-up checked Jira ticket descriptions, comments, and issue links, and searched Jira and Confluence for the approved contract. M06 and A05 show To Do, zero visible comments, and zero linked issues. No approved standalone POS invoice contract was available in those sources or the repository. The missing decisions include how to link orders to valid payment records, when to issue or void an invoice, how to number and deduplicate invoices, and how to apply and present tax and discounts. Existing invoice finalization is scoped to `/api/billing/sessions/{sessionId}/final-invoice`. [M06](https://keerthanpjntech.atlassian.net/browse/GCMS-1115) · [A05](https://keerthanpjntech.atlassian.net/browse/GCMS-1118) · [GCMS-1065](https://keerthanpjntech.atlassian.net/browse/GCMS-1065)
- M05 still requires the membership and loyalty rules and API contract. Formal M01 wallet sign-off remains pending. Existing booking and wallet contracts are documented in the previous acceptance report. [M05](https://keerthanpjntech.atlassian.net/browse/GCMS-1114) · [Tasks 1–5 acceptance report](GCMS_MEMBERSHIP_WALLET_LOYALTY_BOOKING_ACCEPTANCE_REPORT.md)
- J01 requires the approved pages to use one authenticated shell, consistent deep links, and shared API, query cache, and SignalR. This work stays in that shell. Owner review and an interactive deployed-browser walkthrough remain outstanding. [J01](https://keerthanpjntech.atlassian.net/browse/GCMS-1086)

## Verification and commands

| Command | Outcome |
| --- | --- |
| `git rev-parse --show-toplevel`, `git status -sb`, `git log -1 --oneline` | Confirmed `D:/demo/Gaming__software-`, `Dev-amr`, HEAD `ad804d4`, and the existing uncommitted changes at the start of the follow-up. |
| `npx.cmd vitest run` | 277 passed across 31 files. New evidence covers role-aware sidebar links, direct POS routes, compatibility redirects, the public display, stock-only restocking, and wallet error display. Existing cart, retry, stock, and booking tests passed. |
| `npm.cmd run build` | Passed TypeScript and Vite production builds. Vite reported dependency annotation and bundle-size warnings. |
| `dotnet build backend/GamingCafeApi/GamingCafe.Api.csproj -c Release --no-restore` | Passed with zero warnings and errors. |
| `dotnet test Tests/BackendTests/GamingCafe.Api.Tests.csproj -c Release --no-restore` | 219 passed, including the new stock-only update test. Three failures reproduce the documented Tasks 1–5 baseline. |
| `dotnet test Tests/SecurityTests/GamingCafe.SecurityTests.csproj -c Release --no-restore` | All 20 passed with Windows certificate-store access. The authorization matrix now checks POS quote, order history, order creation, product management, and cancellation. |
| `dotnet ef database update --project backend/GamingCafeApi --configuration Release --no-build` | Migrated the verified scratch database. |
| `dotnet test Tests/IntegrationTests/GamingCafe.IntegrationTests.csproj -c Release --no-restore --filter 'FullyQualifiedName~PostgreSql\|FullyQualifiedName~M02FinalInvoice'` | Integration build passed. All 38 selected tests passed, including POS, booking, wallet, and existing session invoice coverage. |
| `git diff --check` | Passed. |

PostgreSQL setup and cleanup were executed through `D:/demo/gcms-tasks6-10-test.ps1` as an inline PowerShell script block. It ran PostgreSQL 16's `createdb.exe -w -h 127.0.0.1 -p 5432 -U postgres -T template0 $target`, verified the result of `SELECT current_database()`, and set the project's isolated-target variables before migrations. The seed command was `psql.exe -X -w -h 127.0.0.1 -p 5432 -U postgres -d $target -v ON_ERROR_STOP=1 -f Database/Seeds/02_seeds.sql`. The script dropped the scratch database with `dropdb.exe -w -h 127.0.0.1 -p 5432 -U postgres --force $target`. The follow-up target was `gcms_pos_test_1d4d91ff6e344d23b8a39111bb9e53de`. The production `gamingcafe_` database was untouched.

The PostgreSQL HTTP test reconciled a 25.00 server quote with the stored order total and line total after starting a second API host. It verified that invalid payment methods, missing customers, and stale totals are rejected. A multi-item request that exceeded stock left the other product's inventory intact. Concurrent purchases and same-ID retries produced one order and one sale movement for two units. The test rejected conflicting reuse of that ID, verified one reversal under simultaneous cancellations, and checked the final quantity when a sale and a restock ran concurrently. Anonymous order submission returned 401, STAFF catalog maintenance and cancellation returned 403, and ADMIN could restock and reverse an order.

The three backend baseline failures concern terminal device acknowledgements and maximum session quote duration. Their names are `JwtAndAuthTests.AcknowledgeCommand_EnforcesWakeScheduledAndDistinctFailureRejectedUnsupportedRules`, `SessionPricingAndLifecycleTests.RemoteCommandsAndAcknowledgements_DoNotAlterActiveOrPausedSessionTimers`, and `SessionPricingAndLifecycleTests.PricingEngine_SelectsRequestedRateAndIncludesSignedQuoteMetadata`. The assertions and production rules for those areas were preserved. [Tasks 1–5 test baseline](GCMS_MEMBERSHIP_WALLET_LOYALTY_BOOKING_ACCEPTANCE_REPORT.md#7-test-results)

POS invoice persistence, duplicate issuance, financial reconciliation, and print or download acceptance remain blocked on the standalone invoice contract. The existing session invoice tests cover the session workflow.

## Tasks 6 and 7 sign-off evidence

| Review item | Evidence |
| --- | --- |
| Customer and pricing | STAFF selected an active customer. The API persisted the customer ID. A second API host returned the customer's name and the 25.00 line total from PostgreSQL. |
| Retry and authorization | Parallel same-ID submissions resolved to one persisted order. An ADMIN attempting to reuse the STAFF order ID received 409. Anonymous checkout received 401 and STAFF restock and cancellation received 403. |
| Inventory reconciliation | Two available units were sold once. A failed multi-item order left the other product unchanged. Parallel cancellation restored the original two units once. A two-unit sale racing a three-unit restock yielded three units while keeping the catalog name, price, and availability. |
| Frontend acceptance | Checkout, price refresh, lost-response recovery, stock conflicts, role controls, sidebar and deep links passed automated tests. A deployed browser walkthrough and formal lead approval remain pending. |
