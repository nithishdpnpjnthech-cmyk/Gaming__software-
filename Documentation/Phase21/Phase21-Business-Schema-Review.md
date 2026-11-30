# GCMS Phase 21 — Business Database Schema Review & Architectural Correction

## 1. Executive Summary & Purpose

The Gaming Cafe Management System (GCMS) utilizes a core 17-table infrastructure schema (`Database/Scripts/01_schema.sql`) that governs security, user authentication, role-based access control (RBAC), device lifecycle, hardware telemetry, command dispatch, and audit logging.

This document presents a comprehensive, production-grade architectural review of the proposed **Gaming Session Management Business Module**. It audits the legacy draft proposal (`03_session_schema.sql` and `SessionDatabase.md`), identifies 8 critical architectural and financial vulnerabilities, and defines corrected, immutable database specifications across **six modular business tables**.

> [!IMPORTANT]
> **Strict Infrastructure Schema Preservation**:
> The 17 infrastructure tables in `Database/Scripts/01_schema.sql` remain **100% authoritative and untouched**. No existing tables, columns, foreign keys, constraints, or indexes are modified. All business entities attach strictly via declarative foreign keys to `devices(id)` and `users(id)`.

---

## 2. Infrastructure Schema Boundary Audit

The 17 baseline infrastructure tables established in Phase 1-12 and verified in Phase 20:

| # | Infrastructure Table | Role in System | Business Module Linkage |
|---|---|---|---|
| 1 | `roles` | RBAC Role definitions | Indirect via `users` |
| 2 | `permissions` | Granular capability definitions | Indirect via `roles` |
| 3 | `users` | Admin and staff operator accounts | FK: `created_by_user_id`, `reviewed_by_user_id`, `processed_by_user_id` |
| 4 | `user_roles` | User-role assignment join table | Untouched |
| 5 | `role_permissions` | Role-permission join table | Untouched |
| 6 | `audit_logs` | Platform security & administrative audit | Untouched (Business module uses dedicated `session_events`) |
| 7 | `system_settings` | Global cafe operational configuration | Referenced for default tax rates & grace periods |
| 8 | `devices` | Physical Gaming PC registration | FK: `gaming_sessions.device_id` (`ON DELETE RESTRICT`) |
| 9 | `device_credentials` | X.509 device certificates | Untouched |
| 10 | `device_status` | Real-time presence & power state | Read-only presence checks during session initiation |
| 11 | `device_network_interfaces`| MAC, IP & Wake-on-LAN definitions | Untouched |
| 12 | `device_heartbeats` | Raw agent ping log | Untouched |
| 13 | `device_connection_logs` | Agent connect/disconnect history | Correlated with session disconnections |
| 14 | `agent_logs` | Structured agent diagnostics | Untouched |
| 15 | `device_commands` | Asynchronous agent command queue | Untouched |
| 16 | `device_command_logs` | Command lifecycle tracking | Untouched |
| 17 | `security_events` | Intrusion, tampering, auth failures | Untouched |

---

## 3. Audit of Draft Business Schema: Findings & Corrections

A forensic review of `Database/Scripts/03_session_schema.sql` revealed eight critical deficiencies that would compromise financial integrity, billing accuracy, and system concurrency:

### 3.1 [VULN-01] Missing Rate Linkage & Mutable Historical Billing
- **Finding in Draft**: `gaming_sessions` had no `rate_id` foreign key. It stored only calculated monetary totals (`base_amount`, `total_amount`). If an operator edited `session_rates` (e.g., increased hourly rate from ₹60 to ₹80), historical reporting had no way to identify which rate tier applied. Furthermore, any recalculation on past sessions would alter financial history.
- **Correction**: 
  - Add `rate_id UUID REFERENCES session_rates(id) ON DELETE SET NULL`.
  - Add immutable snapshot fields directly to `gaming_sessions`:
    - `applied_rate_name VARCHAR(100) NOT NULL`
    - `applied_hourly_rate NUMERIC(10, 2) NOT NULL`
  - When an admin updates `session_rates`, historical sessions remain anchored to their immutable snapshot values.

