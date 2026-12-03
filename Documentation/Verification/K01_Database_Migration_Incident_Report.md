# K01 Database Migration Incident Report

**Date:** 3 December 2026  
**Task:** Jira K01 — GCMS Complete device state, approval permissions and layout APIs  
**Affected Database:** `gaming_cafe_db` (PostgreSQL 17.11 on `localhost:5432`)  
**Status:** Investigated read-only; source database preserved untouched during investigation; awaiting explicit authorization for retention/remediation decision.

---

## 1. Incident Summary

During the prior Codex release rehearsal (`%TEMP%\gcms-k01-final-20261203170544`), EF Core migrations `20261202120000_InitialPostgreSqlSchema` and `20261203170000_K01LayoutsAndTelemetry` were unintentionally applied to the source development database `gaming_cafe_db` instead of the intended isolated release target `k01_release_20261203170544`.

Additionally, during an earlier unguarded standalone test run (`Tests/GamingCafe.IntegrationTests`), `WebApplicationFactory<Program>` fell back to `GamingCafe.Api` User Secrets and inserted one synthetic test device (`RBAC-1abc25b7f60b49489e2b2f0a4b5fe321`) into `gaming_cafe_db`. Both incident paths have since been blocked by fail-closed database target safeguards.

---

## 2. Exact Command and Root Cause

### Command Responsible
From `Documentation/Verification/K01_LAN_VMware_Verification_Runbook.md` (executed in `%TEMP%\gcms-k01-final-20261203170544\upgrade.log`):

```powershell
$connection = [System.Data.Common.DbConnectionStringBuilder]::new()
$connection.ConnectionString = $env:ConnectionStrings__DefaultConnection
$connection.set_Item('Database', [string]$target)
if ([string]$connection['Database'] -cne $target) { throw 'Wrong migration target.' }
$actual = [string](psql -X -w -At -v ON_ERROR_STOP=1 -d $target -c 'SELECT current_database();')
$env:GAMINGCAFE_MIGRATIONS_CONNECTION = $connection.ConnectionString
dotnet ef database update --project backend/GamingCafeApi --configuration Release --no-build
```

### Why the Isolated Database Assignment Failed
`System.Data.Common.DbConnectionStringBuilder` implements `System.Collections.IDictionary`. In PowerShell, member access on an `IDictionary` resolves dictionary keys before CLR properties:
1. `$connection.ConnectionString = $env:ConnectionStrings__DefaultConnection` did **not** invoke the `ConnectionString` property setter (`set_ConnectionString`). Instead, it inserted a literal dictionary entry `$connection['ConnectionString']` holding the original `Database=gaming_cafe_db` string.
2. `$connection.set_Item('Database', $target)` set `$connection['Database'] = 'k01_release_20261203170544'`, so the guard check `[string]$connection['Database'] -cne $target` passed.
3. The `psql -d $target -c 'SELECT current_database();'` check passed because `psql` connected directly using `-d $target`, bypassing `$connection.ConnectionString`.
4. `$env:GAMINGCAFE_MIGRATIONS_CONNECTION = $connection.ConnectionString` read back the unmodified dictionary entry `$connection['ConnectionString']` pointing to `gaming_cafe_db`.
5. `GamingCafeDbContextFactory` read `GAMINGCAFE_MIGRATIONS_CONNECTION` and applied both migrations to `gaming_cafe_db`.

---

## 3. Applied Migrations and Schema Changes

Applied rows in `"__EFMigrationsHistory"` on `gaming_cafe_db`:
1. `20261202120000_InitialPostgreSqlSchema` (`ProductVersion = 10.0.0`)
2. `20261203170000_K01LayoutsAndTelemetry` (`ProductVersion = 10.0.0`)

### Schema Effects on `gaming_cafe_db`
- `20261202120000_InitialPostgreSqlSchema`: Executed idempotent `CREATE TABLE IF NOT EXISTS`, `ADD COLUMN IF NOT EXISTS`, `ALTER TABLE gaming_sessions ALTER COLUMN gst_percentage_snapshot DROP DEFAULT`, `DROP CONSTRAINT IF EXISTS / ADD CONSTRAINT` on `device_commands`, and `ON CONFLICT DO NOTHING` role/permission seeds (`03_roles_permissions.sql`).
- `20261203170000_K01LayoutsAndTelemetry`:
  - Executed `06_maintenance_access.sql` (idempotent; `maintenance_audit_events` and `device_status.maintenance_expires_at_utc` were already present).
  - Added column `devices.maintenance_until_utc` (`timestamptz`, nullable).
  - Added column `device_status.observation_epoch` (`varchar(128)`, nullable).
  - Created table `device_telemetry` (`device_id` PK/FK `ON DELETE CASCADE`, `received_at_utc`, `payload jsonb`).
  - Created table `pc_layouts` (`id` PK, `name` non-empty check, `revision > 0` check, `updated_at_utc`).
  - Created table `pc_stations` (`id` PK, `layout_id` FK `ON DELETE CASCADE`, `name` check, decimal geometry bounds, `device_id` FK `ON DELETE RESTRICT`, `UNIQUE(layout_id, name)`, `UNIQUE(device_id)`).

---

## 4. Pre-Incident Backup vs Current `gaming_cafe_db` Comparison

**Pre-Incident Verified Backup:** `%TEMP%\gcms-k01-final-20261203170544\gaming_cafe_db.dump` (`86,826` bytes, created `2026-12-03 17:05:45`, SHA-256 `8349BF2094DD0E5E621C2503D65600853EFC38F6972234B43763D6E5A9B46428`).  
**Isolated Restore Verification DB:** `k01_pre_incident_check_20261203`.

