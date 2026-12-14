# K01 Database Release Approval Package (`gaming_cafe_db`)

**Date:** 3 December 2026  
**Target Database:** `gaming_cafe_db` (PostgreSQL 17.11 on `localhost:5432`)  
**Execution Status:** **PENDING EXPLICIT DATABASE & OWNER AUTHORIZATION** (No writes performed on `gaming_cafe_db` during preparation)

---

## 1. Decision Items Requiring Explicit Authorization

| # | Item | Current State in `gaming_cafe_db` | Proposed Action | Required Approver(s) |
|---|---|---|---|---|
| DB-1 | Applied EF Core Migrations | `20261202120000_InitialPostgreSqlSchema`, `20261203170000_K01LayoutsAndTelemetry` applied | **Retain both migrations** (zero data loss; schema matches K01 release) | Database Owner, Project Head |
| DB-2 | Synthetic Test Device Leak | `devices.id = 1b8499bc-0ee8-43bb-8997-3bcdc8d4f314` (`RBAC-1abc25b7f60b49489e2b2f0a4b5fe321`), `device_credentials.id = d605b93c-415c-48ae-bc3a-9ed523a4b70d` (`ACTIVE`) | **Delete** synthetic device & cascading credential row | Database Owner |
| DB-3 | 15 Seeded Colon-Case Permissions & 42 New Role Mappings | 15 `colon:case` permissions + **42** new `role_permissions` added (`35` `colon:case` mappings: `ADMIN` 13, `STAFF` 7, `SUPER_ADMIN` 15; **plus `7` legacy `dot.case` mappings** newly granted to `ADMIN`: `audit_logs.view`, `permissions.manage`, `roles.manage`, `settings.update`, `users.create`, `users.deactivate`, `users.update`) | **Review & decide**: retain all, keep only `colon:case` (revert 7 `ADMIN` `dot.case`), or revert all 42 mappings to pre-incident 23 | RBAC Owner, Database Owner |
| DB-4 | `heartbeat_timeout_seconds` | `90` (updated `2026-11-18 15:22:40.565994+05:30`) | Update to `15` (`'15'::jsonb`) | Project Head, Database Owner |
| DB-5 | `heartbeat_interval_seconds` | `30` (updated `2026-11-18 15:22:40.565994+05:30`) | Update to `5` (`'5'::jsonb`) for DB metadata alignment | Project Head, Database Owner |

---

## 2. Existing Business Data Integrity Evidence

Verified read-only against restored pre-incident dump (`%TEMP%\gcms-k01-final-20261203170544\gaming_cafe_db.dump`, 86,826 bytes, SHA-256 `8349BF2094DD0E5E621C2503D65600853EFC38F6972234B43763D6E5A9B46428`):
- `users` (1 row, `admin` `06add70c-4d44-445c-a1fd-401ad6ea5905`), `roles` (3), `user_roles` (1), `audit_logs` (4), `session_rates` (2), `session_packages` (4), `system_settings` (2), and original `devices` (2: `TEST-PC-001`, `PC-DDDD058A`) + `device_status` (2) match 100% by row count and MD5 fingerprint.
- `security_events` has 27 rows including legitimate post-backup login event `id = 28` (`USER_LOGIN_SUCCESS`, `2026-12-03 17:37:01.698456+05:30`).
- All 34 foreign key constraints verified intact with 0 orphaned rows in `user_roles`, `role_permissions`, or `device_status`.

---

## 3. Verification of Agent Heartbeat Interval Source

