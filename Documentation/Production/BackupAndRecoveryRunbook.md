# Database backup and recovery runbook

This runbook covers the PostgreSQL database of the Gaming Cafe Management System. Every step was executed in the M03 isolated backup/restore drill on 7 December 2026, against a private PostgreSQL 17.12 cluster with synthetic data. The drill report is `M03_Manjunath_Isolated_Backup_Restore_Drill_Report`.

Recovery objectives are **PENDING APPROVAL** by the project lead:

| Objective | Approved value | Drill result (10 MB synthetic database) |
|---|---|---|
| RPO | PENDING APPROVAL | 0 committed transactions lost against the last backup |
| RTO | PENDING APPROVAL | 9.9 s from restore start to API healthy (Development); 4.2 s from API start to healthy in Production mode over TLS |

## Scripts

| Script | Purpose |
|---|---|
| `Scripts/Deployment/Scripts/Backup-Database.ps1` | Takes a custom-format `pg_dump` with a UTC file name. Writes `.sha256` and `.dump.log` files, verifies the archive with `pg_restore --list`, exports roles without passwords (`.globals.sql`) and applies retention. |
| `Scripts/Deployment/Scripts/Restore-Database.ps1` | Verifies the mandatory checksum and the archive. By default it creates a **new** database and refuses an existing one. Replacing an existing database needs `-ReplaceExistingDatabase` and a typed confirmation. The restore runs in a single transaction. |
| `Scripts/Deployment/Scripts/Grant-ApplicationRole.ps1` | Creates `gcms_app` if missing (login, not superuser) and grants least privilege, including default privileges: DML on every table except `__EFMigrationsHistory` (read-only for the role), USAGE and SELECT on sequences, no DDL. It never sets a password. The SQL is `Scripts/Database/Scripts/maintenance/grant_application_role.sql`, shared with the role contract test. `Apply-Migrations.ps1 -GrantApplicationRole` runs it right after a successful migration. |
| `Scripts/Tools/Database/Invoke-IsolatedBackupRestoreDrill.ps1` | Repeatable drill: backup, restore into a new database, a 29-section source/restore reconciliation, constraint probes and application-role readiness. Run it only against an isolated test server. |

No script accepts a password argument. Supply credentials through a `pgpass.conf` file that belongs to the service account, or through `PGPASSWORD` set by the operator in their own session.

## 1. Scheduled backup

Run daily, or at the interval that the approved RPO requires, from Windows Task Scheduler as the server service account:

```powershell
powershell -NoProfile -ExecutionPolicy Bypass -File "C:\GamingCafe\Scripts\Backup-Database.ps1" -DbHost localhost -DbPort 5432 -DatabaseName gamingcafe_gcms -PgUser gcms_backup
```

Success means exit code 0 and a line `[OK] Backup created and verified ... TABLE DATA entries`. Copy the `.dump`, `.dump.sha256` and `.globals.sql` files to a second, offline location. A backup that exists only on the server is not a recovery copy.

## 2. Recovery: same server

1. **Stop writes.** Run `Stop-Server.ps1`. Keep the failed database for investigation and never restore over it.
2. **Choose the archive.** The UTC time in the file name (`gamingcafe_gcms_YYYYMMDDTHHMMSSZ.dump`) is the recovery point.
3. **Before the API starts, record the sessions that were in progress.** See section 5.
4. **Restore into a new database:**
   ```powershell
   .\Restore-Database.ps1 -BackupFile <dump> -DatabaseName gamingcafe_gcms_recovered -DbHost localhost -DbPort 5432 -PgUser postgres
   ```
   The script reports `[OK] SHA-256 checksum verified`, `[OK] Archive readable`, `[OK] Created new empty database` and the table count plus the latest applied migration (the one that was applied when the backup was taken).
