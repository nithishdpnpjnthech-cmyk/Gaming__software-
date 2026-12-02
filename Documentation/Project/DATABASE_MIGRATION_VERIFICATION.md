# Database migration verification

Status: **BLOCKED** — this workspace has no .NET SDK, `psql`, PostgreSQL service/container, or isolated test database.

## Safe verification procedure

1. On a controlled build/server host, install .NET 10 SDK and PostgreSQL client tools. Do not point these commands at a development database.
2. Create a new database and least-privilege application account. Configure PostgreSQL TLS and obtain the CA/root certificate.
3. From the generated `Server` directory, run:

```powershell
$connection = 'Host=<db-host>;Port=5432;Database=<new-db>;Username=<app-user>;Password=<secret>;SSL Mode=VerifyFull;Root Certificate=C:\Secure\postgres-root.crt'
.\Scripts\Apply-Migrations.ps1 -ConnectionString $connection
```

4. Start the server only after the migration command succeeds. Confirm `https://<server-san-host>:<port>/api/health/ready` returns `200` and `{"status":"Ready"}`.
5. With `psql`, verify `__EFMigrationsHistory`, `devices`, `device_status`, `device_heartbeats`, `device_connection_logs`, `device_network_interfaces`, and `notification_outbox`; inspect the required maintenance and outbox columns and indexes.
6. Run the PostgreSQL integration tests against this isolated connection only. Exercise billing/payment transactions, concurrent device status updates, backup, restore into another isolated database, and readiness before/after schema drift.

The API does not use `EnsureCreated`, does not apply migrations on startup, and must not be started with `UseInMemoryDatabase` in Production. A database connection alone is insufficient: readiness also checks provider type, pending migrations, and required schema objects.
