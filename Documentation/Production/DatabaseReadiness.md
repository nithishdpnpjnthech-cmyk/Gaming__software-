# Database readiness

This pass adds no migration and does not perform schema or seed writes to the configured development database. Reporting reads the existing mapped payment data and keeps refund and adjustment amounts signed. The real PostgreSQL lifecycle test confirms initial payment and refund netting and rolls back its own records.

For disposable first-time initialization, apply `Scripts/Database/Scripts/01_schema.sql`, `Scripts/Database/Seeds/02_seeds.sql`, `Scripts/Database/Scripts/04_business_session_schema.sql`, and `Scripts/Database/Scripts/05_command_types_patch.sql` in order via `psql -X -v ON_ERROR_STOP=1 -d <isolated-database> -f <file>`. Production requires a reviewed backup and controlled upgrade path. See the [LAN deployment guide](LANDeploymentGuide.md) for VerifyFull and PostgreSQL binding checks.
