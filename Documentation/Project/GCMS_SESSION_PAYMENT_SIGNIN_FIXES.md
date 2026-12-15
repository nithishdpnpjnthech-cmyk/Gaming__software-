# GCMS bug fixes: customer sessions, wallet payments and sign-in

Date: 14 December 2026

## 1. Summary

A review of the customer self-service features (signing in on a gaming PC, buying time from the wallet, extending a session) found bugs that could lose money, give away playing time, block paying customers, or let someone guess passwords and codes past the limits.

| | |
|---|---|
| Where the fixes are | In the source tree, **not committed** |
| Release packages | RC11. RC8 and RC9 have the bugs described here; RC10 was never built |
| Database | No new migration and no schema change from these fixes |
| Automated tests | All suites pass on the final code (section 6) |
| Physical two-PC test | Not done |

| # | Problem | Effect |
|---|---|---|
| 1 | A failed or interrupted payment could leave a session running unpaid | Free playing time |
| 2 | The refund record was written after the charge | A customer could pay, stay locked out and never be refunded |
| 3 | An extension could add time without charging | Free playing time, and staff were not told |
| 4 | Gaming PCs shared the strict sign-in request limit | Screens and menu photos failed with "too many requests" |
| 5 | Sign-in limits failed when requests arrived together | Password and code guessing past the limit, extra SMS cost |
| 6 | Recovery could reveal which usernames exist | Account discovery |
| 7 | A typing slip in the new password used up the recovery code | The customer had to start again |
| 8 | A date without a time zone was mishandled | Server error on a date filter, or a time shifted by 5 h 30 min |

## 2. How the flows work

**Signing in.** The customer registers or signs in on the gaming PC with a password, then an SMS code. Recovery sends a code and then takes a new password.

**Buying time.**
1. The server starts the session and creates the invoice.
2. It writes a recovery record (`session_activations`, status `PENDING_UNLOCK`).
3. It takes the money from the wallet.
4. It tells the PC to unlock.
5. A background job (the reconciler, every 5 seconds) finishes the record: `ACTIVE` when the PC confirms the unlock, or a refund and cancellation if it does not.

**Extending.** The request is recorded, checked against the next reservation, applied to the session timer and invoiced, then paid from the wallet.

Because the state is in the database, a server restart resumes unfinished work.

## 3. Payment and session fixes

### 3.1 Unpaid sessions

**Cause.** A database conflict reported at the moment of saving was not retried. Cancellation also followed the customer PC's request, so a dropped connection or a server stop could halt the sale between "session running" and "paid".

**Fix.**
- Conflicts are retried up to 3 times, including those raised on save.
- Once the sale begins, a dropped request no longer stops it.
- If the payment fails, the server checks the wallet ledger. With no payment recorded, the session is cancelled and the customer is told nothing was charged.
- The reconciler cancels self-service sessions that have neither a payment nor a recovery record.
- A session without a payment is never marked `ACTIVE`.
- Staff are notified when the reconciler cancels an unpaid session.

### 3.2 Refund protection

**Cause.** The recovery record was written after the wallet was charged. A stop between the two left a payment that nothing would refund.

**Fix.** The record is written before any money moves.

### 3.3 Unpaid extensions

**Cause.** Time was added first and charged second. A failure in between left the time in place with nobody informed.

**Fix.**
- A failed payment is reported to staff once, and the customer is told to pay at the counter.
- The reconciler completes payments that never ran (between 2 minutes and 24 hours old), using the original request key so it cannot charge twice.
- If that charge cannot be made, staff are told and it is not retried.

### 3.4 Request limits for gaming PCs

**Cause.** All customer screens used the sign-in limit of 30 requests a minute per network address. The unlock screen checks every 2 seconds and each menu photo is a request.

**Fix.** Gaming PCs now have their own limit of 600 a minute, counted per station. Registration, sign-in, code resend and recovery keep the 30 a minute limit.

## 4. Sign-in fixes

| Limit | Intended | Reproduced before the fix |
|---|---|---|
| Wrong codes per verification | 5 | 11 accepted |
| Codes per mobile number per hour | 5 | 13 sent |
| Resends within the 30-second wait | 1 message | 8 messages |
| Lockout after 5 wrong passwords | Account locks | Never locked |

**Cause.** Each limit read a count, checked it, and wrote it back later. Requests arriving together all read the old value.

**Fix.**
- Password and code attempts are counted before they are checked, in a single database step.
- Only one of several simultaneous resends sends a message.
- The hourly limits are counted under a database lock per number and per PC.
- If all password attempts are used but the lockout was never recorded, the next attempt starts it, so an account cannot stay blocked forever.

**Account discovery.** Every username that did not exist shared one placeholder number, and so one hourly limit. After five junk requests, unknown names were refused while real ones still received a code. Each unknown name now has its own limit.

