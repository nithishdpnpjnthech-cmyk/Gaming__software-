# GCMS A05 — Commit 1: Scope Confirmation & Membership Plans Report

**Repository:** `D:\demo\Gaming__software-`  
**Branch:** `Dev-amr`  
**HEAD Commit:** `2d3ec50` (`feat: complete GCMS integration and acceptance closure`)  
**Jira Task:** `A05` (`GCMS-1118`) — Confirm scope and handle membership, booking and POS in Admin  
**Assignee:** Amrutha A  
**Date:** 2026-12-10  
**Scope Covered:** Task 1 (Project Lead Scope Confirmation & Demo Cleanup), Task 2 (Membership Plans Integration Audit & Blockers), Task 3 (Production Admin Verification), Task 4 (Tests & Builds), Task 5 (Documentation)

---

## Executive Summary

| Item | Classification | Summary |
|---|---|---|
| **Task 1 — Confirm Project Lead Scope** | **PARTIALLY COMPLETE — EXTERNAL APPROVAL PENDING** | Audited all repository roadmap/coordination docs, source code, migrations, and recorded Jira status for `GCMS-1114` (`M05`), `GCMS-1115` (`M06`), and `GCMS-1086` (`J01`). Zero formal Project Lead sign-off or `v1.1` scope doc exists in repo/Jira; drafted exact Jira comments and blocked unapproved membership UI routes directly. |
| **Task 2 — Membership Plans Integration** | **BLOCKED — EXTERNAL APPROVAL & API CONTRACT** | Zero membership plan/subscription tables, EF entities, migrations, services, or controllers exist in backend (`Customer` entity/DTOs verified free of unapproved `MembershipPlanId` / `MembershipTier` / `LoyaltyPoints`). No fake tables/endpoints or demo plans were invented; production nav has zero membership links and direct routes `/plans`, `/membership`, `/memberships`, `/membership-plans` render explicit unavailable state for all roles. |
| **Task 3 — Production Admin Verification** | **COMPLETE** | Verified zero demo membership plans appear in live mode (`live.ts` `plans: []`, `ArenaDetails.tsx` hides tier unless present, `Overview.tsx` uses customer profile label in live mode, `CustomerPage.tsx` displays explicit unavailable message, direct membership URLs return `"Membership plans unavailable"`). |
| **Task 4 — Tests & Builds** | **COMPLETE** | Vitest `287/287` across `31` files, `tsc && vite build` passed (`2732` modules), Release `GamingCafe.Api` passed (`0` warnings/errors), `BackendTests` `223/223` passed, `SecurityTests` `20/20` passed, isolated seeded PostgreSQL integration `55/55` passed, `git diff --check` passed. |
| **Task 5 — Documentation** | **COMPLETE** | Created this report (`GCMS_A05_COMMIT_1_SCOPE_AND_MEMBERSHIP_REPORT.md`). |

---

## 1. Scope Decision Per Module

