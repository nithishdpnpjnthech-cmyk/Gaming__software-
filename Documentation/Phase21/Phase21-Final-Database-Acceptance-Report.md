# GCMS Phase 21 — Final Database Acceptance Report

**Project**: Gaming Cafe Management System (GCMS)  
**Workspace**: `C:\Users\Roope\OneDrive\Desktop\Gaming_cafe`  
**Validation Date**: 2026-11-30  
**Target Engine**: PostgreSQL 18.0 (`C:\Program Files\PostgreSQL\18\bin\psql.exe`, isolated disposable cluster on port `5433`)  
**Scope**: Isolated validation of `Database/Scripts/04_business_session_schema.sql`, `04_business_session_schema_rollback.sql`, EF Core Npgsql alignment, and preservation of `01_schema.sql`.

---

## 1. Executive Decision & Summary

- **Production / Primary Working Database**: **NOT TOUCHED** (no migrations executed on port `5432`).
- **Original 17 Infrastructure Tables (`01_schema.sql`)**: **100% UNCHANGED** (`git diff -- Database/Scripts/01_schema.sql` is empty).
- **SQL Migration & Rollback on Fresh PostgreSQL 18 Database**: **PASS** — `04_business_session_schema.sql` and `04_business_session_schema_rollback.sql` execute cleanly, and all triggers, constraints, indexes, compatibility views, and rollback guarantees pass.
- **SQL Migration on Existing `03_session_schema.sql` Database Copy**: **FAIL** — Fails because `03_session_schema.sql` pre-creates `session_rates` without `is_default` and pre-creates `session_transactions` as a `TABLE`.
- **EF Core + Npgsql Runtime Verification**: **FAIL (OUTSTANDING BLOCKERS)** — Real PostgreSQL 18 execution against `GamingCafeDbContext` uncovered 3 critical EF Core / SQL runtime incompatibilities that were previously masked by `UseInMemoryDatabase`.

**Acceptance Recommendation**: **DO NOT APPLY TO TARGET DATABASE YET.** Resolve the 3 EF Core/SQL blockers and the `03 -> 04` upgrade path first, then re-verify on the disposable PostgreSQL 18 cluster before requesting final target migration authorization.

---

## 2. Test A — Fresh Disposable Database (`gcms_fresh_test`)

### 2.1 Execution Summary
1. Executed `Database/Scripts/01_schema.sql` -> **17 `BASE TABLE`s created** (`COMMIT`).
2. Executed `Database/Seeds/02_seeds.sql` -> Roles, Permissions, Default Admin, and System Settings seeded (`COMMIT`).
3. Executed `Database/Scripts/04_business_session_schema.sql` -> **Succeeded (`COMMIT`)**.
4. Post-migration object count: **26 relations** (17 infrastructure `BASE TABLE`s + 8 Phase 21 `BASE TABLE`s + 1 `VIEW` `session_transactions`).

### 2.2 Positive & Negative Constraint Verification (Actual PostgreSQL 18 Output)

| Test Case | SQL Action | Observed PostgreSQL 18 Result | Status |
| :--- | :--- | :--- | :---: |
| **Positive Flow** | Insert `device`, `customer`, `gaming_session`, `session_invoice`, `session_payment`, `session_event`, and `SELECT * FROM session_transactions` | All inserts succeeded (`INSERT 0 1`); `session_transactions` view returned `INITIAL_PAYMENT \| 60.00 \| PAID \| IDEM-KEY-001` (`1 row`). | **PASS** |
| **Single Active Session (`uq_single_active_session_per_device`)** | Insert second `ACTIVE` session on same `device_id` | `ERROR: duplicate key value violates unique constraint "uq_single_active_session_per_device"` | **PASS** |
| **Payment Idempotency (`session_payments_idempotency_key_key`)** | Insert second payment with duplicate `idempotency_key` (`IDEM-KEY-001`) | `ERROR: duplicate key value violates unique constraint "session_payments_idempotency_key_key"` | **PASS** |
| **Invoice Uniqueness (`session_invoices_invoice_number_key`)** | Insert second invoice with duplicate `invoice_number` (`INV-20261130-0001`) | `ERROR: duplicate key value violates unique constraint "session_invoices_invoice_number_key"` | **PASS** |
| **Refund Sign Check (`chk_payment_sign`)** | Insert `REFUND` payment with positive `60.00` amount | `ERROR: new row for relation "session_payments" violates check constraint "chk_payment_sign"` | **PASS** |
| **Payment Immutability (`UPDATE`)** | `UPDATE session_payments SET amount = 1.00` on `PAID` row | `ERROR: Financial Ledger Violation: Completed payment transactions in status PAID cannot be modified. Insert an ADJUSTMENT or REFUND ledger entry instead.` | **PASS** |
| **Payment Immutability (`DELETE`)** | `DELETE FROM session_payments` | `ERROR: Financial Ledger Violation: Deleting payment records from session_payments is strictly prohibited.` | **PASS** |
| **Composite Station FK (`fk_session_extension_session_device`)** | Insert extension request with mismatched `device_id` | `ERROR: insert or update on table "session_extension_requests" violates foreign key constraint "fk_session_extension_session_device"` | **PASS** |

