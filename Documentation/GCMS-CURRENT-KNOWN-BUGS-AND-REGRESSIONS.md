# GCMS current known bugs and regressions

> Continuation note: the older table below predates the existing RC1 and later source changes. RC1 exists but predates pass 2 and the installer-guard fix, so it is not a current integrated candidate. Current regression: 333 Backend unit and 492 Admin tests passed; 352 Client tests passed in the sandbox and the remaining registry test passed separately with access to its temporary current-user test key. The two certificate-store tests remain blocked in the sandbox. See `GCMS-FINAL-COMPLETION-TRACKER.md` for the latest evidence.

> RC2 update: `Release/GCMS-1.0.1-rc2-20261211-130108` is an unsigned internal candidate built from the current source; 942 checksums were independently checked. It is not production accepted. An earlier RC2 directory ending `125950` is an incomplete failed attempt and must not be distributed. The successful package embeds .NET runtime 10.0.15; update the build host and rebuild for the patched runtime before production use. Current PostgreSQL integration and the physical checklist are still pending.

> PostgreSQL update: the current full isolated suite passed 216 of 216 with no skips after correcting an alert test's single-batch assumption. All 24 migrations were applied on the scratch instance; operational databases were not targeted. The scratch server was stopped. Physical acceptance remains pending.

Rechecked: 11 December 2026 (Asia/Kolkata). This is a current verification note, not a production-readiness declaration.

| ID | Status | Evidence | Required next action |
| --- | --- | --- | --- |
| AF01 | Automated verification complete; physical proof pending | Fail-closed enforcement, independent ledger, recovery reporting and policy gate pass the current Client/PowerShell tests. | Execute QA06, QA28–QA30 and QA39 on an authorized disposable Windows PC/VM. |
| AF02 | Agent contract automated verification complete; isolated DB proof pending | Durable snapshot/order logic compiles and the ordering contract tests pass. No isolated PostgreSQL target is configured for current integration execution. | Provision a disposable PostgreSQL target and run K02 ordering/transfer/recovery tests. |
| AF03 | Blocked | `Release/` contains no generated current candidate. The manifest/preflight scripts pass, but no release is generated before all required core runtime checks. | Complete the isolated DB/security gates, determine signing availability, then invoke the existing versioned build pipeline. |
| AF04 | Blocked | Security suite: 19 passed; two TLS/certificate-store tests cannot install/use required certificate storage in this non-elevated environment. | Run the two tests as an authorized administrator on the designated test environment. |
| AF05 | Automated verification complete | Current Admin lint has zero warnings and 292 frontend tests pass. | Browser acceptance at desktop and 393 × 852 remains required. |
| AF06 | Automated verification complete; browser proof pending | Overview now maps live `/games` and `/bookings`; optional read failures are shown as unavailable rather than a false empty list. Current frontend suite: 292 passed. | Validate Overview against authenticated isolated API records during QA43. |
| SEC-NU1900 | Blocked | .NET build cannot retrieve NuGet vulnerability metadata from `https://api.nuget.org/v3/index.json`. | Restore approved advisory-feed access and run the supported dependency audit; do not label dependency security clean beforehand. |

No physical acceptance results are recorded because no supported Client PC/VM was placed in scope.
