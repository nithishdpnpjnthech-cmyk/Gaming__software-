# 04 — Database & EF Core Audit

**Audit Date**: 2026-11-30  
**Scope**: `Scripts/Database/Scripts/*.sql`, `Scripts/Database/Seeds/02_seeds.sql`, `Backend/Data/GamingCafeDbContext.cs`, `Models/Entities.cs`, `Repositories/Repositories.cs`.
**Constraint Verified**: No migrations were executed and `01_schema.sql` was not modified.

---

## 1. Original 17 Infrastructure Tables (`Scripts/Database/Scripts/01_schema.sql`)

All 17 baseline infrastructure tables remain **100% preserved and unmodified** (`git diff -- Scripts/Database/Scripts/01_schema.sql` is empty):
`roles`, `permissions`, `users`, `user_roles`, `role_permissions`, `audit_logs`, `system_settings`, `devices`, `device_credentials`, `device_status`, `device_network_interfaces`, `device_heartbeats`, `device_connection_logs`, `agent_logs`, `device_commands`, `device_command_logs`, `security_events`.

### Infrastructure Schema vs Code Mismatch (Critical Runtime Bug)
- **Finding DB-01 (`CRITICAL`)**: `01_schema.sql` line 164 defines:
  ```sql
  command_type varchar(30) NOT NULL CHECK (command_type IN ('WAKE','SHUTDOWN','RESTART','SLEEP','HIBERNATE','LOCK','GET_STATUS'))
  ```
  However, `SystemConstants.cs` defines and `GamingSessionService.StartSessionAsync` / `ResumeSessionAsync` dispatch `CommandTypes.Unlock` (`"UNLOCK"`).
  - **Impact**: On real PostgreSQL, inserting `"UNLOCK"` into `device_commands` fails with `23514: violates check constraint "device_commands_command_type_check"`. This is masked by InMemory EF tests and swallowed by empty `catch { }` blocks in `Services.cs`.

---

## 2. Phase 21 Business Schema (`Scripts/Database/Scripts/04_business_session_schema.sql`)

Verified objects in `04_business_session_schema.sql`:
1. `customers` (Table) — `customer_code` UNIQUE, `created_at_utc`/`updated_at_utc` `TIMESTAMPTZ`.
2. `session_rates` (Table) — `NUMERIC(10, 2)`, partial unique index `uq_session_rates_default` (`WHERE is_default = true`), `chk_peak_hours_validity`.
3. `session_packages` (Table) — `duration_minutes > 0`, `price >= 0.00`.
4. `gaming_sessions` (Table) — `customer_id` nullable (guest support), rate/package/GST snapshots, `uq_gaming_session_device_composite (id, device_id)`, partial unique index `uq_single_active_session_per_device` (`WHERE session_status IN ('CREATED', 'ACTIVE', 'PAUSED')`).
5. `session_extension_requests` (Table) — Composite FK `(session_id, device_id) REFERENCES gaming_sessions(id, device_id)`, partial unique index `uq_single_pending_extension_per_session`.
6. `session_invoices` (Table) — `invoice_number` UNIQUE, `NUMERIC(10, 2)` money columns.
7. `session_payments` (Table) — `idempotency_key` UNIQUE, `chk_payment_sign` (negative refunds, positive payments), immutability trigger `trg_session_payments_immutability` blocking `DELETE` and non-`PENDING` `UPDATE`.
8. `session_transactions` (**View**) — Projects `session_payments` for backwards compatibility.
9. `session_events` (Table) — Append-only `BIGINT GENERATED ALWAYS AS IDENTITY` timeline with `JSONB` `event_data`.

---

## 3. EF Core Alignment & Critical Mismatches

| Check | Status | Evidence & Finding |
| :--- | :---: | :--- |
| **`session_transactions` View vs Table Conflict** | **CRITICAL MISMATCH** | `04_business_session_schema.sql` defines `session_transactions` as a `VIEW`. `GamingCafeDbContext.cs` line 630 maps `SessionTransaction` via `entity.ToTable("session_transactions")` (not `ToView`), and `GamingSessionService` calls `_sessionRepo.AddTransactionAsync(...)` on every session start, extension, discount, and cancellation. **Result**: Guaranteed `Npgsql.PostgresException` crash (`cannot insert into view "session_transactions"`) in PostgreSQL production. |
| **`device_commands` `UNLOCK` Check Constraint** | **CRITICAL MISMATCH** | `SystemConstants.CommandTypes.Unlock` is not in `01_schema.sql` `device_commands_command_type_check`. |
| **`session_invoices.invoice_status` vs `REFUNDED`** | **ALIGNED** | Both `04_business_session_schema.sql` and `Services.cs` use `'PAID'` and `'REFUNDED'`. |
| **Numeric Precision `(10, 2)`** | **ALIGNED** | All money columns use `NUMERIC(10, 2)` in SQL and `.HasPrecision(10, 2)` in `GamingCafeDbContext.cs`. |
| **UTC Timestamps** | **ALIGNED** | SQL uses `TIMESTAMPTZ` and EF Core configures `HasColumnType("timestamptz")` when `isNpgsql` is true. |
| **EF Core Migrations** | **MISSING** | `Backend/Migrations/` has **0 files**. Schema deployment relies solely on raw `.sql` scripts, which `Install-Server.ps1` only partially runs (`01_schema.sql` + `02_seeds.sql`, omitting `04_business_session_schema.sql`!). |
| **Legacy `03_session_schema.sql` Overlap** | **CONFLICT** | `03_session_schema.sql` creates `session_transactions` as a `TABLE`. Running `03` then `04` fails because `CREATE OR REPLACE VIEW` cannot replace an existing table. |
| **Postgres `inet` / `macaddr` Mapping** | **RISK** | `01_schema.sql` uses `inet`, `cidr`, `macaddr`, and `jsonb` (`DeviceStatus.LastIpAddress`, `DeviceNetworkInterface.MacAddress`, `AuditLog.Details`). `GamingCafeDbContext.cs` maps `LastIpAddress` and `MacAddress` as `string` without Npgsql value converters (`IPAddress` / `PhysicalAddress`) or explicit `HasColumnType` in some places — verified `HasColumnType("inet")` / `macaddr` IS set in lines 230–270? **Requires real PostgreSQL integration test** (never executed!). |

---

## 4. Rollback & Performance Review

- **Rollback Script (`04_business_session_schema_rollback.sql`)**: Cleanly drops `VIEW session_transactions` and all 8 Phase 21 business tables in reverse dependency order without touching the 17 infrastructure tables. Data-loss implication: irreversible loss of all session, invoice, payment, and customer records if run on a live database.
- **Performance / N+1 Risks**:
  - `DeviceTimeoutBackgroundService.cs` (lines 62–93) queries `DeviceConnectionLogs` individually inside a `foreach (var device in timedOutDevices)` loop (**N+1 query** every 5s when devices are offline).
  - `DeviceRepository.AddNetworkInterfacesAsync` loops over NICs issuing `FirstOrDefaultAsync` per NIC (**N+1** on every 5s heartbeat!).
  - `SessionTimerBackgroundService` calls `UpdateSessionAsync` per active session every 2 seconds (**N writes every 2s** just to update `elapsed_seconds`).
  - `device_heartbeats` has no partitioning or retention/pruning job (~1.7M rows/month for 10 PCs at 5s interval).