### 3.2 [VULN-02] Vulnerable Package Association without Configuration Snapshots
- **Finding in Draft**: `gaming_sessions` referenced `package_id UUID REFERENCES session_packages(id) ON DELETE SET NULL`, but stored no snapshot of the package name, duration, or price at the moment of purchase. If an admin later modified the 3-hour pass price or deleted a legacy package, historical invoices and accounting records became corrupted.
- **Correction**:
  - Retain `package_id UUID REFERENCES session_packages(id) ON DELETE SET NULL`.
  - Add immutable package snapshot fields to `gaming_sessions`:
    - `package_name_snapshot VARCHAR(100)`
    - `package_duration_minutes_snapshot INT`
    - `package_price_snapshot NUMERIC(10, 2)`

### 3.3 [VULN-03] Catastrophic Cascade Delete on Financial Transactions
- **Finding in Draft**: `session_transactions` defined:
  `session_id UUID NOT NULL REFERENCES gaming_sessions(id) ON DELETE CASCADE`
  In any accounting or financial software, `ON DELETE CASCADE` on payments is a catastrophic violation of financial audit regulations. If a test session or cancelled session was deleted, all ledger transactions and payment records would be permanently erased.
- **Correction**:
  - Replace `ON DELETE CASCADE` with `ON DELETE RESTRICT` on `session_transactions.session_id`.
  - Enforce financial ledger append-only immutability. Sessions with associated transactions cannot be deleted. Adjustments and refunds are recorded as new transaction entries.

### 3.4 [VULN-04] Extension Request Device Mismatch & Stale State Vulnerability
- **Finding in Draft**: `session_extension_requests` contained separate `session_id` and `device_id` columns, but lacked a composite constraint ensuring that `device_id` matched the station allocated to that `session_id`. A rogue client or corrupted request could request an extension for Session A on Device B. Furthermore, extensions could be submitted for COMPLETED, CANCELLED, or TERMINATED sessions.
- **Correction**:
  - Introduce a composite unique constraint on `gaming_sessions(id, device_id)` and a composite foreign key on `session_extension_requests(session_id, device_id) REFERENCES gaming_sessions(id, device_id) ON DELETE RESTRICT`.
  - Add a partial unique index ensuring that **only ONE pending extension request** can exist per session:
    `CREATE UNIQUE INDEX uq_single_pending_extension ON session_extension_requests(session_id) WHERE request_status = 'PENDING';`

### 3.5 [VULN-05] Missing Idempotency Key in Financial Transactions
- **Finding in Draft**: `session_transactions` lacked an idempotency key. In retail gaming cafes with unstable WiFi or impatient customers double-clicking "Pay via UPI", duplicate transaction records could easily be inserted.
- **Correction**:
  - Add `idempotency_key VARCHAR(128) NOT NULL UNIQUE`.
  - The API layer generates or accepts a client-provided UUID/Hash for each payment operation. Retried network calls with the same key safely return the original transaction without double-charging.

### 3.6 [VULN-06] Inadequate Database Validation & Unconstrained Monetary Amounts
- **Finding in Draft**: `amount` in `session_transactions` was unconstrained (allowing zero amounts). `gaming_sessions` lacked explicit check constraints preventing negative durations, inverted timestamps (`end_time < start_time`), or negative discount amounts exceeding base amounts.
- **Correction**:
  - Add comprehensive SQL `CHECK` constraints on all monetary amounts, status strings, timestamps, and duration fields across all tables.

### 3.7 [VULN-07] Lack of Dedicated Session Lifecycle Event Auditing
- **Finding in Draft**: Session state transitions (Created -> Active -> Paused -> Resumed -> Extended -> Completed) were only recorded as mutable updates on the `gaming_sessions` row. There was no timeline history for customer disputes (e.g., customer claiming "The system paused my PC for 20 minutes without my consent").
- **Correction**:
  - Introduce a **sixth business table**: `session_events`.
  - Append-only event store capturing every state change, actor (Admin vs System vs Client), elapsed time, and metadata.

