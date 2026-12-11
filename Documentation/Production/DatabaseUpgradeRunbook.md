# Database upgrade runbook: `gamingcafe_gcms` 18 → 24 applied migrations

**Status: rehearsed on scratch copies only. Nothing in this document has been applied to any real database.**
Applying it is a separate step that needs the owner's explicit go-ahead.

This is the exact procedure for taking the operational database from the schema it has today
(18 applied migrations, latest `20261209110000_GameCatalogArtwork`) to the schema the current code expects
(24 applied migrations, latest `20261210120000_ReferentialIntegrityFollowUp`).

The rehearsal evidence is summarised in [What was proven](#what-was-proven). The raw reports live outside the repository
(`C:\GCMS-DbWork\reports\upgrade-proof\`), because they were produced from a copy of real data.

---

## 1. What the upgrade changes

Six migrations are pending. Two of them (`PricingSnapshotAndQuotes`, `SessionEventTypesUnion`) share a timestamp prefix with
migrations that are already applied, so they sort *before* later applied migrations. EF applies them anyway, in ID order,
after the others; the rehearsal exercised exactly that ordering.

| Kind | Change |
|---|---|
| New tables (6) | `pricing_quotes`, `session_final_invoices`, `session_final_invoice_lines`, `user_notifications`, `customer_wallets`, `wallet_transactions` (all empty after the upgrade) |
| New columns on existing tables | `gaming_sessions` (8 nullable pricing-snapshot columns), `session_invoices.tax_method_snapshot`, `session_rates.minimum_charge` (all nullable), `users.security_revision bigint NOT NULL DEFAULT 1` (constant default, metadata-only, no table rewrite) |
| Redefined constraint (1) | `session_events_event_type_check` is dropped and re-added with the **same 18 event types plus `DISCOUNT_APPLIED`**. It only widens. (See [Known blocker](#4-known-blocker-session_transferred).) |
| New constraints / indexes on existing tables | 5 CHECKs on the new nullable columns, FK `gaming_sessions.quote_id → pricing_quotes`, unique partial index `uq_gaming_sessions_quote`, index `idx_session_transactions_status_created`, and 4 foreign keys that close referential-integrity gaps (`session_invoice_finalizations.actor_user_id → users`, `maintenance_audit_events.device_id → devices`, `tournaments.winner_participant_id → tournament_participants`, `pos_stock_movements.reference_id → pos_orders`). Each FK is preceded by an orphan pre-check that aborts with a count-only message. |
| New triggers on existing tables | `users`, `user_roles`, `roles`, `role_permissions` (advance `users.security_revision`), `session_invoices` (finalised-snapshot guard) |
| Rows modified or deleted | **None.** The migrations contain no `UPDATE`, `DELETE`, `TRUNCATE` or `DROP TABLE/COLUMN`. |

Existing data is never rewritten, so rollback is a restore (the `Down` methods of most migrations are intentionally disabled).

## 2. The script

Use the generated, atomic, idempotent script, not the migration bundle:

```powershell
.\Scripts\Tools\Database\New-IdempotentUpgradeScript.ps1 -OutputPath D:\GCMS\artifacts\gcms_upgrade_atomic.sql
```

* **Atomic**: one `BEGIN … COMMIT`. If any statement fails, nothing is applied. (The EF bundle and `dotnet ef database update`
  commit one migration at a time, so a failure in migration 4 of 6 would leave 1–3 applied.)
* **Idempotent**: every migration is guarded by `__EFMigrationsHistory`; running it again changes nothing.
* **Fail-fast on locks**: `SET LOCAL lock_timeout = '15s'`.
* **Deterministic**: the same migrations always produce the same bytes. Compare the SHA-256 it prints with the one that was reviewed.

Review it before use. It is plain SQL; every migration is a labelled block.

## 3. Procedure

Do every step in order. Stop at the first step that does not give the stated result.

**Prerequisites:** the owner has approved the run; a maintenance window; a protected, non-synced backup folder outside any
OneDrive/Dropbox/repository path (for example `D:\GCMS\backups`); PostgreSQL client tools on the machine; the database
owner credentials available through `PGPASSWORD` or a `pgpass` file (never on the command line).

### 3.1 Confirm the target (read-only)

```powershell
$env:PGPASSWORD = '<set from your secret store>'
psql -X -h localhost -U postgres -d gamingcafe_gcms -At -c "select current_database(), inet_server_port()"
```

Expect `gamingcafe_gcms|5432`. If it is anything else, stop.

```powershell
psql -X -h localhost -U postgres -d gamingcafe_gcms -At -c "select count(*), max(""MigrationId"") from ""__EFMigrationsHistory"""
```

Expect `18|20261209110000_GameCatalogArtwork`. If the history is different, the starting point is not the one rehearsed: stop.

### 3.2 Pre-flight checks (read-only). All three counts must be 0

```sql
-- 1. Blocker: a transferred session already exists (see section 4).
select count(*) from session_events where event_type = 'SESSION_TRANSFERRED';

-- 2. Orphans the new foreign keys would reject.
select (select count(*) from session_invoice_finalizations f where f.actor_user_id is not null and not exists (select 1 from users u where u.id = f.actor_user_id))
     + (select count(*) from maintenance_audit_events m where m.device_id is not null and not exists (select 1 from devices d where d.id = m.device_id))
     + (select count(*) from tournaments t where t.winner_participant_id is not null and not exists (select 1 from tournament_participants p where p.id = t.winner_participant_id))
     + (select count(*) from pos_stock_movements s where s.reference_id is not null and not exists (select 1 from pos_orders o where o.id = s.reference_id)) as orphans;
```

If any count is not 0, do not continue. The script would roll back anyway, but the failed attempt is avoidable.

### 3.3 Stop writers

Stop the API service (`Scripts\Stop-Server.ps1`) and make sure nothing else is connected:

```sql
select count(*) from pg_stat_activity where datname = 'gamingcafe_gcms' and pid <> pg_backend_pid();
```

Expect `0`. Agents reconnect on their own once the API is back.

### 3.4 Fresh backup, immediately before

```powershell
.\Scripts\Deployment\Scripts\Backup-Database.ps1 -DatabaseName gamingcafe_gcms -BackupDir D:\GCMS\backups
```

The script writes `gamingcafe_gcms_<UTC>.dump`, a `.sha256` file, and proves the archive is readable with `pg_restore --list`.
Write down the file name and SHA-256. **Do not continue without a backup taken after step 3.3.**

### 3.5 Fingerprint before (read-only)

```powershell
.\Scripts\Tools\Database\Get-DatabaseFingerprint.ps1 -DatabaseName gamingcafe_gcms `
    -SaveColumnMap D:\GCMS\reports\pre.columns.txt -OutFile D:\GCMS\reports\pre.txt
```

It prints row counts and content hashes only, never row data.

### 3.6 Apply

```powershell
Get-FileHash D:\GCMS\artifacts\gcms_upgrade_atomic.sql -Algorithm SHA256   # must equal the reviewed hash
psql -X -v ON_ERROR_STOP=1 -h localhost -U postgres -d gamingcafe_gcms -f D:\GCMS\artifacts\gcms_upgrade_atomic.sql
```

Expect exit code 0 and no `ERROR`. The rehearsal took about nine seconds on a copy of the real data.
On any error: nothing was applied. Keep the message, do not retry blindly, and go to [Rollback](#5-rollback) only if the
application must be restored to service (it can simply be started again, because the database is unchanged).

### 3.7 Verify

```powershell
psql -X -h localhost -U postgres -d gamingcafe_gcms -At -c "select count(*), max(""MigrationId"") from ""__EFMigrationsHistory"""
```

Expect `24|20261210120000_ReferentialIntegrityFollowUp`.

```powershell
.\Scripts\Tools\Database\Get-DatabaseFingerprint.ps1 -DatabaseName gamingcafe_gcms `
    -ColumnMapFile D:\GCMS\reports\pre.columns.txt -OutFile D:\GCMS\reports\post.txt
.\Scripts\Tools\Database\Get-DatabaseFingerprint.ps1 -Compare D:\GCMS\reports\pre.txt,D:\GCMS\reports\post.txt
```

Expect `54 of 54 pre-existing tables identical; 0 problem(s).` (the table count is whatever it was in 3.5). Any `ROWS`, `CONTENT` or
`MISSING` line means the data changed: stop and restore.

Run the script a second time. It must finish with exit code 0 and the history must be unchanged.

### 3.8 Start and smoke-test

Start the API (`Scripts\Start-Server.ps1`), then:

```powershell
Invoke-RestMethod https://<server>:<port>/api/health/ready
```

Expect `status = Ready`. Sign in as an existing administrator, open the dashboard, and confirm the station list and the open
sessions are as before. Do not create or modify accounts as part of this check.

## 4. Known blocker: `SESSION_TRANSFERRED`

`PricingSnapshotAndQuotes` is applied *after* `SessionTransferEvent` on this database, and it replaces
`session_events_event_type_check` with a list that has `DISCOUNT_APPLIED` but **not** `SESSION_TRANSFERRED`.
`ALTER TABLE … ADD CONSTRAINT … CHECK` validates existing rows, so **a single transferred session makes the upgrade fail**
with SQLSTATE `23514`. The failure is clean (nothing is applied), but it blocks the upgrade.

* Today `gamingcafe_gcms` has **0** such events, which is why the rehearsal on the real-data copy succeeds. Step 3.2 checks it again right before the run.
* The hazard was reproduced on a scratch copy by adding one legal `SESSION_TRANSFERRED` event: the upgrade failed at
  `PricingSnapshotAndQuotes` with `23514`, and history stayed at 18.
* The fix recorded in `Documentation/Verification/Task_1103_K04_Security_Verification.md` is a one-literal amendment of
  `Scripts/Database/Scripts/09_pricing_snapshot_and_quotes.sql` (add `'SESSION_TRANSFERRED'` to that list). It was proven on scratch:
  with the amendment the same upgrade succeeds, the event is kept, and the resulting schema is identical to a fresh install.
  It edits a historical migration source, which needs the database owner's explicit approval, so **it has not been made**.
  The ready-to-apply patch is in `C:\GCMS-DbWork\artifacts\proposed_09_pricing_allow_session_transferred.patch`.

If step 3.2 reports a transferred session, do not run the script until that decision has been taken.

## 5. Rollback

* **The script failed:** nothing was applied. There is nothing to roll back.
* **The script committed but verification or the application misbehaves:** stop the API, then restore the backup from step 3.4
  into a *new* database and verify it before touching the operational one:

```powershell
.\Scripts\Deployment\Scripts\Restore-Database.ps1 -BackupFile D:\GCMS\backups\<file>.dump -DatabaseName gamingcafe_gcms_restored
.\Scripts\Tools\Database\Get-DatabaseFingerprint.ps1 -DatabaseName gamingcafe_gcms_restored -ColumnMapFile D:\GCMS\reports\pre.columns.txt -OutFile D:\GCMS\reports\restored.txt
.\Scripts\Tools\Database\Get-DatabaseFingerprint.ps1 -Compare D:\GCMS\reports\pre.txt,D:\GCMS\reports\restored.txt
```

  Only when that compares clean, switch the application over (rename the databases, or restore with `-ReplaceExistingDatabase`
  and its typed confirmation). Anything written after the backup is lost, which is why writers are stopped in step 3.3.

## 6. What was proven

Everything below was done on scratch databases restored from the real-data backup
(`gamingcafe_gcms_20261210-165110.dump`, SHA-256 `4ee9b3cf…de5a`), never on `gamingcafe_gcms`.

| Check | Result |
|---|---|
| Rows across the 54 pre-existing tables (9,981 rows, 32 non-empty tables), row count + content hash before vs after | identical, for both `dotnet ef database update` and the atomic script |
| Result of the atomic script vs result of `ef database update`, all 60 tables including the new columns | identical |
| Schema (columns, indexes, constraints, triggers, views, sequences; 1,636 catalog lines) vs a database built fresh from the code | identical. Function bodies differ by indentation only (EF indents the lines it wraps) |
| Second run of either path | no change (history md5 identical, catalog identical) |
| Fault injection: one orphan that the last migration's pre-check rejects | script exits non-zero, history still 18, no new object, data fingerprint equal to the backup; after removing the orphan the script applies |
| Restore of the pre-upgrade backup (five independent restores) | fingerprints identical to each other |
| The fingerprint tool itself | deterministic across restores; reports a changed value and a deleted row; its session is read-only |
| `SESSION_TRANSFERRED` hazard | reproduced (fails, rolls back) and the proposed fix verified; **not applied** |

Not rehearsed: other deployments that may hold different data. Run step 3.2 on each.
