# GCMS – Tasks 15–20 Final Acceptance Report (Security, Persistence, Two-Browser Verification, Regression & Builds)

- **Project:** Gaming Café Management System (GCMS)
- **Repository:** `D:\demo\Gaming__software-`
- **Branch:** `Dev-amr`
- **Latest Commit:** `92b43e7` (`feat: complete notifications reporting permissions and wallet integration`)
- **Prior Baseline Commit:** `c226887` (`feat: complete customer staff and tax settings integration`)
- **Date:** 2026-12-09
- **Working Tree State:** Uncommitted Task 15–20 security fixes, test additions, and acceptance reports preserved on `Dev-amr` (no commits, no pushes, no branch switches, production `gamingcafe_` database untouched).

---

## 1. Task-by-Task Completion Status (Tasks 15–20)

| Task | Scope | Classification | Summary of Evidence & Remaining Constraints |
| :--- | :--- | :--- | :--- |
| **Task 15** | Restricted-User Access Verification | **COMPLETE** | Audited all controllers, fixed missing `SUPER_ADMIN` self-demotion guard in `UsersController.Update`, corrected `PermissionMatrixCatalog` & `RolesPage` for `Tax Settings` / `Business Policies` (`PUT /api/settings/*` = `SUPER_ADMIN` only), added 20/20 `SecurityTests` + HTTP `401`/`403`/`409` PostgreSQL integration coverage. |
| **Task 16** | Customer and Settings Persistence After Refresh | **COMPLETE** | Verified end-to-end against live backend + PostgreSQL 16 (`gcms_browser_uat` & scratch integration DB) across fresh HTTP GET reloads and direct `psql.exe` queries on `customers`, `users`, `system_settings`, `session_rates`, `customer_wallets`, `wallet_transactions`, and `user_notifications`. Live Chrome browser reload blocked (see Task 17). |
| **Task 17** | Second-Browser Verification | **PARTIAL (Infrastructure Blocker on Chrome DevTools; Dual-Origin HTTP Verified)** | Live Chrome `browser` subagent connection failed on `list_pages` (`DevToolsActivePort` missing — Chrome remote debugging not enabled on host). As an alternative proof, launched two isolated Vite dev origins (`http://127.0.0.1:5174` for `owner_uat` `SUPER_ADMIN` and `http://localhost:5175` for `cashier_uat` `STAFF`) proxying the live backend (`http://127.0.0.1:5298`) & PostgreSQL 16 (`gcms_browser_uat`) and verified all 10 dual-session scenarios via HTTP/PostgreSQL. Manual Chrome UI walkthrough remains required. |
| **Task 18** | Full Regression Testing | **COMPLETE (With Classified Pre-Existing Baseline Failures)** | Ran Frontend Vitest (`239/239` pass), `SecurityTests` (`20/20` pass), `BackendTests` (`216/219` pass; `0` new regressions, `3` pre-existing baseline failures), and PostgreSQL `Tasks11To14PostgreSqlTests|SchemaCompatibilityTests|SessionManagerHttpTests` (`10 passed, 0 failed, 1 skipped`). |
| **Task 19** | Production Builds | **COMPLETE** | Frontend `tsc && vite build` (`2731` modules), Backend `GamingCafe.Api.csproj -c Release` (`0` warnings, `0` errors), `GamingCafe.IntegrationTests.csproj -c Release` (`0` warnings, `0` errors), and `git diff --check` all exited `0`. |
| **Task 20** | Final Acceptance Report | **COMPLETE** | Created this report (`GCMS_TASKS_15_TO_20_FINAL_ACCEPTANCE_REPORT.md`) and added the 2026-12-09 post-`92b43e7` addendum to [GCMS_TASKS_1_TO_20_COMPLETION_AUDIT.md](file:///D:/demo/Gaming__software-/GCMS_TASKS_1_TO_20_COMPLETION_AUDIT.md). External Jira (`GCMS-1103`) & M01/M02/M04 owner sign-offs remain external/pending. |

---

## 2. Task 15 – Restricted-User Access Verification & Security Fixes

### Code Defect Discovered & Fixed
1. **Self-Demotion Safeguard Gap in `UsersController.Update` ([AuthControllers.cs](file:///D:/demo/Gaming__software-/backend/GamingCafeApi/Controllers/AuthControllers.cs)):**
   - **Defect:** While last-`SUPER_ADMIN` removal and self-deactivation were blocked, a `SUPER_ADMIN` could remove their own `SUPER_ADMIN` role (`PUT /api/users/{selfId}/roles` with `["ADMIN"]`) when a second active `SUPER_ADMIN` existed.
   - **Fix:** Added `if (user.Id == CurrentActorId() && existingRoles.Any(r => !requestedRoles.Contains(r))) return Conflict(new { message = "You cannot demote or remove roles from your own account." });`.
2. **K04 Matrix Accuracy ([AuthControllers.cs](file:///D:/demo/Gaming__software-/backend/GamingCafeApi/Controllers/AuthControllers.cs) & [RolesPage.tsx](file:///D:/demo/Gaming__software-/frontend/GamingCafeAdmin/src/pages/RolesPage.tsx)):**
   - **Defect:** `PermissionMatrixCatalog` previously listed `/api/pricing/settings` and `/api/settings/policies` with `AdminAllowed = true`, whereas `SystemSettingsController.SetSetting` ([DeviceControllers.cs](file:///D:/demo/Gaming__software-/backend/GamingCafeApi/Controllers/DeviceControllers.cs)) enforces `[Authorize(Roles = "SUPER_ADMIN")]` on `PUT /api/settings/{key}` (covering both tax and global LAN/security policy keys).
   - **Fix:** Aligned `PermissionMatrixCatalog.All` and `RolesPage.tsx` fallback table to accurately show `PUT /api/settings/billing.*` & `PUT /api/settings/{key}` with `SuperAdminAllowed = true, AdminAllowed = false, StaffAllowed = false` (while `/api/pricing/*` & `/api/offers` remain `SUPER_ADMIN,ADMIN`).

### Verified Role Authorization Matrix (`401` / `403` / `409`)
- **Unauthenticated:** `401 Unauthorized` on `/api/customers`, `/api/notifications`, `/api/reports/inventory`.
- **`STAFF` (`Cashier`):** `403 Forbidden` verified over HTTP on `POST/PUT /api/customers`, `GET/POST /api/users`, `PUT /api/users/{id}/roles`, `POST /api/pricing/rates`, `PUT /api/settings/*`, `GET /api/devices/logs/audit`, `GET /api/reports/summary|branches|inventory|notifications|export/sessions.csv|export/inventory.csv`, `POST /api/customers/{id}/wallet`, `POST /api/customers/{id}/wallet/top-ups`, `POST /api/billing/invoices/{id}/cash-refunds|wallet-refunds|void`.
- **`ADMIN` (`Manager`):** `403 Forbidden` verified over HTTP on `PUT /api/settings/billing.tax_percent`, `PUT /api/settings/max_pending_devices`, `POST /api/users` creating `ADMIN`/`SUPER_ADMIN`, `PUT /api/users/{id}/roles` assigning `ADMIN`/`SUPER_ADMIN`, and `PUT /api/users/{superAdminId}/status`.
- **Notifications & Wallet Isolation:** Cross-user `POST /api/notifications/{otherUserNotifId}/read` returns `404 Not Found`; frozen (`FROZEN`) wallet rejects top-ups and debits (`409 Conflict`), guest invoices reject wallet debits (`409 Conflict`), and `DebitForInvoiceAsync` binds strictly to `invoice.Session.CustomerId`.

---

## 3. Task 16 – Customer, Staff, Settings, Notifications & Wallet Persistence Evidence

Verified both via automated PostgreSQL HTTP test `Task15And16_PostgreSql_RestrictedUserBypass_AndPersistenceAcrossRequests` ([Tasks11To14PostgreSqlTests.cs](file:///D:/demo/Gaming__software-/Tests/IntegrationTests/Tasks11To14PostgreSqlTests.cs)) and live UAT queries directly against PostgreSQL 16 (`gcms_browser_uat`, dropped cleanly after verification):

- **Customer Persistence:** Created `Live UAT Player`, updated to `Live UAT Player Edited`, retrieved from a separate `STAFF` origin (`GET /api/customers?search=Live%20UAT%20Player%20Edited` -> `1` row), and confirmed row `('Live UAT Player Edited', '+91 9811122233', 'uat.player@cafe.test', t)` directly in `customers`.
- **Staff Persistence:** Created `cashier_uat2` (`STAFF`), verified via fresh `GET /api/users?search=cashier_uat2` and direct `SELECT` from `users` (`is_active = t`).
- **Settings, Pricing & Quote Persistence:** Updated `billing.tax_percent = 12` (`max_pending_devices = 30`), created `Live UAT Rate` (`hourlyRate = 200`), confirmed fresh `GET /api/settings` and `GET /api/sessions/calculate-price?pricingType=HOURLY&durationMinutes=60&rateId=...` calculated `baseAmount = 200.00`, `taxAmount = 24.00`, `totalAmount = 224.00`, and confirmed rows in `system_settings`.
- **Wallet Balance & Ledger Agreement:** Provisioned wallet for customer, topped up `350.00`, debited `224.00` against generated session invoice (`invStatus = PAID`), confirmed `customer_wallets.balance = 126.00` matches `wallet_transactions` (`TOP_UP 350.00: 0 -> 350`, `DEBIT 224.00: 350 -> 126`).
- **Notification Read State Persistence:** `owner_uat` marked 1 inbox notification read (`unreadCount` `4 -> 3`), `cashier_uat` retained `3` unread items (`UNREAD / f`), and PostgreSQL `user_notifications` reflected `READ / t` exclusively for `owner_uat`.

---

## 4. Task 17 – Second-Browser Verification Evidence & Chrome Blocker

- **Exact Infrastructure Blocker:** Invoking the Chrome DevTools `browser` subagent failed immediately on `list_pages`:
  > `Could not connect to Chrome. Check if Chrome is running and remote debugging is enabled by going to chrome://inspect/#remote-debugging.`
  > `Cause: Could not find DevToolsActivePort for chrome at C:\Users\Amrutha\AppData\Local\Google\Chrome\User Data\DevToolsActivePort`
- **Alternative Dual-Origin Live Full-Stack Verification Executed:** Started Kestrel (`http://127.0.0.1:5298` on `gcms_browser_uat`) and two separate Vite dev proxy origins (`Origin A: http://127.0.0.1:5174` logged in as `owner_uat` `SUPER_ADMIN`, `Origin B: http://localhost:5175` logged in as `cashier_uat` `STAFF`) with distinct tokens:
  - Origin A customer create/edit -> Origin B search (`Live UAT Player Edited`): **Verified via HTTP/Vite proxy**.
  - Origin A staff creation -> persistence check (`cashier_uat2`): **Verified**.
  - Origin A settings/tax update (`12%`) -> Origin B read & `PUT /api/settings/billing.tax_percent` blocked (`403`): **Verified**.
  - Origin B `/api/devices/logs/audit`, `/api/reports/inventory`, `/api/customers` POST, `/api/customers/{id}/wallet/top-ups`, `/api/reports/notifications` all returned **`403 Forbidden`**: **Verified**.
  - Origin A notification mark-read (`4 -> 3`) vs Origin B unread count unchanged (`3`) & cross-user `POST /api/notifications/{idA}/read` returning **`404 Not Found`**: **Verified**.
- **Cleanup Completed:** Both temporary Vite daemons, temporary Kestrel process, and `gcms_browser_uat` database were terminated/dropped cleanly (`DROPPED=gcms_browser_uat`).

---

## 5. Task 18 & 19 – Full Regression Tests & Production Builds (Post-Final-Edit)

### Task 19 – Production Builds & Whitespace Check
| Check | Command | Exit Code | Result |
| :--- | :--- | :---: | :--- |
| Frontend Production Build | `npm.cmd run build` (`tsc && vite build`) | `0` | **PASS** (`2731` modules, built in `5.58s`) |
| Backend API Release Build | `dotnet build D:\demo\Gaming__software-\backend\GamingCafeApi\GamingCafe.Api.csproj -c Release` | `0` | **PASS** (`0 Warning(s)`, `0 Error(s)`) |
| IntegrationTests Release Build | `dotnet build D:\demo\Gaming__software-\Tests\IntegrationTests\GamingCafe.IntegrationTests.csproj -c Release` | `0` | **PASS** (`0 Warning(s)`, `0 Error(s)`) |
| Git Diff Check | `git diff --check` | `0` | **PASS** (no whitespace or conflict markers) |

### Task 18 – Automated Regression Suites
| Suite | Command | Result & Exact Counts | Baseline vs New Classification |
| :--- | :--- | :--- | :--- |
| **Frontend Vitest** | `npm.cmd test -- --run` | **PASS (Exit 0)**: `25 / 25` files, `239 / 239` tests passed (`0` failed, `0` skipped) | All Customer, Staff, Settings/Tax, Operations, Notifications, Audit, Reports, Wallet, Billing, Sessions, RemoteCommands, and Floor specs passed. |
| **SecurityTests** | `dotnet test Tests\SecurityTests\GamingCafe.SecurityTests.csproj -c Release` | **PASS (Exit 0)**: `20 / 20` passed (`0` failed, `0` skipped) | Includes new self-demotion, privilege escalation, frozen wallet, K04 attribute matrix, notification isolation, and TLS validation suites. |
| **BackendTests** | `dotnet test Tests\BackendTests\GamingCafe.Api.Tests.csproj -c Release` | **Partial (Exit 1)**: `216` passed, `3` failed, `0` skipped (`219` total) | **Zero new regressions.** The `3` failures are pre-existing baseline failures (`JwtAndAuthTests.AcknowledgeCommand_EnforcesWakeScheduledAndDistinctFailureRejectedUnsupportedRules`, `SessionPricingAndLifecycleTests.RemoteCommandsAndAcknowledgements_DoNotAlterActiveOrPausedSessionTimers`, `SessionPricingAndLifecycleTests.PricingEngine_SelectsRequestedRateAndIncludesSignedQuoteMetadata`). |
| **PostgreSQL IntegrationTests (Focused Tasks 11–16 + Cash/Postpaid)** | `run_pg_tests.ps1 -Filter "FullyQualifiedName~Tasks11To14PostgreSqlTests\|FullyQualifiedName~SchemaCompatibilityTests\|FullyQualifiedName~SessionManagerHttpTests"` on scratch DB `gcms_tasks17_scratch_a852741e` | **PASS (Exit 0)**: `10` passed, `0` failed, `1` skipped (`11` total) | All 18 EF migrations (including `20261209140000_UserNotificationsAndCustomerWallets`) applied cleanly; all 4 tests in `Tasks11To14PostgreSqlTests` and all 6 tests in `SessionManagerHttpTests` passed; `GuardRejectsPendingAndMissingObjectsAndAcceptsMigratedSchema` skipped when `BranchFoundationFact` env flag is unset. |

---

## 6. External Dependencies & Remaining Manual Steps

- **External Approvals Pending:**
  1. Jira `GCMS-1103` formal K04 permission sign-off.
  2. External M01/M02/M04 owner sign-offs for cross-module interoperability contracts (note `pos_products` has no unit purchase cost column, so inventory valuation remains retail-only).
- **Manual Browser UAT Walkthrough (Required Once Chrome Remote Debugging or Manual Browser Is Used):**
  1. Apply migration `20261209140000_UserNotificationsAndCustomerWallets` to your staging/dev PostgreSQL DB (after taking a backup).
  2. Start the backend (`dotnet run` in `backend/GamingCafeApi`) and frontend (`npm run dev` in `frontend/GamingCafeAdmin`).
  3. Open Chrome Window A (`SUPER_ADMIN`) and Incognito Chrome Window B (`STAFF`), repeat the 10 dual-session UI workflows (create/edit customer -> reload -> verify in Window B; create staff; update tax/settings -> reload & live quote -> verify `403`/restriction in Window B; provision & top up wallet -> debit session -> verify balance/ledger -> refund; trigger notification -> mark read in Window A -> verify Window B retains its unread state and receives `404` on Window A's notification ID).

---

## 7. Files Changed in Tasks 15–20 (Uncommitted on `Dev-amr` Over `92b43e7`)

- Modified Backend: [AuthControllers.cs](file:///D:/demo/Gaming__software-/backend/GamingCafeApi/Controllers/AuthControllers.cs)
- Modified Frontend: [RolesPage.tsx](file:///D:/demo/Gaming__software-/frontend/GamingCafeAdmin/src/pages/RolesPage.tsx)
- Modified Tests: [K04AuthorizationMatrixTests.cs](file:///D:/demo/Gaming__software-/Tests/SecurityTests/K04AuthorizationMatrixTests.cs), [Tasks11To14PostgreSqlTests.cs](file:///D:/demo/Gaming__software-/Tests/IntegrationTests/Tasks11To14PostgreSqlTests.cs)
- Reports Added/Updated: [GCMS_TASKS_15_TO_20_FINAL_ACCEPTANCE_REPORT.md](file:///D:/demo/Gaming__software-/GCMS_TASKS_15_TO_20_FINAL_ACCEPTANCE_REPORT.md), [GCMS_TASKS_1_TO_20_COMPLETION_AUDIT.md](file:///D:/demo/Gaming__software-/GCMS_TASKS_1_TO_20_COMPLETION_AUDIT.md)

