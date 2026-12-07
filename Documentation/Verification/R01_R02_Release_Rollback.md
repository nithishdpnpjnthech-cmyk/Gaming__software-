# R01 / R02 release and rollback — not verified for this source

The running operational backend can lock the normal Release output. It must not be stopped without explicit approval. Build a new release only after software acceptance and an approved window; run the existing release preflight, validate migration ordering and installer syntax, then verify every generated checksum and required Agent, LockScreen, runtime and guard file. The older 20261204 release predates these changes; do not represent it as this source's release.

Before an approved client upgrade, preserve existing `%ProgramData%\GamingCafe` identity, configuration, protected command journal and certificates in place. Keep a protected copy of the current Agent and LockScreen binaries on the same PC. Follow the new package's installer instructions only after its checks pass. If upgrade fails, stop the client service during an approved window, restore the verified prior binaries and restart it; do not overwrite or regenerate the protected identity. This rollback remains untested on physical hardware and is not a verified procedure.

## Restricted ordering-table privileges

Migration `20261206170000_DeviceSessionRevision` creates `device_session_revisions` under the migration owner. Existing privileges on other tables are not changed. A restricted application role needs `SELECT`, `INSERT`, and `UPDATE` on that table for snapshot reads and trigger upserts. The packaged `Database/Scripts/maintenance/grant_session_ordering.sql` is an explicit operator-run `psql` script; it accepts quoted `schema_name` and `app_role` variables and grants only those privileges. For an independently verified target, an operator may use `psql -X -v ON_ERROR_STOP=1 -v schema_name=<approved-schema> -v app_role=<approved-role> -f <package>/Server/Database/Scripts/maintenance/grant_session_ordering.sql` with the site's protected connection mechanism. Verify database, schema, owner, and role before use; no operational grant was applied during this work.

The isolated PostgreSQL restricted-role test reproduced failure without these grants and exercised start, pause, resume, extension, transfer, completion, expiry and rollback after them. It checked the role had no superuser, role-creation, database-creation or schema-creation privilege. It does not prove the operational role's actual grants or authorize a deployment.

## Two-PC preparation — operator execution only after approval

1. Choose a maintenance window with no protected sessions. Discover PC1's current LAN address with `Get-NetIPAddress -AddressFamily IPv4`; choose a host name or address present in the existing server certificate. Do not assume an old IP remains assigned. Check PC2's `GamingCafeClientAgent` service and preserve its existing `%ProgramData%\GamingCafe` identity, configuration, protected journals and certificates.
2. In `psql -X -v ON_ERROR_STOP=1` against the independently verified target, run read-only preflight as the migration owner and application role separately. Use the site's protected password mechanism, not a password on the command line:

   ```sql
   SELECT current_database(), current_user, inet_server_addr(), inet_server_port();
   SELECT rolname, rolsuper, rolcreatedb, rolcreaterole FROM pg_roles WHERE rolname = current_user;
   SELECT schemaname, tablename, tableowner FROM pg_tables
     WHERE schemaname = current_schema() AND tablename IN ('gaming_sessions', 'device_session_revisions');
   SELECT grantee, privilege_type FROM information_schema.role_table_grants
     WHERE table_schema = current_schema() AND table_name = 'device_session_revisions';
   SELECT "MigrationId" FROM "__EFMigrationsHistory" ORDER BY "MigrationId";
   SELECT session_status, count(*) FROM gaming_sessions WHERE session_status IN ('CREATED','ACTIVE','PAUSED') GROUP BY session_status;
   ```

   If the new table does not exist yet, its owner/grants queries return no rows. Compare history with the candidate's `SOURCE-MANIFEST.json`; confirm required role privileges after migration and before service startup. This preflight is read-only and does not establish that a backup is restorable.
3. Create a protected backup using the packaged `Server/Scripts/Backup-Database.ps1 -DatabaseName <verified-name> -PgUser <owner> -BackupDir <new-protected-backup-directory>` after reviewing its retention behavior. Verify its SHA-256 file. Restore using `Restore-Database.ps1` only to a separately created, verified isolated database; validate records, permissions, and apply the packaged migrations there first. Never use the operational database as the rehearsal target.
4. After explicit operational approval and backup rehearsal, use the packaged `Server/Scripts/Apply-Migrations.ps1 -ConnectionString <protected-owner-connection> -ExpectedDatabase <verified-name>` with its source-database safeguard as applicable. Apply the narrowly scoped grant script above to the verified schema and application role, then verify privileges as that role. Do not place credentials in logs or paste them into a shell history.
5. Start the approved backend using the existing VS Code launch configuration or the packaged `Server/Scripts/Start-Server.ps1` after configuration review; verify `/api/health/ready` over certificate-validated HTTPS. Start the existing Admin frontend with its configured LAN endpoint and verify sign-in and device visibility. Do not bypass certificate validation.
6. On PC2, in an approved maintenance window and with no paid session, back up the installed Agent and LockScreen binaries to a protected location and record the existing device identity and enrollment status. Review `Client/Scripts/Install-ClientSuite.ps1`: it stops the Agent and companion. Run it only with explicit authorization, the verified certificate host and port, and without `-ForceOverwriteConfig` unless separately approved. Verify service status, certificate-validated connectivity, same device ID, approval and the physical checklist.
7. If rollout fails, stop the affected test client only in the authorized window and restore the verified prior client binaries without touching ProgramData. Database rollback is a separately approved restore of the verified backup with compatible server binaries; migrations are forward-only. Do not run destructive schema rollback against a live database. Record evidence before closing Jira.