| Table | Pre-Incident Rows | Current Rows | MD5 Match | Notes |
|---|---:|---:|---|---|
| `__EFMigrationsHistory` | 0 | 2 | No | Added `20261202120000` and `20261203170000` |
| `users` | 1 | 1 | Yes (`d659fbd6`) | `admin` (`06add70c-4d44-445c-a1fd-401ad6ea5905`) preserved |
| `roles` | 3 | 3 | Yes (`00ca415d`) | Preserved |
| `user_roles` | 1 | 1 | Yes (`92e66813`) | Preserved |
| `permissions` | 14 | 29 | No | Additive `03_roles_permissions.sql` seeded 15 `colon:case` permissions alongside 14 `dot.case` rows |
| `role_permissions` | 23 | 65 | No | **+42** added by `03_roles_permissions.sql`: **35** `colon:case` mappings (`ADMIN`: 13, `STAFF`: 7, `SUPER_ADMIN`: 15) + **7** `dot.case` mappings newly granted to `ADMIN` (`audit_logs.view`, `permissions.manage`, `roles.manage`, `settings.update`, `users.create`, `users.deactivate`, `users.update`) |
| `audit_logs` | 4 | 4 | Yes (`c739a6e2`) | Preserved |
| `system_settings` | 2 | 2 | Yes (`8ea7376b`) | `heartbeat_interval_seconds=30`, `heartbeat_timeout_seconds=90` preserved |
| `devices` | 2 | 2 (3 after test leak) | No | Original 2 rows (`PC-DDDD058A`, `TEST-PC-001`) preserved intact (`maintenance_until_utc = NULL`); later unguarded test run added `RBAC-1abc25b7f60b49489e2b2f0a4b5fe321` |
| `device_status` | 2 | 2 | No | Identical values; new nullable column `observation_epoch = NULL` |
| `device_credentials` | 0 | 0 (1 after test leak) | Yes pre-leak | 1 synthetic test credential added alongside `RBAC-...` |
| `security_events` | 26 | 27 | No | Legitimate post-backup row `id=28` (`USER_LOGIN_SUCCESS`, `2026-12-03 17:37:01.698456+05:30`) |
| `session_packages` | 4 | 4 | Yes (`499cfd01`) | Preserved |
| `session_rates` | 2 | 2 | Yes (`ebfd103a`) | Preserved |
| `device_telemetry`, `pc_layouts`, `pc_stations` | N/A | 0 | N/A | New K01 tables (empty) |
| All remaining 14 tables | 0 | 0 | Yes | Empty and matching |

### Integrity Verification
- All 34 foreign key constraints verified intact; 0 orphaned rows in `user_roles`, `role_permissions`, `device_status`.
- All pre-existing business, user, device, rate, package, setting, and audit records are 100% preserved.

---

## 5. Recovery Options & Recommendation

1. **Option A — Retain Applied Migrations (RECOMMENDED):**
   - **Rationale:** Zero data loss; all business tables, foreign keys, `users`, `devices`, `system_settings` (90s timeout preserved), and the legitimate post-backup login event (`security_events.id = 28`) are intact. Both migrations match the target K01 release schema.
   - **Optional cleanup (requires separate authorization):** Remove only the synthetic `RBAC-1abc25b7f60b49489e2b2f0a4b5fe321` test device (and its credential) if desired; keep the 15 `colon:case` permissions or review with RBAC owner.
2. **Option B — Controlled K01-Only Rollback (`dotnet ef database update 20261202120000_InitialPostgreSqlSchema`):**
   - Drops `pc_stations`, `pc_layouts`, `device_telemetry`, `device_status.observation_epoch`, and `devices.maintenance_until_utc`. Leaves `20261202120000_InitialPostgreSqlSchema` and seeded `permissions`. Only needed if K01 is deferred from deployment.
3. **Option C — Full Restore from Pre-Incident Backup (`gaming_cafe_db.dump`):**
   - Restores into a new database from the 17:05:45 dump and replays `security_events` row 28 (`USER_LOGIN_SUCCESS`, `2026-12-03 17:37:01`). Highest operational disruption and unnecessary given zero corruption.

**No modification or rollback was executed on `gaming_cafe_db`.**

---

## 6. Safeguards Implemented

- Added `backend/GamingCafeApi/Data/DatabaseTargetGuard.cs` (rejects null/empty/unsafe database names, rejects `gaming_cafe_db` for isolated targets, requires explicit connection strings with no fallback, validates `SELECT current_database()`, `current_user`, and server port, and redacts passwords).
- Hardened `backend/GamingCafeApi/Data/GamingCafeDbContextFactory.cs` to validate `GAMINGCAFE_MIGRATIONS_CONNECTION`, `GAMINGCAFE_EXPECTED_MIGRATION_DATABASE`, and `GAMINGCAFE_ISOLATED_TARGET_ONLY`.
- Added `[ModuleInitializer]` guards in `Tests/IntegrationTests/IntegrationTestDatabaseGuard.cs` and `Tests/GamingCafe.IntegrationTests/IntegrationTestDatabaseGuard.cs` to fail closed if `ConnectionStrings__DefaultConnection` is missing or points to `gaming_cafe_db`.
- Added `Deployment/Scripts/DatabaseTargetGuard.ps1` (explicitly using `.set_ConnectionString()` / `.get_ConnectionString()` to prevent the PowerShell `IDictionary` bug) and updated `Apply-Migrations.ps1`, `Backup-Database.ps1`, `Restore-Database.ps1`, and `K01_LAN_VMware_Verification_Runbook.md`.
- Verified with 6 C# unit tests (`DatabaseTargetGuardTests.cs`) and 10 PowerShell safeguard tests (`Tests/DatabaseTargetGuard.Tests.ps1`).
