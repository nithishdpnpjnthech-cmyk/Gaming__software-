# Functional testing scope and overall result

December 1, 2026. **The Gaming Cafe Management System is not ready for production acceptance.** Executed evidence supports the tested API, PostgreSQL, session payment, browser smoke, and same-account IPC paths. The installed workstation and multi-device LAN workflows remain unverified, and the device authentication design requires attention.

## Scope and environment

The solution contains five .NET projects (API, Client Agent, Lock Screen, Setup, Shared) and four xUnit projects (API, Integration, Client, Security). The Vite package has two HTML entry points, the staff dashboard and operations console, and no declared frontend test script. Database bootstrap, deployment PowerShell, and both application entry points were included in the audit. Legacy paths were already relocated in this working tree.

The audit groups the scope into 29 modules: (1) authentication, (2) dashboard/navigation, (3) devices/enrollment, (4) command dispatch/logs, (5) sessions/timers, (6) billing/payments, (7) customers, (8) membership, (9) bookings, (10) food/orders, (11) inventory, (12) games, (13) tournaments, (14) staff/users/roles, (15) reporting, (16) notifications, (17) settings, (18) audit/security, (19) floor/display, (20) cash drawer, (21) expenses, (22) help/design system, (23) persistence/schema, (24) health/background services, (25) SignalR, (26) Windows Agent, (27) Lock Screen/IPC, (28) Setup/deployment, (29) shared contracts. Several are UI-only or partially backed. This module count groups related capabilities instead of counting each page or API action separately.

Windows host with .NET SDK 10.0.404 at `.dotnet/dotnet.exe`, Node 24.18.0, npm 11.16.0, installed frontend packages, Edge with Playwright Core, and PostgreSQL 16.16. Ports used were API 5022, Vite 4173 and isolated PostgreSQL 56431. API launch profiles also define 5268 and HTTPS 7071. Configured keys were `ConnectionStrings__DefaultConnection`, `Jwt__SecretKey`, `UseInMemoryDatabase=false`, `ASPNETCORE_ENVIRONMENT`, `ASPNETCORE_URLS`, and the test CORS origin. The React override is `VITE_API_BASE_URL` and defaults to 5022. The agent uses ProgramData JSON configuration and `/hubs/agent`.

## Results

| Check | PASS | FAIL | Skipped | Command or method |
| --- | ---: | ---: | ---: | --- |
| API xUnit | 21 | 0 | 0 | `.dotnet/dotnet.exe test GamingCafe.slnx --no-restore -m:1 --logger trx` |
| Client xUnit | 11 | 0 | 0 | Same run |
| Integration xUnit | 6 | 0 | 0 | Same run with the isolated PostgreSQL connection |
| Security xUnit | 12 | 0 | 0 | Same run |
| Live API assertions | 35 | 0 | 0 | Node HTTP probes and full session workflow |
| Browser smoke | 42 | 0 | 0 | Playwright Core and Edge against live API |
| Direct database and recovery assertions | 5 | 0 | 0 | PostgreSQL CLI, restart, outage |
| Compilation | 2 | 0 | 0 | `.dotnet/dotnet.exe build GamingCafe.slnx --no-restore -m:1` and `npm run build` |

There were **134 PASS and 0 FAIL** on the final assertion run (134/134, 100% across PASS and FAIL), with **8 initial failing HTTP scenarios fixed and retested** across three defects. No automated test was skipped. The Vite build emitted existing SignalR annotation and bundle-size warnings. The 52 endpoint probe rows are **PARTIAL** and excluded from that rate. The 93 newly recorded assertion/probe cases comprise 35 live assertions, 42 browser assertions, 5 database assertions, 2 build checks, and 9 grouped scope cases below (52 additional endpoint matrix rows are tracked separately). Including 50 existing automated cases, the 52 endpoint rows and the 9 grouped scope cases produces 195 tracked rows. Each grouped scope case represents multiple actions still to execute.

| Scope case | Result |
| --- | --- |
| Windows workstation service, config, device heartbeat and server restart recovery | BLOCKED |
| Cross-session Lock Screen and Session 0 authorization and display | BLOCKED |
| Elevated Setup, clean reinstall, deployment upgrade and prior-data upgrade | BLOCKED |
| Two independent LAN workstations, network fault injection and combined workflow | BLOCKED |
| Browser form writes, logout, route-specific responsiveness and failure states | NOT TESTED |
| API permutations, concurrent operations, token expiry and full constraint checks | NOT TESTED |
| Server persistence for bookings, membership programs, food/inventory, games/tournaments and browser-local operations | NOT IMPLEMENTED |
| External payment capture and payment-provider confirmation workflow | NOT IMPLEMENTED |
| EF migration runner, server logout/revocation endpoint and dedicated device deletion endpoint | NOT IMPLEMENTED |

Grouped scope totals are **4 BLOCKED, 2 NOT TESTED, 3 NOT IMPLEMENTED**, with **52 PARTIAL** endpoint probes. Some xUnit projects contain empty template tests. Their runner results are included as reported.

## End-to-end workflow status

- **PASS** for API → PostgreSQL on administrator login, registration and duplicate ID stability, device approval, pricing, paid session start, pause, resume, admin extension review, end, and saved status after backend restart.
- **PARTIAL** for browser → API → PostgreSQL → Agent. Browser routing, sign-in, and admin SignalR worked, and the API/DB lifecycle was exercised independently. Completing the same flow via a live installed client is blocked.
- **PARTIAL** for Agent → Lock Screen. Same-account IPC exchange and reconnect replay ran through existing tests. Session 0, actual display and user-account authorization require the disposable hosts.
- **PARTIAL** for billing. Cash-denominated records were written only to the lab database, with direct SQL confirmation of the initial payment and extension. External capture, broader retry safety and reconciliation were outside the executed coverage.

## Detailed reports

- [API matrix and regression results](Functional-API-Matrix.md)
- [Frontend route probes](Functional-Frontend.md)
- [Database and restart evidence](Functional-Database.md)
- [Agent, Lock Screen, Setup, SignalR, and manual acceptance steps](Functional-Windows-Client.md)
- [Reproduced defects and outstanding security risk](Functional-Defects.md)

Run-local commands, HTTP/route JSON evidence, and TRX files are under `.local/functional-20261201`. The test database and service logs are also local to that directory. Credentials, tokens and signing keys are omitted from these reports.
