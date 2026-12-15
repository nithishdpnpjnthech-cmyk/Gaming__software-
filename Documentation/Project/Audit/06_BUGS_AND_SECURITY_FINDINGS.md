# GCMS source audit and development work allocation

Audit date: 14 December 2026. The supplied baseline is inventoried and traced to available source; some detailed behaviors remain unverified. “Needs verification” is not a failure or a claim of completion. Automated and physical acceptance are separate. No application changes were made.

## F-01 — P0: time granted before successful payment

`Backend/Services/CustomerSessionService.cs:293` approves the extension before `:322` debits the wallet; on failure `:334–337` reports that extra time was added and asks the customer to pay at the counter. This is a confirmed code-path financial consistency gap, not a claim of observed production loss. Reproduce using a forced debit failure in an isolated database. Design an atomic or recoverable authorization/settlement protocol, reconcile existing unpaid invoices and test concurrent retries and restarts.

## F-02 — P1: kitchen state gap

`Backend/Models/FoodEntities.cs:49` defines NEW, PREPARING, READY, DELIVERED and CANCELLED; there is no separate ACCEPTED state required by the baseline. Confirm operational semantics and add a distinct state only if required, with migrations and transition tests.

## F-03 — P0 release gate: unsigned candidate

RC9 Setup Authenticode is NotSigned and the release status reports 33 unsigned/invalid artifacts. Commercial deployment requires signed, verified artifacts. This is a packaging finding, not a claim that the live system was compromised.

## Risk requiring investigation

`Backend/Services/SessionActivationReconciler.cs:162` selects an unlock by device, actor and time window; assess whether a distinct activation can correlate to the wrong command under overlapping or delayed operations. No exploit or failure has been confirmed. Certificate callbacks include strict diagnostic validation and a pairing retrieval path; a comprehensive TLS bypass audit was not completed.

## F-04 — P0: wallet reporting is hard-coded to zero

`Backend/Services/ReportingAndAnalyticsService.cs:128`, `:136`, `:145`, and `:240` provide zero for wallet top-ups, cash-wallet inflow, method wallet top-ups and customer wallet liability. `Backend/Controllers/WalletController.cs:49` provides top-ups and `ReportsController.cs:61–81` exposes the analytics/CSV, so a nonzero recharge can be omitted from reported cash and liability. Create a known ledger with cash recharge, wallet spend and refund in an isolated database; reconcile cash movement, liability, sales and expense separately and avoid double counting recharge as sales. `Backend/Tests/BackendTests/GamingCafe.Api.Tests.csproj` excludes Phase3BusinessOpsTests.cs by default; do not assume that excluded tests cover the current reporting path.

## F-05 — P1: registration account enumeration

`Backend/Services/CustomerAuthService.cs:104–107` distinguishes username-taken from mobile-registered before OTP proof. `Backend/Controllers/CustomerPortalController.cs:15–16, 41` limits the surface to a device token and applies request throttling, but a person using an approved station can still learn account existence. Assess the privacy tradeoff; use equivalent responses or ownership proof and test repeated requests, timing, usability and recovery without weakening duplicate prevention.

## Test stability

Frontend full suite had one navigation failure but the same test passed individually. The Backend startup and two Security failures involved unavailable developer certificate, DPAPI or certificate storage. These outcomes need a correctly provisioned disposable test environment; they are not sufficient evidence of application regressions.