**Recovery code.** The code was consumed before the new password was checked. A mismatched or weak password is now rejected first. The rule "password must differ from username" is checked after the code is proven and before it is consumed.

## 4a. Dates without a time zone

**Found by** a new test that calls every server endpoint (212 of them), as an administrator and as a gaming PC, and fails on any server error.

**Cause.** The database stores UTC and refuses a time with no zone. Filtering bookings or expenses by `2026-01-01` crashed. In a request body the same value was instead read as the server's local time.

**Fix.** Every incoming time is read as UTC, in one place (`Backend/Middleware/UtcDateInput.cs`). A time with an offset is converted. The Admin dashboard always sent a zone, so its records are unaffected.

**Also checked.** All 94 dashboard calls that could be read automatically were compared with the server's routes. The only one with no route is the membership summary, which belongs to the unbuilt membership feature and fails silently.

## 4b. The package stopped a new server from starting

The server project published `appsettings.LanTls.json`, the LAN certificate approval of the PC that built the release (its host name, address and certificate thumbprint; no password or key). A server installed with `Install-Server.ps1` has HTTPS settings of the other kind, and the server refuses to run with both. Found by starting the packaged server, which no earlier check did. The file is now excluded from publishing and `Assert-ReleaseContent` rejects it. RC2 to RC9 carry it.

## 5. What staff and customers will notice

- New staff notification: **Unpaid self-service session cancelled**. Nothing was charged; check the PC.
- A staff notification when extra time was given but not paid. Collect the amount at the counter.
- A customer may see "A code was just sent" if a resend is pressed twice at once.
- A correct code still works as the fifth and last attempt.

## 6. Testing

New tests were run against the old code first, to show that they detect the bug.

| Group | New tests | Against the old code |
|---|---|---|
| Sessions, payments, request limits | 10 | 8 failed for the expected reason. 2 (extension recovery) failed only because of a mistake in the test setup, since corrected |
| Sign-in limits | 5 | 4 failed. 1 guards behaviour that already worked |
| Account discovery, recovery code, stuck lockout | 3 | 3 failed. The stuck-lockout test guards a case the new design introduces |

The two extension-recovery tests have therefore not been seen failing for the right reason.

Final results on the fixed code:

| Suite | Result |
|---|---|
| Solution build | No errors, no warnings |
| Backend unit tests | 417 / 417 |
| Security tests | 29 / 29 |
| Client tests | 522 / 522 |
| Integration tests (real PostgreSQL, scratch database) | 274 / 274 |
| PowerShell script tests | 25 / 25 |
| Frontend build, lint, tests | Clean; 519 / 519 |

To rerun the integration tests, use `.local\run-isolated-integration.ps1`. It creates its own PostgreSQL cluster and never touches the live database.

## 7. Files changed

| File | Change |
|---|---|
| `Backend/Services/CustomerSessionService.cs` | Sale order, payment failure handling, unpaid extension reporting |
| `Backend/Services/SessionActivationReconciler.cs` | Unpaid, abandoned and unsettled cases |
| `Backend/Services/NotificationsAndWalletServices.cs` | Retry on save conflicts, new staff notice |
| `Backend/Services/CustomerAuthService.cs` | Sign-in limits, account discovery, recovery code |
| `Backend/Controllers/CustomerPortalController.cs` | Limits per endpoint |
| `Backend/Program.cs` | Station limit; limiter runs after the device is identified |
| `Backend/Tests/IntegrationTests/CustomerSessionPostgreSqlTests.cs` | 10 tests |
| `Backend/Tests/IntegrationTests/CustomerAuthPostgreSqlTests.cs` | 8 tests |
| `Backend/Middleware/UtcDateInput.cs` (new) | Dates read as UTC |
| `Backend/Tests/IntegrationTests/M03/ApiEndpointSweepTests.cs` (new) | Every endpoint, and the date cases (2 tests) |
| `Backend/Tests/IntegrationTests/M03/M03ConcurrencyTests.cs` | Prints server exceptions if the payment test fails again |
| `Backend/Services/FoodImageProcessor.cs`, `Client/LockScreen/MainWindow.xaml.cs`, two Client test files, `Backend/GamingCafe.Api.csproj` | Compiler warnings removed |

## 8. Still open

1. Commit the changes, when approved.
2. **One unexplained test failure.** In one full run, all 20 simultaneous cash confirmations returned a server error. It did not recur in two later full runs of the integration suite or in ten targeted rounds. The cause is not known.
3. Test on two physical PCs, including unplugging the network during a purchase.
4. **Set a strong, unique database password before going live.**
5. Release packages are unsigned; a code-signing certificate is needed.
6. For cloud hosting, revisit the sign-in limit: all PCs behind one router share it.
