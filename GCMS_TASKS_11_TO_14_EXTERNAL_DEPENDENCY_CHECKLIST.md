# GCMS Tasks 11–14 external dependency and sign-off checklist

10 December 2026 · `Dev-amr` · `04f2bf4`

## Approval requests

| Responsible party | Status and evidence | Exact action required |
|---|---|---|
| Manjunath · API coordination | Pending written confirmation | Review the existing customer, wallet, booking, POS, stock and session billing contracts in Task 11. Confirm current request and response fields, role permissions, 400/401/403/404/409 behavior, idempotency and post-error re-fetch behavior. Confirm whether a standalone POS wallet debit is in scope and name the source contract if so. Record the approved contract version or return exact corrections. |
| M01 wallet owner · identity requires confirmation by Project Lead | Pending sign-off. Session wallet technical verification already exists. | Confirm the documented provision, cash top-up, session invoice debit, refund and ledger behavior. Review authorized roles, explicit unprovisioned state, replay keys, balance visibility and history paging. Record sign-off against the verified PostgreSQL and browser readback, or list deviations with example responses. |
| Project Lead · identity requires confirmation | Pending release-scope decision | Record inclusion or deferral of membership plans, subscriptions, loyalty earning/redemption and standalone POS invoices. Name the product decision owner and acceptance reviewer for each included workflow. Confirm which missing items block release. |
| M05 · Jira assignee Manjunath | To Do, zero visible comments and links on the current read | Supply separate membership and loyalty contract specifications using the checklist below. Include approval from the Project Lead and identify persistence ownership. Record approved scope and example payloads before frontend integration. |
| M06 · Jira assignee Manjunath | To Do, zero visible comments and links on the current read | Supply the approved order-to-payment-to-invoice contract using the checklist below. Record source-of-truth amounts, identifiers, retry and reversal rules, and which organization or module issues invoices. |
| J01 · Jira assignee Jagadeshwaran180 | In Progress, one earlier shell review comment and zero visible links | Review the current Customers, Floor, Session Manager, Billing and Food & POS states in the shared shell. Confirm role navigation, legacy member-to-customer routing, authenticated reload, no demo tier or points, unavailable states, and existing wallet/booking/POS flows. Record current-build sign-off with role walkthrough evidence. |

The Jira read establishes issue ownership and visible status. Sign-off requires a recorded approval. [Task 11 API inventory](GCMS_API_COORDINATION_TASK_11.md) · [M05](https://keerthanpjntech.atlassian.net/browse/GCMS-1114) · [M06](https://keerthanpjntech.atlassian.net/browse/GCMS-1115) · [J01](https://keerthanpjntech.atlassian.net/browse/GCMS-1086)

## Details required in the approved contracts

### Membership

- [ ] Define catalog and customer subscription reads, assignment, renewal and expiry behavior, and cancellation or suspension operations if in scope. Specify request/response fields, identifiers, status and effective date/time, sort and paging, and a customer's no-membership response.
- [ ] Record allowed transitions, overlapping subscription policy, eligibility, source of tier and benefits, timezone and start/end boundaries, role permissions and branch scope.
- [ ] Identify plan/subscription persistence ownership, audit requirements, retry/conflict behavior, and test cases for concurrent assignment, renewal, expiry and authenticated dashboard refresh.

### Loyalty

- [ ] Define customer balance and paged ledger reads plus earning, redemption and reversal operations if in scope. Specify balance units, transaction ID/type, timestamps, source references and the response for a customer with no ledger.
- [ ] Approve qualifying events, points calculation, rounding, redemption limits, expiry, reversal policy, authorization and balance treatment for returns or cancellations.
- [ ] Specify ledger ownership, idempotency key scope, duplicate and concurrent redemption handling, failure shapes, and which records must reconcile after reload.

### Standalone POS payments and invoices

- [ ] Identify payment creation/confirmation and reconciliation ownership, authorized methods, provider or cash references, order-to-payment links, settlement eligibility and failure/partial settlement policy.
- [ ] Specify invoice issue, read, correction and void operations, required DTO fields, number sequence and uniqueness scope, tax and discount calculation owner and rounding, and currency/total reconciliation.
- [ ] Specify retry and idempotency behavior across payments and issuance, treatment of duplicate provider references, cancellation/refund behavior, permissions, and transaction boundaries.
- [ ] Provide acceptance fixtures for duplicate submission, pending/failed payment, invoice numbering, reread after refresh, and payment/invoice integrity. Existing POS order recording and session billing use their existing contracts.

## Independent technical work

- Server-backed customer records omit both tier and loyalty points. Existing demo fixtures retain their own values. Customers display an explicit pending message for membership and loyalty.
- Customer wallet history distinguishes loading, unavailable and genuinely empty responses. A failed ledger read does not hide a valid balance. An unavailable wallet read does not offer top-up or provisioning.
- Billing distinguishes failed invoice and payment lists from successful empty data. Invoice wallet debit is disabled when wallet status is unverified or unprovisioned, while the existing cash path remains available. Session Manager reports unavailable wallet lookup separately. Food & POS discloses the pending standalone invoice and linked payment workflow while preserving order recording.
- No new endpoints, payment rules, persistence schema or approval claims were introduced. Backend and PostgreSQL evidence from the recorded sign-off runs still applies. The current pass changes frontend availability handling and tests.
- J01 release verification must use the freshly built dashboard. The backend checkout contains an older tracked `wwwroot` bundle that a standalone API launch can serve. The production packaging script builds Vite and copies its output over the packaged web root. Current source and build verification applies to that fresh output. [Release packaging](Deployment/Scripts/Build-ProductionRelease.ps1)

Verification is recorded in the final technical sign-off addendum. [Technical sign-off](GCMS_TASKS_11_TO_14_FINAL_SIGNOFF_REPORT.md) · [Persistence evidence](GCMS_PERSISTENCE_VERIFICATION_TASK_13.md)