### 3.8 [VULN-08] Infeasible Windows Session 0 / LockWorkStation Architecture
- **Finding in Draft**: The draft assumed that calling the Windows API `LockWorkStation()` could be paired with a programmatic "Unlock" command sent from the backend.
  - Windows API reality: `LockWorkStation()` triggers `LogonUI.exe`. Windows **provides NO programmatic API to unlock an active Windows lock screen** without entering physical user credentials.
  - Windows Service reality: Windows Services run in **Session 0** (isolated). They cannot display UI or receive keyboard/mouse input from Session 1 (the interactive gaming user desktop).
- **Correction**:
  - Adopt a **Dual-Process Architecture**:
    1. `GamingCafe.ClientAgent` (Windows Service in Session 0) manages network, SignalR WSS, and backend commands.
    2. `GamingCafe.LockScreen` (WPF Companion Process in Session 1) runs in the interactive user desktop context, presenting a top-most full-screen kiosk lock interface with low-level keyboard hooks.
    3. Communication occurs over an authenticated, secure local Named Pipe.

---

## 4. Corrected Six-Table Business Schema Specification

```mermaid
erDiagram
    devices ||--o{ gaming_sessions : "allocated to"
    users ||--o{ gaming_sessions : "created by"
    session_rates ||--o{ gaming_sessions : "applied rate"
    session_packages ||--o{ gaming_sessions : "purchased package"
    gaming_sessions ||--o{ session_extension_requests : "requests"
    gaming_sessions ||--o{ session_transactions : "financial ledger"
    gaming_sessions ||--o{ session_events : "lifecycle history"
    users ||--o{ session_extension_requests : "reviewed by"
    users ||--o{ session_transactions : "processed by"
    users ||--o{ session_events : "triggered by"
```

### 4.1 Table 1: `session_rates` (Pricing Tiers)
Stores configurable rate profiles for standard, weekend, and peak-hour hourly gaming.

```sql
CREATE TABLE IF NOT EXISTS session_rates (
    id UUID PRIMARY KEY DEFAULT gen_random_uuid(),
    name VARCHAR(100) NOT NULL,
    description TEXT,
    hourly_rate NUMERIC(10, 2) NOT NULL CHECK (hourly_rate >= 0.00),
    weekend_rate NUMERIC(10, 2) CHECK (weekend_rate IS NULL OR weekend_rate >= 0.00),
    peak_rate NUMERIC(10, 2) CHECK (peak_rate IS NULL OR peak_rate >= 0.00),
    peak_start_hour INT CHECK (peak_start_hour IS NULL OR (peak_start_hour BETWEEN 0 AND 23)),
    peak_end_hour INT CHECK (peak_end_hour IS NULL OR (peak_end_hour BETWEEN 0 AND 23)),
    is_active BOOLEAN NOT NULL DEFAULT true,
    is_default BOOLEAN NOT NULL DEFAULT false,
    created_at TIMESTAMPTZ NOT NULL DEFAULT NOW(),
    updated_at TIMESTAMPTZ NOT NULL DEFAULT NOW(),
    CONSTRAINT chk_peak_hours CHECK (
        (peak_start_hour IS NULL AND peak_end_hour IS NULL AND peak_rate IS NULL) OR
        (peak_start_hour IS NOT NULL AND peak_end_hour IS NOT NULL AND peak_rate IS NOT NULL)
    )
);

CREATE UNIQUE INDEX IF NOT EXISTS uq_session_rates_default 
ON session_rates(is_default) WHERE is_default = true;
```

### 4.2 Table 2: `session_packages` (Prepaid Bulk Packages)
Defines promotional prepaid bundles (e.g., 2hr pass, 5hr pass) with fixed duration and discounted flat pricing.

