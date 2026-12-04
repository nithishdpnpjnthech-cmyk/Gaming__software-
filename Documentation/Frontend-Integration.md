# Frontend integration audit
The active deployment input is frontend/GamingCafeAdmin. The solution contains the read-only API, Windows Agent, Lock Screen, Setup and shared projects with four .NET test projects. Database scripts and deployment assets are independent of the attached archive.
The archive supplies AdminDashboard source with an overview, floor, session, billing, bookings, food, members, games, staff, reports, tournaments, notifications, design system, settings and operations views. Its bundled dependencies and built output are generated files.
Import only the dashboard source and assets. Reuse the existing API and SignalR client. Keep current operational screens accessible during migration.

## Routes and API coverage

| Routes and features | Status | Integration |
| --- | --- | --- |
| /login | Connected | POST /api/auth/login. Every load then confirms the token with GET /api/auth/me and takes the shell role from the server roles (SUPER_ADMIN → Owner, ADMIN → Manager, STAFF → Cashier). |
| / and /dashboard | Partially Connected | GET /api/devices, /api/sessions and /api/customers. Prototype widgets for sales and business modules retain demo data. |
| /floor and /floor/:stationId | Partially Connected | Approved PCs, availability, and gaming sessions use existing APIs. Lock uses POST /api/devices/commands/dispatch. Floor layout, maintenance, and group booking remain local. |
| /sessions | Partially Connected | GET /api/sessions and POST /api/sessions/start, /api/sessions/{id}/pause, /resume, /extend and /end. Checkout previews use the attached presentation. Bundled checkout adjustments, wallet, and receipt generation are demo capabilities. Extension review and package selection are on /sessions/manage. |
| /members and /members/:id | Partially Connected | GET /api/customers supplies profiles. Customer mutation and history use the Customers screen at /customers. Tiers, wallets, and loyalty require backend APIs. |
| /staff, /settings, /audit | Partially Connected | The attached screens retain local demo workflows. Backend users and roles, system settings, and audit logs are at /users, /roles, /settings and /audit-logs. |
| /billing, /cash-drawer, /expenses | Not Available | The backend records gaming-session payments. The archive's standalone billing, shifts, expense and checkout workflows have no matching API. |
| /bookings, /food, /games, /tournaments, /reports, /settings/offers, /notifications | Not Available | Preserved browser-local screens. Persistent bookings, inventory, orders, catalogue, tournaments, reports, offers and notification management need matching APIs. |
| /display | Partially Connected | Attached public display route. Without a staff session it uses the attached demo data. |
| /help, /design-system | Connected | Local documentation and design reference. |
| Unknown signed-in route | Connected | Not-found view inside the attached shell. |
| /sessions/manage, /customers, /devices, /approvals, /commands, /users, /roles, /audit-logs, /security-policies, /security-events | Connected | Operational screens mounted in the Gaming Floor shell, with the same login, query cache and SignalR connection. Role limits follow the sidebar. |
| /operations.html#/… | Legacy | Redirect only. `operations.html#/approvals` opens `/approvals` in the shell; anything else opens `/`. |
| SignalR | Partially Connected | Authenticated /hubs/agent connection, reconnection, event-driven invalidation and polling fallback. Existing device, heartbeat, command and extension events trigger refreshes. |

## Layout and cleanup

The Vite package at `frontend/GamingCafeAdmin` builds the AdminDashboard (Gaming Floor shell) as the single staff entry. The operational screens in `src/pages` are mounted inside it; `operations.html` is only a redirect for old links. The shared UI library supplies the original styling and assets. Install frontend dependencies at this package root. The archive also contains independent browser Client and Kiosk demo applications. They are distinct from the existing Windows Agent and Lock Screen and are not included in this admin rollout. No database scripts, API source, Windows source, or test source were changed as part of this integration.

The archive's compiled assets, dependency trees and unrelated projects were excluded from the import. Existing screen source remains necessary for operational capabilities still missing in the attached UI. Generated directories in the workspace were retained pending ownership and runtime checks. The npm installation reported three dependency advisories. Review the lockfile and advisories before a public production release.

## Running and deploying

Use the dedicated database and server commands in Repository-Recovery-Verification.md. Set `VITE_API_BASE_URL` in `frontend/GamingCafeAdmin/.env.local` for the actual API origin. Run `npm ci`, then `npm run dev` or `npm run build` from that directory. Serve the contents of `dist` with history fallback to `index.html` for all routes; `operations.html` is a static redirect file. The existing Publish-GamingCafe.ps1 script collects this build as the Admin component.

## Verification

The .NET solution built with zero warnings and errors and all 50 existing tests passed, including 11 Windows client tests and 6 integration tests against isolated PostgreSQL.

The two empty npm lockfiles at the checkout root and under `frontend` had no package manifests or package entries. They were moved to ignored workspace storage. The active app lockfile contains both sets of frontend dependencies and is required by `npm ci`.

The browser app uses the backend's current WebSocket contract. During isolated testing, API request logs included the SignalR access-token query parameter. Apply query-string redaction or a suitable log filter in the production hosting configuration. Use the frontend build as a staging candidate while dependency advisories and the remaining API gaps are addressed.

Frontend dependency installation, TypeScript compilation, and the Vite production build passed. Chrome smoke testing against the production preview and the real API passed for the sign-in redirect, login, SignalR connection, route loads, mobile viewport floor route, not-found page, and the secondary device screen. This smoke run did not exercise write operations, physical station control, or pixel-by-pixel comparison. The production build reported existing SignalR annotation warnings and a large JavaScript bundle warning. Standalone linting was not run.