| # | Module | Classification | Rationale & Evidence |
|---|---|---|---|
| 1 | **Membership plans and subscriptions** | **BLOCKED** (and **PENDING APPROVAL**) | Placed in `Future Phase (v1.2)` in [10-Future-Feature-Roadmap.md](Documentation/ProductionReadiness/10-Future-Feature-Roadmap.md); `Blocker B-1` in [DEV-MAN-03_Requirement_Gap_Analysis.md](Documentation/Audit/DEV-MAN/DEV-MAN-03_Requirement_Gap_Analysis.md); `M05` (`GCMS-1114`, Manjunath) To Do with zero visible comments/links per [GCMS_TASKS_11_TO_14_FINAL_SIGNOFF_REPORT.md](GCMS_TASKS_11_TO_14_FINAL_SIGNOFF_REPORT.md). Zero backend schema/API exists. |
| 2 | **Wallet** | **PENDING APPROVAL** (Technically Complete) | GCMS-native prepaid wallet implemented and verified in `customer_wallets` / `wallet_transactions` ([20261209140000_UserNotificationsAndCustomerWallets.cs](backend/GamingCafeApi/Data/Migrations/20261209140000_UserNotificationsAndCustomerWallets.cs), `WalletController.cs`, `CustomerWalletService`). Listed under `v1.2` in roadmap; awaiting formal Project Lead scope confirmation and **M01** owner sign-off ([GCMS_TASKS_11_TO_14_EXTERNAL_DEPENDENCY_CHECKLIST.md](GCMS_TASKS_11_TO_14_EXTERNAL_DEPENDENCY_CHECKLIST.md)). |
| 3 | **Loyalty points and rewards** | **BLOCKED** | Listed in `Future Phase (v1.2)` in roadmap; `M05` (`GCMS-1114`) To Do with zero comments/links; zero earning/redemption/expiry ledger entities or APIs exist in backend/DB. |
| 4 | **Booking** | **PENDING APPROVAL** *(Technically Complete on `station_bookings`)* | Originally tagged `Future Phase (v1.3)` in roadmap; implemented and PostgreSQL-verified at commit `ad804d4` (`BookingService`, `BusinessModulesController.cs`, `Bookings.tsx`). Manjunath API confirmation and J01 current-build walkthrough sign-off remain open per [GCMS_API_COORDINATION_TASK_11.md](GCMS_API_COORDINATION_TASK_11.md) and [GCMS_MODULE_COORDINATION_TASK_12.md](GCMS_MODULE_COORDINATION_TASK_12.md). |
| 5 | **Food and beverage POS** | **PENDING APPROVAL** *(Technically Complete on `pos_*`)* | Originally tagged `Future Phase (v1.3)` in roadmap; implemented and PostgreSQL-verified at commit `04f2bf4` (`PosService`, `pos_categories`, `pos_products`, `pos_orders`, `pos_order_items`, `pos_stock_movements`, `Food.tsx`). Manjunath contract confirmation and J01 current-build review remain open. |
| 6 | **Standalone POS payments and invoicing** | **BLOCKED** | Assigned to **M06** (`GCMS-1115`, Manjunath) — To Do with zero visible comments/links. Separate payment-to-invoice linkage, tax/discount rules, and standalone POS invoice issuance/void rules do not exist yet in backend/DB. |

---

## 2. Evidence & Source of Decisions

- **Roadmap & Gap Baseline:**
  - [10-Future-Feature-Roadmap.md](Documentation/ProductionReadiness/10-Future-Feature-Roadmap.md): Classifies Customer Membership & Loyalty and Wallet as `Future Phase (v1.2)` and F&B / Inventory / Bookings as `Future Phase (v1.3)`.
  - [DEV-MAN-03_Requirement_Gap_Analysis.md](Documentation/Audit/DEV-MAN/DEV-MAN-03_Requirement_Gap_Analysis.md): Records `Blocker B-1` (missing *"Gaming Cafe Management System Revised Full Scope v1.1"* in repo/branches).
- **Latest Coordination & Verification Reports (10 December 2026):**
  - [GCMS_API_COORDINATION_TASK_11.md](GCMS_API_COORDINATION_TASK_11.md)
  - [GCMS_MODULE_COORDINATION_TASK_12.md](GCMS_MODULE_COORDINATION_TASK_12.md)
  - [GCMS_MEMBERSHIP_WALLET_LOYALTY_BOOKING_ACCEPTANCE_REPORT.md](GCMS_MEMBERSHIP_WALLET_LOYALTY_BOOKING_ACCEPTANCE_REPORT.md)
  - [GCMS_POS_INVENTORY_INVOICE_TASKS_6_TO_10_ACCEPTANCE_REPORT.md](GCMS_POS_INVENTORY_INVOICE_TASKS_6_TO_10_ACCEPTANCE_REPORT.md)
  - [GCMS_TASKS_11_TO_14_EXTERNAL_DEPENDENCY_CHECKLIST.md](GCMS_TASKS_11_TO_14_EXTERNAL_DEPENDENCY_CHECKLIST.md)
  - [GCMS_TASKS_11_TO_14_FINAL_SIGNOFF_REPORT.md](GCMS_TASKS_11_TO_14_FINAL_SIGNOFF_REPORT.md)