```sql
CREATE TABLE IF NOT EXISTS session_packages (
    id UUID PRIMARY KEY DEFAULT gen_random_uuid(),
    name VARCHAR(100) NOT NULL,
    description TEXT,
    duration_minutes INT NOT NULL CHECK (duration_minutes > 0),
    price NUMERIC(10, 2) NOT NULL CHECK (price >= 0.00),
    is_active BOOLEAN NOT NULL DEFAULT true,
    sort_order INT NOT NULL DEFAULT 0,
    created_at TIMESTAMPTZ NOT NULL DEFAULT NOW(),
    updated_at TIMESTAMPTZ NOT NULL DEFAULT NOW()
);

CREATE INDEX IF NOT EXISTS idx_session_packages_active 
ON session_packages(is_active, sort_order);
```

### 4.3 Table 3: `gaming_sessions` (Core State & Financial Summary)
The central operational entity representing an allocated gaming station booking.

```sql
CREATE TABLE IF NOT EXISTS gaming_sessions (
    id UUID PRIMARY KEY DEFAULT gen_random_uuid(),
    device_id UUID NOT NULL REFERENCES devices(id) ON DELETE RESTRICT,
    customer_name VARCHAR(100) NOT NULL,
    customer_phone VARCHAR(20),
    session_status VARCHAR(30) NOT NULL DEFAULT 'CREATED' 
        CHECK (session_status IN ('CREATED', 'ACTIVE', 'PAUSED', 'COMPLETED', 'CANCELLED', 'TERMINATED')),
    pricing_type VARCHAR(30) NOT NULL DEFAULT 'HOURLY' 
        CHECK (pricing_type IN ('HOURLY', 'PACKAGE', 'CUSTOM')),
    
    -- Rate configuration & immutable snapshot
    rate_id UUID REFERENCES session_rates(id) ON DELETE SET NULL,
    applied_rate_name VARCHAR(100) NOT NULL,
    applied_hourly_rate NUMERIC(10, 2) NOT NULL CHECK (applied_hourly_rate >= 0.00),

    -- Package configuration & immutable snapshot
    package_id UUID REFERENCES session_packages(id) ON DELETE SET NULL,
    package_name_snapshot VARCHAR(100),
    package_duration_minutes_snapshot INT CHECK (package_duration_minutes_snapshot IS NULL OR package_duration_minutes_snapshot > 0),
    package_price_snapshot NUMERIC(10, 2) CHECK (package_price_snapshot IS NULL OR package_price_snapshot >= 0.00),

    -- Duration & Time Tracking (Server Authoritative)
    allocated_duration_minutes INT NOT NULL CHECK (allocated_duration_minutes > 0),
    elapsed_seconds INT NOT NULL DEFAULT 0 CHECK (elapsed_seconds >= 0),
    start_time_utc TIMESTAMPTZ,
    end_time_utc TIMESTAMPTZ,
    actual_end_time_utc TIMESTAMPTZ,
    paused_at_utc TIMESTAMPTZ,
    total_paused_seconds INT NOT NULL DEFAULT 0 CHECK (total_paused_seconds >= 0),

    -- Financial Totals
    base_amount NUMERIC(10, 2) NOT NULL DEFAULT 0.00 CHECK (base_amount >= 0.00),
    discount_amount NUMERIC(10, 2) NOT NULL DEFAULT 0.00 CHECK (discount_amount >= 0.00),
    tax_amount NUMERIC(10, 2) NOT NULL DEFAULT 0.00 CHECK (tax_amount >= 0.00),
    total_amount NUMERIC(10, 2) NOT NULL DEFAULT 0.00 CHECK (total_amount >= 0.00),
    
    payment_status VARCHAR(30) NOT NULL DEFAULT 'PENDING' 
        CHECK (payment_status IN ('PENDING', 'PAID', 'PARTIALLY_PAID', 'REFUNDED')),
    payment_method VARCHAR(30) NOT NULL DEFAULT 'CASH' 
        CHECK (payment_method IN ('CASH', 'UPI', 'CARD', 'WALLET', 'SPLIT')),

    created_by_user_id UUID REFERENCES users(id) ON DELETE SET NULL,
    notes TEXT,
    created_at TIMESTAMPTZ NOT NULL DEFAULT NOW(),
    updated_at TIMESTAMPTZ NOT NULL DEFAULT NOW(),

    -- Constraints
    CONSTRAINT uq_gaming_session_device_composite UNIQUE (id, device_id),
    CONSTRAINT chk_discount_not_exceed_base CHECK (discount_amount <= base_amount),
    CONSTRAINT chk_end_after_start CHECK (end_time_utc IS NULL OR start_time_utc IS NULL OR end_time_utc >= start_time_utc),
    CONSTRAINT chk_actual_end_after_start CHECK (actual_end_time_utc IS NULL OR start_time_utc IS NULL OR actual_end_time_utc >= start_time_utc)
);

-- Partial unique index ensuring zero overlapping active sessions on any PC
CREATE UNIQUE INDEX IF NOT EXISTS uq_single_active_session_per_device 
ON gaming_sessions(device_id) 
WHERE session_status IN ('CREATED', 'ACTIVE', 'PAUSED');

CREATE INDEX IF NOT EXISTS idx_gaming_sessions_device_status 
ON gaming_sessions(device_id, session_status);

CREATE INDEX IF NOT EXISTS idx_gaming_sessions_status_end_time 
ON gaming_sessions(session_status, end_time_utc) 
WHERE session_status = 'ACTIVE';

CREATE INDEX IF NOT EXISTS idx_gaming_sessions_created_at 
ON gaming_sessions(created_at DESC);
```