- **Confirmed by source inspection:** `system_settings.heartbeat_interval_seconds` does **not** control the Windows Client Agent. There are **0 references** to `heartbeat_interval_seconds` in `backend/GamingCafeApi`.
- The Windows Agent reads `HeartbeatIntervalSeconds` exclusively from local `C:\ProgramData\GamingCafe\agent_config.json` (`client/GamingCafeClientAgent/Configuration/AgentConfig.cs` line 14 defaults to `5`; `Deployment/Templates/agent_config.template.json` line 5 sets `5`; `AgentWorkerService.cs` uses `_configStore.Config.HeartbeatIntervalSeconds`).
- `system_settings.heartbeat_timeout_seconds` **does** control backend connectivity evaluation (`DeviceConnectivity.Cutoff` in `Controllers/DeviceControllers.cs`, `Services/Services.cs`, `Services/LayoutService.cs`, and `DeviceTimeoutBackgroundService.cs`).
- Updating `heartbeat_interval_seconds` in `gaming_cafe_db` from `30` to `5` aligns the administrative settings record with the Agent configuration and `Database/Seeds/02_seeds.sql`.

---

## 4. Pre-Change Backup Procedure (Run First After Authorization)

```powershell
$ErrorActionPreference = 'Stop'
Set-StrictMode -Version Latest
. .\Deployment\Scripts\DatabaseTargetGuard.ps1

$stamp = Get-Date -Format 'yyyyMMdd_HHmmss'
$backupDir = Join-Path $env:TEMP "gcms-db-release-$stamp"
New-Item -ItemType Directory -Force -Path $backupDir | Out-Null
$backupFile = Join-Path $backupDir "gaming_cafe_db_pre_release_$stamp.dump"

# Verify target identity before dump
$actual = [string](psql -X -w -At -v ON_ERROR_STOP=1 -d gaming_cafe_db -c "SELECT current_database();")
if ($LASTEXITCODE -ne 0 -or $actual.Trim() -cne 'gaming_cafe_db') { throw "Unexpected database target: '$actual'" }

pg_dump -w -Fc -b -f $backupFile gaming_cafe_db
if ($LASTEXITCODE -ne 0 -or -not (Test-Path $backupFile) -or (Get-Item $backupFile).Length -eq 0) { throw "Pre-change backup failed." }
$hash = (Get-FileHash -Algorithm SHA256 -LiteralPath $backupFile).Hash
"$hash  $(Split-Path -Leaf $backupFile)" | Set-Content -LiteralPath "$backupFile.sha256" -Encoding ASCII
Write-Host "[OK] Verified backup: $backupFile (SHA256: $hash)"
```

---

## 5. Guarded SQL Commands (Execute Only After Explicit Authorization)

### A. Update Heartbeat Settings (`90 -> 15` timeout, `30 -> 5` interval) and Remove Synthetic Test Device

```sql
BEGIN;

DO $$
BEGIN
    IF current_database() <> 'gaming_cafe_db' THEN
        RAISE EXCEPTION 'Aborted: expected gaming_cafe_db, connected to %', current_database();
    END IF;
END $$;

-- 1. Delete only the single synthetic RBAC test device and its cascading credential
DELETE FROM devices
WHERE id = '1b8499bc-0ee8-43bb-8997-3bcdc8d4f314'
  AND device_code = 'RBAC-1abc25b7f60b49489e2b2f0a4b5fe321';

-- 2. Apply approved heartbeat interval (5s) and timeout (15s)
UPDATE system_settings
SET setting_value = '5'::jsonb,
    updated_at = NOW()
WHERE setting_key = 'heartbeat_interval_seconds';

UPDATE system_settings
SET setting_value = '15'::jsonb,
    updated_at = NOW()
WHERE setting_key = 'heartbeat_timeout_seconds';

COMMIT;
```

### B. Optional Cleanup of Seeded Permissions / Role Mappings (Execute ONLY If RBAC Owner Rejects Them)