---

## 3. Test B — Disposable Copy of Existing Phase 21 Database (`gcms_existing_copy`: `03 -> 04`)

Applied `01_schema.sql` + `02_seeds.sql` + `03_session_schema.sql`, then executed `04_business_session_schema.sql`:

- **Observed Result**: **FAILED**
  ```text
  psql:.../04_business_session_schema.sql:56: NOTICE:  relation "session_rates" already exists, skipping
  psql:.../04_business_session_schema.sql:59: ERROR:  column "is_default" does not exist
  LINE 2: ON session_rates(is_default) WHERE is_default = true;
  ```
- **Root Cause**: `04_business_session_schema.sql` uses `CREATE TABLE IF NOT EXISTS` and assumes a clean database without `03_session_schema.sql`. If an existing database already ran `03_session_schema.sql`, `session_rates`, `session_packages`, `gaming_sessions`, `session_extension_requests`, and `session_transactions` (as a `TABLE`) already exist with older columns.
- **Required Action**: Provide an explicit `03_to_04_upgrade.sql` script (migrating/renaming legacy `session_transactions` table data into `session_invoices` + `session_payments`, altering existing tables to add new columns, then creating the `session_transactions` view) — OR document that `04_business_session_schema.sql` requires a fresh business schema (running `04` without `03`).

---

## 4. Test C — Rollback Verification (`04_business_session_schema_rollback.sql` on `gcms_fresh_test`)

- **Observed Result**: **SUCCEEDED (`COMMIT`)**
  - Dropped `trg_session_payments_immutability`, `fn_protect_session_payments_immutability()`, `VIEW session_transactions`, and all 8 Phase 21 business tables.
  - Post-rollback `information_schema.tables` query returned **exact 17 infrastructure `BASE TABLE`s** (`agent_logs`, `audit_logs`, `device_command_logs`, `device_commands`, `device_connection_logs`, `device_credentials`, `device_heartbeats`, `device_network_interfaces`, `device_status`, `devices`, `permissions`, `role_permissions`, `roles`, `security_events`, `system_settings`, `user_roles`, `users`).

---

## 5. EF Core + Npgsql Real PostgreSQL Verification (`EfPgVerify` on `gcms_ef_test`)

Executed `GamingCafeDbContext` configured with `.UseNpgsql(...)` against the disposable PostgreSQL 18 database `gcms_ef_test` (with `01_schema.sql` + `02_seeds.sql` + `04_business_session_schema.sql` applied).

### 5.1 Observed Fatal Error
On the very first EF Core query (`sessionRepo.GetActiveRatesAsync()`), Npgsql threw `InvalidOperationException` during model validation:
```text
System.InvalidOperationException: The 'string' property 'DeviceHeartbeat.SourceIp' could not be mapped to the database type 'inet' because the database provider does not support mapping 'string' properties to 'inet' columns. Consider mapping to a different database type or converting the property value to a type supported by the database using a value converter.
```

### 5.2 Outstanding EF Core / SQL Blockers Identified
1. **`string` <-> PostgreSQL `inet` / `macaddr` / `cidr` Mapping Error (`CRITICAL`)**: `GamingCafeDbContext.cs` maps `DeviceHeartbeat.SourceIp`, `DeviceStatus.LastIpAddress`, `DeviceNetworkInterface.IpAddress`, `DeviceNetworkInterface.SubnetCidr`, and `DeviceNetworkInterface.MacAddress` as `string` with `HasColumnType("inet" | "cidr" | "macaddr")` when `isNpgsql` is true, without `ValueConverter<string?, IPAddress?>` / `PhysicalAddress`. Npgsql 10 rejects this at DbContext startup.
2. **`session_transactions` View Insert Crash (`CRITICAL`)**: `GamingCafeDbContext.cs` maps `SessionTransaction` via `ToTable("session_transactions")`, and `GamingSessionService` calls `AddTransactionAsync(...)` on session start, extend, cancel, and discount. On PostgreSQL, `session_transactions` is a `VIEW`, so `INSERT INTO session_transactions` will fail.
3. **`device_commands` `'UNLOCK'` Check Constraint (`CRITICAL`)**: `01_schema.sql` restricts `command_type` to `('WAKE','SHUTDOWN','RESTART','SLEEP','HIBERNATE','LOCK','GET_STATUS')`. Dispatching `CommandTypes.Unlock` on PostgreSQL violates `device_commands_command_type_check`.

---

## 6. Next Steps & Authorization Status

- **Target Database Status**: **UNTOUCHED** (migration NOT applied to production or primary working DB).
- **Authorization Status**: **DEFERRED** pending remediation of the 3 EF Core/Npgsql blockers in Section 5.2 and confirmation of whether existing databases have `03_session_schema.sql` applied.
- **Phase 22**: **NOT STARTED** (remains on hold per directive).