### 4.4 Table 4: `session_extension_requests` (Customer Time Extensions)
Tracks customer-initiated requests from the client workstation for additional gaming time.

```sql
CREATE TABLE IF NOT EXISTS session_extension_requests (
    id UUID PRIMARY KEY DEFAULT gen_random_uuid(),
    session_id UUID NOT NULL,
    device_id UUID NOT NULL,
    requested_duration_minutes INT NOT NULL CHECK (requested_duration_minutes > 0),
    calculated_amount NUMERIC(10, 2) NOT NULL DEFAULT 0.00 CHECK (calculated_amount >= 0.00),
    request_status VARCHAR(30) NOT NULL DEFAULT 'PENDING' 
        CHECK (request_status IN ('PENDING', 'APPROVED', 'REJECTED', 'EXPIRED', 'CANCELLED')),
    admin_notes TEXT,
    reviewed_by_user_id UUID REFERENCES users(id) ON DELETE SET NULL,
    requested_at TIMESTAMPTZ NOT NULL DEFAULT NOW(),
    reviewed_at TIMESTAMPTZ,

    -- Foreign keys with composite integrity ensuring device_id matches the session
    CONSTRAINT fk_session_extension_session_device 
        FOREIGN KEY (session_id, device_id) 
        REFERENCES gaming_sessions(id, device_id) 
        ON DELETE RESTRICT,
    CONSTRAINT chk_reviewed_after_requested CHECK (reviewed_at IS NULL OR reviewed_at >= requested_at)
);

-- Prevent duplicate pending requests for the same session
CREATE UNIQUE INDEX IF NOT EXISTS uq_single_pending_extension_per_session 
ON session_extension_requests(session_id) 
WHERE request_status = 'PENDING';

CREATE INDEX IF NOT EXISTS idx_session_extensions_status_time 
ON session_extension_requests(request_status, requested_at DESC);
```

### 4.5 Table 5: `session_transactions` (Immutable Financial Ledger)
Append-only accounting ledger recording all payment inflows, extension charges, adjustments, and refunds.

