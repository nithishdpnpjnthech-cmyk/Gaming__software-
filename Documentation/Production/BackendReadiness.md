# Backend readiness

Development listens at `http://localhost:5268`; production binds the configured HTTPS endpoint. The existing controller routes for approvals, device enrollment and authentication, sessions, customers, settings, users, and security records remain. `GET /api/dashboard/session-payments` adds a staff-authorized recent INR session payment read containing only timestamp and signed amount. It excludes pending and failed payments. Session and payment mutations were unchanged.

Build and test using `dotnet build GamingCafe.slnx` and `dotnet test GamingCafe.slnx`, with the test shell pointed to an isolated PostgreSQL instance and a test JWT signing key. The PostgreSQL suite verifies payment reporting after persisted payment and refund within a rolled-back lifecycle transaction. API authorization, transaction and concurrent retry coverage is still incomplete across the entire system.