**Reconciliation of the 42 new `role_permissions` (`23 -> 65`):**
- Pre-incident backup had **23** `dot.case` mappings (`ADMIN`: 7, `STAFF`: 2, `SUPER_ADMIN`: 14).
- `Database/Seeds/03_roles_permissions.sql` added **35** `colon:case` mappings (`ADMIN`: 13, `STAFF`: 7, `SUPER_ADMIN`: 15) **plus 7 `dot.case` mappings to `ADMIN`** (`audit_logs.view`, `permissions.manage`, `roles.manage`, `settings.update`, `users.create`, `users.deactivate`, `users.update`), because `WHERE r.code = 'ADMIN' AND p.code NOT IN ('settings:write','users:delete')` did not exclude `dot.case` admin/super-admin codes (`35 + 7 = 42`; `23 + 42 = 65`).

```sql
BEGIN;

DO $$
BEGIN
    IF current_database() <> 'gaming_cafe_db' THEN
        RAISE EXCEPTION 'Aborted: expected gaming_cafe_db, connected to %', current_database();
    END IF;
END $$;

-- 1) Remove the 35 colon:case role_permissions and 15 colon:case permissions
DELETE FROM role_permissions
WHERE permission_id IN (
    SELECT id FROM permissions WHERE code IN (
        'commands:dispatch','commands:read','dashboard:read',
        'devices:approve','devices:read','devices:reject','devices:revoke',
        'logs:read','roles:read','roles:write','settings:read','settings:write',
        'users:delete','users:read','users:write'
    )
);

DELETE FROM permissions
WHERE code IN (
    'commands:dispatch','commands:read','dashboard:read',
    'devices:approve','devices:read','devices:reject','devices:revoke',
    'logs:read','roles:read','roles:write','settings:read','settings:write',
    'users:delete','users:read','users:write'
);

-- 2) Remove the 7 legacy dot.case permissions unintentionally granted to ADMIN by 03_roles_permissions.sql
DELETE FROM role_permissions rp
USING roles r, permissions p
WHERE rp.role_id = r.id
  AND rp.permission_id = p.id
  AND r.code = 'ADMIN'
  AND p.code IN (
      'audit_logs.view','permissions.manage','roles.manage',
      'settings.update','users.create','users.deactivate','users.update'
  );

COMMIT;
```

---

## 6. Post-Change Validation Checks

```sql
SELECT current_database();
SELECT "MigrationId", "ProductVersion" FROM "__EFMigrationsHistory" ORDER BY "MigrationId";
SELECT setting_key, setting_value, updated_at FROM system_settings ORDER BY setting_key;
SELECT id, device_code, registration_status FROM devices ORDER BY created_at;
SELECT count(*) AS permission_count FROM permissions;
SELECT r.code, count(*) AS role_perm_count FROM role_permissions rp JOIN roles r ON r.id = rp.role_id GROUP BY r.code ORDER BY r.code;
```

Expected values after DB-1 + DB-2 + DB-4 + DB-5:
- `current_database = gaming_cafe_db`
- `heartbeat_interval_seconds = 5`, `heartbeat_timeout_seconds = 15`
- `devices`: 2 rows (`TEST-PC-001`, `PC-DDDD058A`), `device_credentials`: 0 rows

---

## 7. Rollback Instructions

### Config-Only Rollback (Revert Interval/Timeout to `30`/`90`)
```sql
BEGIN;
DO $$ BEGIN IF current_database() <> 'gaming_cafe_db' THEN RAISE EXCEPTION 'Wrong DB'; END IF; END $$;
UPDATE system_settings SET setting_value = '30'::jsonb, updated_at = NOW() WHERE setting_key = 'heartbeat_interval_seconds';
UPDATE system_settings SET setting_value = '90'::jsonb, updated_at = NOW() WHERE setting_key = 'heartbeat_timeout_seconds';
COMMIT;
```

### Full Database Rollback
Restore `gaming_cafe_db_pre_release_<stamp>.dump` into a new recovery database first via `Deployment/Scripts/Restore-Database.ps1 -BackupFile <path> -DatabaseName <recovery_db>`, verify row counts/SHA-256, and re-point only after explicit cutover approval.