```sql
CREATE TABLE IF NOT EXISTS session_transactions (
    id UUID PRIMARY KEY DEFAULT gen_random_uuid(),
    session_id UUID NOT NULL REFERENCES gaming_sessions(id) ON DELETE RESTRICT,
    transaction_type VARCHAR(30) NOT NULL 
        CHECK (transaction_type IN ('INITIAL_PAYMENT', 'EXTENSION_PAYMENT', 'ADJUSTMENT', 'REFUND')),
    amount NUMERIC(10, 2) NOT NULL CHECK (amount <> 0.00),
    currency VARCHAR(10) NOT NULL DEFAULT 'INR',
    payment_status VARCHAR(30) NOT NULL DEFAULT 'PAID' 
        CHECK (payment_status IN ('PENDING', 'PAID', 'FAILED', 'REFUNDED')),
    payment_method VARCHAR(30) NOT NULL DEFAULT 'CASH' 
        CHECK (payment_method IN ('CASH', 'UPI', 'CARD', 'WALLET')),
    reference_id VARCHAR(100),
    idempotency_key VARCHAR(128) NOT NULL UNIQUE,
    processed_by_user_id UUID REFERENCES users(id) ON DELETE SET NULL,
    notes TEXT,
    created_at TIMESTAMPTZ NOT NULL DEFAULT NOW(),

    -- Sign convention constraint
    CONSTRAINT chk_transaction_sign CHECK (
        (transaction_type IN ('INITIAL_PAYMENT', 'EXTENSION_PAYMENT') AND amount > 0.00) OR
        (transaction_type = 'REFUND' AND amount < 0.00) OR
        (transaction_type = 'ADJUSTMENT') -- Adjustments can be debit (+) or credit (-)
    )
);

CREATE INDEX IF NOT EXISTS idx_session_transactions_session 
ON session_transactions(session_id, created_at DESC);

CREATE INDEX IF NOT EXISTS idx_session_transactions_status_created 
ON session_transactions(payment_status, created_at DESC);
```

### 4.6 Table 6: `session_events` (Session Lifecycle Event Sourcing)
Append-only event log recording every state transition, lock action, extension, pause, and resumption.

```sql
CREATE TABLE IF NOT EXISTS session_events (
    id BIGINT GENERATED ALWAYS AS IDENTITY PRIMARY KEY,
    session_id UUID NOT NULL REFERENCES gaming_sessions(id) ON DELETE RESTRICT,
    device_id UUID NOT NULL REFERENCES devices(id) ON DELETE RESTRICT,
    event_type VARCHAR(50) NOT NULL CHECK (event_type IN (
        'SESSION_CREATED',
        'SESSION_PAID',
        'SESSION_STARTED',
        'SESSION_PAUSED',
        'SESSION_RESUMED',
        'EXTENSION_REQUESTED',
        'EXTENSION_APPROVED',
        'EXTENSION_REJECTED',
        'WARNING_15MIN_ISSUED',
        'WARNING_5MIN_ISSUED',
        'SESSION_EXPIRED',
        'SESSION_TERMINATED',
        'SESSION_CANCELLED',
        'CLIENT_DISCONNECTED',
        'CLIENT_RECONNECTED',
        'STATION_LOCKED',
        'STATION_UNLOCKED'
    )),
    elapsed_seconds_at_event INT NOT NULL DEFAULT 0 CHECK (elapsed_seconds_at_event >= 0),
    remaining_seconds_at_event INT NOT NULL DEFAULT 0 CHECK (remaining_seconds_at_event >= 0),
    triggered_by_user_id UUID REFERENCES users(id) ON DELETE SET NULL,
    actor_type VARCHAR(20) NOT NULL DEFAULT 'SYSTEM' CHECK (actor_type IN ('ADMIN', 'CUSTOMER', 'AGENT', 'SYSTEM')),
    event_data JSONB,
    occurred_at TIMESTAMPTZ NOT NULL DEFAULT NOW()
);

CREATE INDEX IF NOT EXISTS idx_session_events_session_timeline 
ON session_events(session_id, occurred_at ASC);

CREATE INDEX IF NOT EXISTS idx_session_events_device_time 
ON session_events(device_id, occurred_at DESC);
```

---

## 5. Concurrency Control & Overlap Prevention

### 5.1 Partial Unique Index Guarantee
To eliminate the possibility of double-booking a physical PC, the PostgreSQL engine enforces:
```sql
CREATE UNIQUE INDEX uq_single_active_session_per_device 
ON gaming_sessions(device_id) 
WHERE session_status IN ('CREATED', 'ACTIVE', 'PAUSED');
```