- **Jira Evidence & Tool Access Check:**
  - Checked installed plugin sign-ins via `list_plugin_accounts`: no Atlassian/Jira plugin account is connected in this session, so live Jira writes cannot be executed directly here.
  - Prior recorded Jira state in [GCMS_TASKS_11_TO_14_FINAL_SIGNOFF_REPORT.md](GCMS_TASKS_11_TO_14_FINAL_SIGNOFF_REPORT.md):
    - `GCMS-1114` (**M05** — Manjunath): `To Do`, `0` visible comments, `0` links.
    - `GCMS-1115` (**M06** — Manjunath): `To Do`, `0` visible comments, `0` links.
    - `GCMS-1086` (**J01** — Jagadeshwaran180): `In Progress`, 1 historical shell review comment, `0` links.

---

## 3. Membership API Contract Audit Findings

1. **Backend Controllers & Services:** Zero controllers or services in `backend/GamingCafeApi` implement membership plans, subscriptions, renewals, expiries, or tier pricing (verified statically and by unit reflection test `MembershipPlansContract_RemainsAbsentUntilApproved` in [CustomerStaffRoleTests.cs](Tests/BackendTests/CustomerStaffRoleTests.cs)). Only unrelated internal wording `"membership"` appears in session timer/repository comments.
2. **Database & Entities:** Zero membership plan or subscription tables/migrations exist in `backend/GamingCafeApi/Data/Migrations` or `Database/Scripts`. `Customer` ([Entities.cs](backend/GamingCafeApi/Models/Entities.cs)) contains profile fields (`Id`, `CustomerCode`, `Name`, `Phone`, `Email`, `IsActive`, timestamps) with zero membership tier, plan ID, or loyalty point properties.
3. **Frontend & Types:**
   - [live.ts](frontend/GamingCafeAdmin/AdminDashboard/src/services/live.ts): `loadLiveCafe` returns `plans: []` and omits `tier` / `points` on live customer rows.
   - [cafe.ts](frontend/GamingCafeAdmin/AdminDashboard/src/services/cafe.ts): `emptyCafe()` returns `plans: []`; localStorage seed reads are removed (`gcms-cafe-v1` cleared on load, `updateCafe` throws).
   - [cafe.ts (test-fixtures)](frontend/GamingCafeAdmin/AdminDashboard/src/test-fixtures/cafe.ts): Demo `plans` array (`lines 241+`) and `tier` (`line 134`) remain isolated solely in `test-fixtures` for Vitest tests; confirmed not imported by any production bundle (`PcOnlyFloor.test.tsx`).
   - [customerPage.tsx](frontend/GamingCafeAdmin/src/pages/customerPage.tsx#L419): Explicitly states `"Membership plans and loyalty balances are unavailable pending approval of those services."`
   - Legacy route `/members` and `/members/:id` resolve to server-backed `CustomerPage` (`/customers`), preserving existing deep-link compatibility without displaying demo plans or tiers.

---

## 4. Implementation Completed & Demo Exposure Removed / Disabled

Without inventing any unapproved endpoints, DTOs, tables, or business logic:

1. **Blocked Direct Membership URLs ([App.tsx](frontend/GamingCafeAdmin/AdminDashboard/src/App.tsx#L291-L517)):**
   - Added `unavailableMembershipPaths = ["/plans", "/membership", "/memberships", "/membership-plans"]`.
   - Mounted explicit `<EmptyState title="Membership plans unavailable" detail="Membership plans and subscriptions are not approved for production yet." />` routes inside `<Routes>` so direct browser navigation to any membership-plan path never loads demo content or ambiguous UI for any role (`Owner`, `Manager`, `Cashier`).
   - Confirmed sidebar `navigation` contains no Membership plans, `/plans`, `/membership`, or `/loyalty` items.
2. **Removed Live Overview Label Reference ([Overview.tsx](frontend/GamingCafeAdmin/AdminDashboard/src/features/overview/pages/Overview.tsx#L391)):**
   - Updated the secondary metric sparkline `aria-label` in live mode from `"New members over the last seven days"` to `"New customer profiles over the last seven days"`.
3. **Added Regression Tests:**
   - Frontend [App.sales.test.tsx](frontend/GamingCafeAdmin/AdminDashboard/src/App.sales.test.tsx): Added parameterized Vitest checks across `Owner`, `Manager`, and `Cashier` confirming `/plans`, `/membership`, `/memberships`, and `/membership-plans` render `"Membership plans unavailable"` and `"Membership plans and subscriptions are not approved for production yet."` with zero fabricated tiers (`Bronze`, `Silver`, `Gold`), while preserving existing `/members/old-id -> Customers` and `/loyalty -> Page not found` tests.
   - Backend [CustomerStaffRoleTests.cs](Tests/BackendTests/CustomerStaffRoleTests.cs): Added `MembershipPlansContract_RemainsAbsentUntilApproved` asserting no membership controllers exist in `GamingCafe.Api` assembly and `Customer` entity omits unapproved membership/loyalty fields.

---

## 5. Files Changed (A05 Commit 1 Delta + Existing Preserved Worktree)

### Files Modified in A05 Commit 1 Pass
- [frontend/GamingCafeAdmin/AdminDashboard/src/App.tsx](frontend/GamingCafeAdmin/AdminDashboard/src/App.tsx)
- [frontend/GamingCafeAdmin/AdminDashboard/src/features/overview/pages/Overview.tsx](frontend/GamingCafeAdmin/AdminDashboard/src/features/overview/pages/Overview.tsx)
- [frontend/GamingCafeAdmin/AdminDashboard/src/App.sales.test.tsx](frontend/GamingCafeAdmin/AdminDashboard/src/App.sales.test.tsx)
- [Tests/BackendTests/CustomerStaffRoleTests.cs](Tests/BackendTests/CustomerStaffRoleTests.cs)
- [GCMS_A05_COMMIT_1_SCOPE_AND_MEMBERSHIP_REPORT.md](GCMS_A05_COMMIT_1_SCOPE_AND_MEMBERSHIP_REPORT.md) *(created)*

### Backend & Database Changes
- **Backend production application code:** None modified (unchanged beyond preserved prior worktree edits).
- **Database migrations / schemas:** None added or modified (`gamingcafe_` production database untouched).

### Prior Tasks 11–14 Closure State
The earlier Tasks 11–14 external dependency closure changes are committed at `2d3ec50` (`feat: complete GCMS integration and acceptance closure`). Only the A05 Commit 1 edits above remain in the current working tree.

---

## 6. Authorization, Validation & Error-Handling Behavior

- **RBAC Consistency (`Owner` / `Manager` / `Cashier`):**
  - Membership routes (`/plans`, `/membership`, `/memberships`, `/membership-plans`) are uniformly blocked for all authenticated roles (`Owner`, `Manager`, `Cashier`) with an explicit unavailable state; anonymous users redirect to `/login`.
  - `/customers` and `/members` remain accessible to authenticated roles for customer lookup, while customer write/wallet top-up mutations remain enforced by `[Authorize(Roles = "SUPER_ADMIN,ADMIN")]` on the backend (`403` for `STAFF`, `401` unauthenticated).
  - Real `CustomerPage` validation, error banners (`walletError`, `walletLedgerError`, `invoicesError`, `paymentsError`), and pending membership/loyalty notices remain intact.

---

## 7. Verification Results (Post-Edit Run)

| Command | Result | Details |
|---|---|---|
| `npm.cmd test` (`frontend/GamingCafeAdmin`) | **PASSED (`287 / 287`)** | `31` test files passed (`0` failed), including `App.sales.test.tsx` (`11/11`), `PcOnlyFloor.test.tsx` (`7/7`), `CustomerAndStaff.test.tsx`, `BillingAndSessions.test.tsx` (`82/82`), `BusinessModules.test.tsx` |
| `npm.cmd run build` (`frontend/GamingCafeAdmin`) | **PASSED** | `tsc && vite build` (`✓ 2732 modules transformed`, built in `5.76s`, `0` TypeScript errors) |
| `dotnet build backend\GamingCafeApi -c Release` | **PASSED** | `0 Warning(s), 0 Error(s)` |
| `dotnet test Tests\BackendTests -c Release` | **PASSED (`223 / 223`)** | `0` failed, `0` skipped (`222` prior + `1` new membership boundary test) |
| `dotnet test Tests\SecurityTests -c Release` | **PASSED (`20 / 20`)** | `0` failed, `0` skipped (normal Windows access) |
| Isolated Scratch PostgreSQL Integration (`GamingCafe.IntegrationTests.csproj -c Release`) | **PASSED (`55 / 55`)** | Scratch DB `gcms_a05_c1_333a5216b7154dc79187a6a7d5566763` migrated through `20261209140000_UserNotificationsAndCustomerWallets`, seeded with `Database/Seeds/02_seeds.sql`, tested (`0` failed, `0` skipped), and dropped cleanly (`SCRATCH_DROPPED=gcms_a05_c1_333a5216b7154dc79187a6a7d5566763`) |
| `git diff --check` | **PASSED** (`exit 0`) | Clean whitespace/EOF check across all modified tracked files |

- **Browser Refresh & Persistence:** Live interactive Chrome session was not launched in this pass (headless DevTools MCP browser was inactive); API/database persistence, React Query reloads, and unavailable-route rendering were verified via Vitest DOM router tests and the `55`-test PostgreSQL HTTP integration suite.

---

## 8. Remaining External Dependencies & Draft Jira Comments

### Blocked / Pending Items
1. **Project Lead Scope Sign-Off:** Formal written confirmation of included vs deferred v1.1/v1.2 scope for Membership plans, Loyalty points, Wallet, Booking, Food & POS, and Standalone POS invoicing.
2. **Manjunath / M05 (`GCMS-1114`):** Approved API & DB contract for Membership plans/subscriptions (plan catalog fields, price, duration, benefits, eligibility, lifecycle states, renewal/expiry, cancellation, RBAC, and persistence ownership).
3. **Manjunath / M06 (`GCMS-1115`):** Standalone POS payment & invoice contract (excluded from Commit 1 scope; belongs to Commit 3).
4. **M01 / J01 Sign-Offs:** M01 wallet owner sign-off (Commit 2 scope) and J01 (`GCMS-1086`) current-build shell sign-off.

### Draft Jira Comment for `GCMS-1118` (A05) / `GCMS-1114` (M05)
> **Scope Confirmation Request (A05 / M05 — 2026-12-10):**  
> Checked repo documentation (`10-Future-Feature-Roadmap.md` v1.2, `DEV-MAN-03_Requirement_Gap_Analysis.md` Blocker B-1) and backend (`GamingCafeApi`). No approved membership plan or subscription contract, schema, migration, or controller exists (`GCMS-1114` M05 remains `To Do` with zero comments/links). Production Admin (`Dev-amr` @ `04f2bf4`) keeps membership navigation removed and blocks `/plans`, `/membership`, `/memberships`, and `/membership-plans` with an unavailable state while keeping customer/wallet profiles intact.  
> **Required Action:**  
> 1. **Project Lead:** Confirm formally whether Membership plans & subscriptions are **DEFERRED** to `v1.2` or **APPROVED** for current release (and confirm status of Wallet, Booking, POS, Loyalty, Standalone POS Invoicing).  
> 2. **Manjunath (M05):** If approved, publish the M05 API/DTO/entity/migration contract (plan fields, subscription lifecycle transitions, RBAC, error shapes) on `GCMS-1114`.

---

## 9. Jira Update & Git Status

- **Jira Update Status:** **MANUAL UPDATE REQUIRED** (no Atlassian/Jira plugin or API credentials connected in this environment; exact comment prepared above).
- **Git Branch:** `Dev-amr`
- **HEAD Commit:** `2d3ec50` (`feat: complete GCMS integration and acceptance closure`)
- **Working Tree:** `4` modified tracked files (`Tests/BackendTests/CustomerStaffRoleTests.cs`, `frontend/GamingCafeAdmin/AdminDashboard/src/App.sales.test.tsx`, `frontend/GamingCafeAdmin/AdminDashboard/src/App.tsx`, `frontend/GamingCafeAdmin/AdminDashboard/src/features/overview/pages/Overview.tsx`) and `1` untracked report (`GCMS_A05_COMMIT_1_SCOPE_AND_MEMBERSHIP_REPORT.md`); **nothing staged, committed, pushed, reset, rebased, or merged**.
