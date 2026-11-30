# 06 — Admin Frontend Audit (`frontend/gamingcafe-admin`)

**Audit Date**: 2026-11-30  
**Stack**: React 18.3.1, TypeScript 5.7.2, Vite 6.0.1, Tailwind CSS 3.4.16, Axios 1.7.9, `@microsoft/signalr` 8.0.7.

---

## 1. Route & Page Inventory

| Route | Component | Protected | Status | API Calls | Critical Issues |
| :--- | :--- | :---: | :---: | :--- | :--- |
| `/login` | `LoginPage.tsx` | No | `DEFECTIVE` | `POST /api/auth/login` | **Pre-fills `admin` / `Admin@12345`** in state and displays default credentials on screen. |
| `/` | `DashboardPage.tsx` | Yes | `IMPLEMENTED` | `GET /api/dashboard` | Functional; listens to 4 SignalR events + 5s polling. |
| `/sessions` | `SessionsPage.tsx` | Yes | `DEFECTIVE` | `GET /devices`, `/sessions/active`, `/sessions/packages`, `/sessions/extension-requests/pending`, `POST /sessions/...` | **Broken**: Checks `!device.isOnline` from `/api/devices`, which does not return `isOnline` -> **Start Session button is always disabled**. Hardcodes ₹60/hr preview; lacks Cancel/Refund UI; no SignalR listener (4s polling only). |
| `/devices` | `DevicesPage.tsx` | Yes | `IMPLEMENTED` | `GET /api/devices`, `POST /api/devices/commands/dispatch`, `POST /api/devices/approvals/{id}/revoke` | Computes `isOnline` locally from `lastSeenAt`. Command dispatch succeeds in DB but Agent never receives it. |
| `/approvals` | `PendingApprovalsPage.tsx` | Yes | `IMPLEMENTED` | `GET /api/devices/approvals/pending`, `POST .../approve\|reject` | Functional 5s polling queue. |
| `/commands` | `CommandsPage.tsx` | Yes | `IMPLEMENTED` | `GET /api/devices?status=APPROVED`, `GET /api/devices/commands/{id}`, `POST .../dispatch` | Functional UI, though backend does not push dispatched commands over SignalR. |
| `/users` | `UsersPage.tsx` | Yes | `IMPLEMENTED` | `GET/POST /api/users`, `PUT /api/users/{id}/status` | Functional; no error banner on failed status toggle. |
| `/roles` | `RolesPage.tsx` | Yes | `IMPLEMENTED` | `GET /api/roles` | Read-only display of roles and permissions. |
| `/audit-logs` | `AuditLogsPage.tsx` | Yes | `IMPLEMENTED` | `GET /api/devices/logs/audit` | Read-only table (limit 100, no pagination/filtering). |
| `/security-policies` | `SecurityPoliciesPage.tsx` | Yes | `PLACEHOLDER` | `GET /api/devices`, `GET /logs/security` (**404!**) | **100% fake placeholder**: Hardcoded "Enforced / HID Only / Protected" badges; `handleApplyPolicy` makes **no API calls**; broken `/logs/security` URL. |
| `/security-events` | `SecurityEventsPage.tsx` | Yes | `IMPLEMENTED` | `GET /api/devices/logs/security` | Functional read-only feed. |
| `/settings` | `SettingsPage.tsx` | Yes | `IMPLEMENTED` | `GET /api/settings`, `PUT /api/settings/{key}` | Edits `cafe_name`, `heartbeat_interval_seconds`, `heartbeat_timeout_seconds`. |

---

## 2. Missing Pages & Features (Against Master Scope v1.1)
1. **Pricing & Package Management Page** (Create/edit/deactivate `session_rates` and `session_packages`).
2. **Customers Page** (Register/search/view customer profiles).
3. **Invoices, Payments & Refunds Page** (View `session_invoices`, `session_payments`, print receipts, process refunds).
4. **Reports & Revenue Analytics Page** (Daily/monthly revenue, station utilization, GST tax summary).
5. **Session History Page** (`SessionsPage.tsx` only fetches `/sessions/active`; completed/cancelled sessions cannot be viewed).

---

## 3. Architecture, UX & Security Defects
- **Hardcoded API URL (`src/services/api.ts:3`)**: `export const API_BASE = 'http://localhost:5022';` — Breaks when accessed from any non-localhost machine or over HTTPS. Should use `import.meta.env.VITE_API_BASE_URL` or relative `/api`.
- **Fake Status Indicators (`src/layouts/DashboardLayout.tsx`)**:
  - Line 92: Hardcodes `"SUPER_ADMIN"` badge even when logged in as `ADMIN` or `STAFF`.
  - Line 116: Hardcodes `"SignalR: Connected"` regardless of actual SignalR `HubConnectionState`.
- **No Role-Based Navigation Filtering**: `STAFF` users see all admin-only links (`Users`, `Roles`, `Settings`, `Audit Logs`) and hit silent `403` errors.
- **Token Storage**: JWT stored in `localStorage` (`gcms_token`).
- **Session Countdown**: `SessionsPage.tsx` relies on 4-second HTTP polling rather than a 1-second local `setInterval` tick or SignalR `ActiveSessionsUpdated`, causing timer display to jump in 4-second increments.
- **Error Handling**: `SessionsPage.tsx` uses browser `alert()` / `confirm()`; several pages (`UsersPage`, `RolesPage`, `DevicesPage`) log API errors only to `console.error` with no user-facing error state.
- **No Frontend Automated Tests**: Zero Jest/Vitest/Playwright tests exist.