5. **Apply grants:** `.\Grant-ApplicationRole.ps1 -DatabaseName gamingcafe_gcms_recovered -AdminUser postgres`. Expected: the last two lines report `tables with SELECT: N/N` and `sequences with USAGE: M/M`, where N and M are the table and sequence counts of the restored database (61 and 7 after all 24 migrations).
6. **Repoint the API.** Set `ConnectionStrings:DefaultConnection` to the new database, keeping `SSL Mode=VerifyFull` and `Root Certificate`. Start the API.
7. **Readiness.** `GET https://<server>/api/health` must return `"status":"Healthy"` with `"databaseConnected":true`. Then sign in to the admin dashboard and open Customers, Devices, Sessions and Reports.
8. **Record the times** (restore start and end, healthy time) and compare them with the approved RTO.

## 3. Recovery: new server

1. Install PostgreSQL of the **same or a newer** major version, configure TLS as in `LANDeploymentGuide.md`, and add a `hostssl ... scram-sha-256` rule for `gcms_app`.
2. Recreate the roles: `psql -h localhost -U postgres -d postgres -f <db>_<timestamp>.globals.sql`. A line saying the `postgres` role already exists is expected.
3. Set the role passwords from the secret store, interactively: `psql -U postgres -c "\password gcms_app"`.
4. Continue with section 2, steps 4–8.

The drill verified this path end to end on a second, empty cluster: roles file, restore, grants, a read as `gcms_app`, and a 0-difference reconciliation.

## 4. Production TLS check after recovery

Run as an administrator on the database server:

```sql
SELECT a.usename, s.ssl, s.version FROM pg_stat_activity a JOIN pg_stat_ssl s ON s.pid = a.pid WHERE a.usename = 'gcms_app';
```

Every row must show `ssl = true` and `TLSv1.2` or `TLSv1.3`. In Production the API's startup check (`Program.cs`) requires `SSL Mode=VerifyFull`. The drill showed that verify-full rejects a host name that is not in the certificate, and that plaintext and passwordless connections for `gcms_app` are rejected.

## 5. Sessions in progress at the recovery point (known behaviour)

When the API starts, `SessionTimerBackgroundService` immediately expires every session whose allocated time has passed. A session that was running at the recovery point is therefore set to COMPLETED, its payment status stays as restored (for example PENDING), and a `SESSION_EXPIRED` event is written. The drill observed this for 3 sessions within one second of startup.

**Before step 6 of section 2**, run this against the restored database and keep the output:

```sql
SELECT g.id, d.device_code, g.customer_name, g.session_status, g.payment_status,
       g.start_time_utc, g.end_time_utc, g.total_amount
FROM gaming_sessions g JOIN devices d ON d.id = g.device_id
WHERE g.session_status IN ('CREATED', 'ACTIVE', 'PAUSED')
ORDER BY g.start_time_utc;
```

**After startup**, staff review those sessions, settle any outstanding payments through the normal billing screens (never by editing `session_payments`, which is an immutable ledger), and inform the customers affected. A product-level recovery/maintenance mode that pauses the timer service is a possible future change and needs an owner decision.

## 6. Recovery point and PITR (decision pending)

`pg_dump` gives a consistent snapshot at the moment the backup starts. Without WAL archiving, everything committed after the last backup is lost, so the achievable RPO equals the backup interval. If the approved RPO is shorter than the practical backup interval, enable continuous archiving (`archive_mode = on`, `archive_command` to a protected location) together with a periodic `pg_basebackup`. That adds point-in-time recovery, and must be rehearsed with its own drill. This is pending the RPO approval.

## 7. Drill (repeat after every schema change or PostgreSQL upgrade)

Run on an isolated test server only. The target name must contain `restore` or `drill`, and must not exist yet:

```powershell
powershell -ExecutionPolicy Bypass -File Scripts\Tools\Database\Invoke-IsolatedBackupRestoreDrill.ps1 -DbPort <port> -DbUser <admin> -SourceDatabase <test_source> -RestoreDatabase <new_restore_db> -OutputDir <evidence_dir> -AppRole gcms_app -ExpectedMigration <latest_migration_id>
```

Success means `Drill finished: PASS (0 failed check(s))`. The evidence directory holds `summary.md`, `summary.json`, every log and the backup with its checksum.
