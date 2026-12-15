# Gaming Cafe Management System - Database Documentation

## Strict 17-Table Schema
The schema strictly follows the authoritative 17-table ER diagram with zero deviations:

1. `users`: Administrative user accounts.
2. `roles`: Role definitions (`SUPER_ADMIN`, `ADMIN`, `STAFF`).
3. `permissions`: Granular capability permissions (`module:action`).
4. `user_roles`: Many-to-many user-role assignments.
5. `role_permissions`: Role permission assignments.
6. `audit_logs`: Tamper-evident administrative action logs.
7. `system_settings`: JSONB-backed dynamic system configurations.
8. `devices`: Gaming PCs with lifecycle status (`PENDING`, `APPROVED`, `REJECTED`, `REVOKED`).
9. `device_credentials`: X.509 client certificate credentials with certificate thumbprint, subject, serial, and status.
10. `device_status`: Current device state (last seen, last IP, power state).
11. `device_network_interfaces`: MAC address, IP, CIDR subnet, WoL status per NIC.
12. `device_heartbeats`: High-throughput time-series heartbeat history.
13. `device_connection_logs`: Connection lifecycle events (CONNECTED, DISCONNECTED, TIMEOUT, RECONNECTED).
14. `agent_logs`: Forwarded client agent diagnostic logs.
15. `device_commands`: Authorized remote commands (WAKE, SHUTDOWN, RESTART, SLEEP, HIBERNATE, LOCK, GET_STATUS).
16. `device_command_logs`: Command execution lifecycle tracking.
17. `security_events`: Security telemetry (authentication attempts, authorization checks, failures).

## Applying Migrations and Seeds

The current API uses the business session schema plus the branch and station
foundations. The original 17-table schema below is only the starting point.
The packaged release uses the forward-only EF Core migration bundle. Starting
the API does not run migrations, and a healthy database connection does not
prove that the expected schema is present.

The bundle preserves the original initial migration ID and then applies branch
foundation, station foundation, and the device enrollment revision in that
order. The initial migration includes the notification outbox and device kiosk
columns from script 08. Branch and station migrations recognize supported
complete installations of the same SQL scripts and record the new EF migration
IDs without repeating their backfills. They fail on incomplete stages rather
than attempting to repair them automatically.

Before updating an existing site, stop application writers, verify a backup
and restore, and rehearse the bundle on the restored copy using the deployment
role. Include sites with manually applied SQL in that rehearsal. Verify the
default branch, station indexes and triggers, the existing session-to-station
links, and the enrollment revision column before starting the new API. Keep
the migration history intact and deploy the API before serving the revised
dashboard. Do not run the separate SQL scripts again after the bundle records
their stages. Migration 09 marks pre-upgrade pending entries as revision 2;
operators must reload those entries before reviewing them.

The new stages do not implement destructive EF down migrations. Prefer
rolling back to compatible binaries while retaining the schema and history.
Keep review writes disabled if rolling back to an API that predates revision
checks.
If schema reversal is unavoidable, use the rehearsed restore or guarded
branch/station rollback procedures after reconciling intervening writes.

The [branch foundation runbook](../../Documentation/BRANCH-FOUNDATION-STAGE-1.md) and
[station foundation runbook](../../Documentation/STATIONS-STAGE-2.md) provide preflight and
rollback checks. The station migration creates the station inventory, backfills
and constrains `gaming_sessions.station_id`, and links newly approved devices
through the enrollment trigger.

```powershell
# Apply schema
psql -h localhost -U postgres -d gamingcafe -f Scripts/Database/Scripts/01_schema.sql

# Apply initial seeds
psql -h localhost -U postgres -d gamingcafe -f Scripts/Database/Seeds/02_seeds.sql
```
