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

```powershell
# Apply schema
psql -h localhost -U postgres -d gamingcafe -f Database/Scripts/01_schema.sql

# Apply initial seeds
psql -h localhost -U postgres -d gamingcafe -f Database/Seeds/02_seeds.sql
```
