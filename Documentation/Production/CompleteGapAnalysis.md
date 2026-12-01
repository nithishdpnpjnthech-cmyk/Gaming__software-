# Complete gap analysis

| Area | Classification | Evidence and gaps |
| --- | --- | --- |
| Staff sign-in, navigation and API | Implemented and verified | Browser sign-in, live connection and route smoke have run. Comprehensive form, expiry, role and responsive workflow tests remain open. |
| Operations device registry and approvals | Partially implemented | Pending approval, rejection and revocation use the real API. Inventory calculates a separate heartbeat threshold in the browser and has incomplete failure and refresh feedback. |
| Staff floor and overview | Partially implemented | Approved stations and session/customer data come from PostgreSQL through the API. Demo receipts, stock, orders and bookings feed some overview metrics. |
| Sessions and payments | Implemented but not fully tested | PostgreSQL-backed lifecycle, pricing, invoice and payment rows exist. Unique active session, pending extension and payment keys exist. Transaction and retry coverage across all mutations is incomplete. |
| Customers, users, roles, settings and diagnostics | Implemented but not fully tested | Existing controllers and screens use real PostgreSQL-backed flows. Fine-grained role and form cases remain. |
| Food, stock, bookings, memberships, games, tournaments, cash drawer and expenses | Missing | Browser-local workflows exist. Shared backend persistence and authority are missing. |
| Revenue and reports | Defective | Demo receipts and limited session history can appear as financial aggregates in the staff overview. A complete backend reporting contract is missing. |
| Enrollment and transport | Implemented and verified on loopback | TLS, WSS, approval and RSA proof with challenge expiry and replay rejection passed previous isolated tests. Installed service and multiple physical hosts remain blocked. |
| Revocation and duplicate sockets | Security issue | The hub rechecks credential state on device messages. Immediate disconnection and duplicate socket eviction are unverified. |
| Agent, IPC, installer and LAN | Blocked by external dependencies or physical hardware | Existing Windows projects, configuration, pipe and deployment scripts were inspected. Session 0, logout/login, reboot, upgrades, uninstall, CA/firewall rollout and multiple independent devices need disposable Windows hosts. |
| PostgreSQL | Implemented and verified on isolated data | Versioned SQL, constraints, bootstrap, real database tests and VerifyFull were previously exercised. Deployed role, SCRAM, upgrades and recovery require lab acceptance. |
