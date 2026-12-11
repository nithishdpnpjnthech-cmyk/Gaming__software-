# GCMS Task 12 — Module coordination

**PARTIALLY COMPLETED.** Repository and local Git refs were reviewed alongside current Jira evidence. The prior Tasks 6–10 report records the wider Jira and Confluence review. Current sign-offs remain pending.

## M05 — Membership and loyalty

Jira lists Manjunath as M05 assignee. The issue is To Do with zero visible comments and links. The server-backed customer directory and M01 wallet exist. The roadmap places membership and loyalty in future scope, and the current customer routes have no plan or point ledger. Customer and wallet queries use O/A/S JWT roles. Wallet provisioning, top-up and refund require O/A. Debit is scoped to an existing session invoice and allows O/A/S. The backend owns the customer and wallet rows and transaction history. [M05](https://keerthanpjntech.atlassian.net/browse/GCMS-1114) · [Tasks 1–5 evidence](GCMS_MEMBERSHIP_WALLET_LOYALTY_BOOKING_ACCEPTANCE_REPORT.md) · [Payloads](GCMS_API_COORDINATION_TASK_11.md)

Request Project Lead scope approval and Manjunath's DTO and migration design. Resolve assignment, expiry, cancellation, earn, redeem, reversal and authorization rules. Verify lifecycle, ledger balance, concurrent redemption, rejected writes, and fresh reads once the rules are recorded. M01 wallet sign-off remains separate. **Membership and loyalty blocked.**

## M06 — Food, POS, inventory and standalone invoice

Jira lists Manjunath as M06 assignee. The issue is To Do with zero visible comments and links. The existing POS service owns catalog, orders, price snapshots and stock movements. All three roles may quote and submit orders. Owner and Manager may maintain the catalog, restock and cancel. A retry with matching request identity reuses the persisted order. POS order payment method and status describe the recorded sale. Session payments, tax snapshots and M02 final invoices belong to session billing. The standalone POS invoice contract remains pending. [M06](https://keerthanpjntech.atlassian.net/browse/GCMS-1115) · [A05](https://keerthanpjntech.atlassian.net/browse/GCMS-1118) · [Prior coordination evidence](GCMS_POS_INVENTORY_INVOICE_TASKS_6_TO_10_ACCEPTANCE_REPORT.md)

Request the payment reference and linkage, eligible issuance and void transitions, numbering scope and uniqueness, server tax/discount basis and rounding, settlement reversal, record ownership, and retry conflict payload. Acceptance requires concurrent issuance, failed payment rollback, persisted links, confirmed tax/discount/total and reload validation. Existing commerce tests exercise quotes, idempotency, cancellation, insufficient stock and stock concurrency. **Standalone invoice and payment linkage blocked.**

## J01 — Unified admin shell

Jagadesh is documented as the J01 owner. Prior review reports shell routing, deep-link refresh and a shared SignalR connection. Those results apply to that review build. Current Customers, Bookings, Food & POS and Billing routes use the shared authentication, API client and query cache. Read and mutation payloads are listed in Task 11. J01 owns shell integration. Domain services remain responsible for persistence. Booking actions now invalidate the Session Manager cache along with booking and cafe queries. [J01 review record](A01_Pending_Device_Approval_Reproduction_Report.md#j01-and-k01-dependencies) · [J01 issue](https://keerthanpjntech.atlassian.net/browse/GCMS-1086)

Request current-build sign-off for direct navigation and refresh as Owner, Manager and Cashier, restriction of catalog and wallet mutation controls, shared API authentication, and the single live connection across route transitions. Verify booking-to-session refresh and POS stock/order reload using actual browser sessions against an isolated API. **Current-build sign-off pending.**

Owner, Manager and Cashier completed the browser walkthrough and wallet re-fetch. The [completion report](GCMS_TASKS_11_TO_14_FINAL_COMPLETION_REPORT.md) records scope, commands, results and database evidence. J01 remains In Progress with the historical review comment as its only visible comment. Current-build owner sign-off remains pending.

## Final closure verification

Current Jira reads show M05 and M06 To Do and J01 In Progress. The live Floor now omits the invented Bronze badge for server-backed customer records. No approved membership subscription, loyalty ledger, or standalone POS payment-to-invoice contract was found. M01, M05, M06, and J01 sign-offs remain pending. [Final sign-off evidence](GCMS_TASKS_11_TO_14_FINAL_SIGNOFF_REPORT.md)

## External dependency follow-up

M01 wallet sign-off and Project Lead scope approval remain pending. M05 and M06 are To Do and assigned to Manjunath. J01 is In Progress with one earlier review comment. The checklist identifies the requested evidence from each owner and calls for J01 to review the freshly packaged dashboard. [External dependency and sign-off checklist](GCMS_TASKS_11_TO_14_EXTERNAL_DEPENDENCY_CHECKLIST.md)