### 5.2 Concurrent Administrator Race Condition Proof
Consider Admin Alice (Desk 1) and Admin Bob (Desk 2) attempting to book Station `PC-05` at the exact same millisecond:

```mermaid
sequenceDiagram
    autonumber
    actor Alice as Admin Alice (Desk 1)
    actor Bob as Admin Bob (Desk 2)
    participant API as GCMS Backend API
    participant DB as PostgreSQL Database

    Alice->>API: POST /api/sessions (PC-05, 60m)
    Bob->>API: POST /api/sessions (PC-05, 120m)
    
    API->>DB: BEGIN TX 101 (Alice)
    API->>DB: BEGIN TX 102 (Bob)

    Note over DB: Both execute row check & insert
    DB->>DB: TX 101: INSERT INTO gaming_sessions (device_id: PC-05, status: 'CREATED')...
    Note over DB: TX 101 succeeds and acquires unique index entry
    
    DB->>DB: TX 102: INSERT INTO gaming_sessions (device_id: PC-05, status: 'CREATED')...
    Note over DB: TX 102 BLOCKS waiting for TX 101 to commit/abort

    API->>DB: COMMIT TX 101
    Note over DB: TX 101 Committed! Index entry finalized.

    Note over DB: TX 102 unblocks and raises SQLSTATE 23505 (unique_violation)
    DB-->>API: Error: duplicate key value violates unique constraint "uq_single_active_session_per_device"
    API->>DB: ROLLBACK TX 102

    API-->>Alice: 201 Created (Session #101 Active)
    API-->>Bob: 409 Conflict ("Station PC-05 already has an active session.")
```

---

## 6. Migration Execution & Zero-Downtime Rollback Plan

### 6.1 Forward Migration Plan
1. **Prerequisite Check**: Validate PostgreSQL 14+ engine. Ensure `devices` and `users` tables exist and contain required primary keys.
2. **Execution Script**: `Database/Scripts/03_business_session_schema.sql`.
3. **Transaction Safety**: All DDL commands execute wrapped inside an atomic `BEGIN; ... COMMIT;` block. If any syntax error, constraint conflict, or permission failure occurs, the database rolls back cleanly.
4. **Initial Seed**: Insert default rate tier (`Standard Gaming`) and standard packages (`1 Hour`, `2 Hours`, `3 Hours`, `5 Hours`).

### 6.2 Rollback Strategy
If Phase 21 database extensions must be uninstalled during staging:
```sql
BEGIN;
DROP TABLE IF EXISTS session_events CASCADE;
DROP TABLE IF EXISTS session_transactions CASCADE;
DROP TABLE IF EXISTS session_extension_requests CASCADE;
DROP TABLE IF EXISTS gaming_sessions CASCADE;
DROP TABLE IF EXISTS session_packages CASCADE;
DROP TABLE IF EXISTS session_rates CASCADE;
COMMIT;
```
> [!NOTE]
> Executing this rollback leaves the underlying 17 infrastructure tables completely untouched, functioning, and uncorrupted.

---

## 7. Open Decisions Requiring Architectural Approval

| # | Topic | Recommendation | Alternative Option | Impact |
|---|---|---|---|---|
| 1 | **Grace Period Upon Expiry** | 5 minutes grace period before forced lock. | Immediate hard lock at `00:00:00`. | Immediate lock may disrupt online competitive matches (e.g. ranked CS2/Valorant). |
| 2 | **Unused Time on Early Termination** | Prorated wallet credit or cash refund. | Non-refundable ("Use it or lose it"). | Customer satisfaction vs cafe revenue protection. |
| 3 | **Tax Model** | Tax-Inclusive pricing (e.g. ₹60 total includes 18% GST). | Tax-Exclusive pricing (e.g. ₹60 + ₹10.80 GST = ₹70.80). | Cash handling: Tax-inclusive eliminates awkward coin change in Indian cafes. |
