# GCMS Phase 21 — Business Database Entity-Relationship Diagram & Data Dictionary

## 1. Complete System Entity-Relationship Diagram

The following Mermaid diagram visualizes the complete database architecture, illustrating how the six Phase 21 Business Module tables integrate seamlessly with the authoritative 17-table infrastructure schema via `devices(id)` and `users(id)`.

```mermaid
erDiagram
    devices {
        uuid id PK
        varchar device_code UK
        varchar display_name
        varchar registration_status
    }

    users {
        uuid id PK
        varchar username UK
        varchar email UK
        boolean is_active
    }

    session_rates {
        uuid id PK
        varchar name
        numeric hourly_rate
        numeric weekend_rate
        numeric peak_rate
        int peak_start_hour
        int peak_end_hour
        boolean is_active
        boolean is_default
        timestamptz created_at
        timestamptz updated_at
    }

    session_packages {
        uuid id PK
        varchar name
        text description
        int duration_minutes
        numeric price
        boolean is_active
        int sort_order
        timestamptz created_at
        timestamptz updated_at
    }

    gaming_sessions {
        uuid id PK
        uuid device_id FK
        varchar customer_name
        varchar customer_phone
        varchar session_status
        varchar pricing_type
        uuid rate_id FK
        varchar applied_rate_name
        numeric applied_hourly_rate
        uuid package_id FK
        varchar package_name_snapshot
        int package_duration_minutes_snapshot
        numeric package_price_snapshot
        int allocated_duration_minutes
        int elapsed_seconds
        timestamptz start_time_utc
        timestamptz end_time_utc
        timestamptz actual_end_time_utc
        timestamptz paused_at_utc
        int total_paused_seconds
        numeric base_amount
        numeric discount_amount
        numeric tax_amount
        numeric total_amount
        varchar payment_status
        varchar payment_method
        uuid created_by_user_id FK
        text notes
        timestamptz created_at
        timestamptz updated_at
    }

    session_extension_requests {
        uuid id PK
        uuid session_id FK
        uuid device_id FK
        int requested_duration_minutes
        numeric calculated_amount
        varchar request_status
        text admin_notes
        uuid reviewed_by_user_id FK
        timestamptz requested_at
        timestamptz reviewed_at
    }

    session_transactions {
        uuid id PK
        uuid session_id FK
        varchar transaction_type
        numeric amount
        varchar currency
        varchar payment_status
        varchar payment_method
        varchar reference_id
        varchar idempotency_key UK
        uuid processed_by_user_id FK
        text notes
        timestamptz created_at
    }

    session_events {
        bigint id PK
        uuid session_id FK
        uuid device_id FK
        varchar event_type
        int elapsed_seconds_at_event
        int remaining_seconds_at_event
        uuid triggered_by_user_id FK
        varchar actor_type
        jsonb event_data
        timestamptz occurred_at
    }

    devices ||--o{ gaming_sessions : "hosts"
    users ||--o{ gaming_sessions : "creates"
    session_rates |o--o{ gaming_sessions : "applied to"
    session_packages |o--o{ gaming_sessions : "purchased in"
    gaming_sessions ||--o{ session_extension_requests : "receives"
    devices ||--o{ session_extension_requests : "originates from"
    users |o--o{ session_extension_requests : "reviews"
    gaming_sessions ||--o{ session_transactions : "generates financial entries"
    users |o--o{ session_transactions : "processes payments"
    gaming_sessions ||--o{ session_events : "emits lifecycle events"
    devices ||--o{ session_events : "associated PC"
    users |o--o{ session_events : "acted by"
```

---

## 2. Comprehensive Data Dictionary

### 2.1 Table: `session_rates`
Defines operational pricing rules for standard, weekend, and peak-hour hourly gaming.

| Column | Type | Nullable | Default | Constraints | Description |
|---|---|---|---|---|---|
| `id` | `UUID` | No | `gen_random_uuid()` | `PRIMARY KEY` | Unique identifier for rate tier. |
| `name` | `VARCHAR(100)` | No | - | - | Descriptive name (e.g., 'Standard Gaming', 'VIP Lounge Rate'). |
| `description` | `TEXT` | Yes | `NULL` | - | Operator notes on rate eligibility. |
| `hourly_rate` | `NUMERIC(10, 2)` | No | - | `>= 0.00` | Base hourly rate during standard weekday hours. |
| `weekend_rate` | `NUMERIC(10, 2)` | Yes | `NULL` | `>= 0.00` | Surcharge rate applicable on Saturdays and Sundays. |
| `peak_rate` | `NUMERIC(10, 2)` | Yes | `NULL` | `>= 0.00` | Hourly rate applicable during peak cafe rush hours. |
| `peak_start_hour` | `INT` | Yes | `NULL` | `0` to `23` | Hour of day (24h format, Cafe Local Time) peak starts. |
| `peak_end_hour` | `INT` | Yes | `NULL` | `0` to `23` | Hour of day (24h format, Cafe Local Time) peak ends. |
| `is_active` | `BOOLEAN` | No | `true` | - | Flag indicating whether this rate tier is selectable. |
| `is_default` | `BOOLEAN` | No | `false` | Unique (`true`) | System fallback default rate tier. |
| `created_at` | `TIMESTAMPTZ` | No | `NOW()` | - | Audit timestamp of creation. |
| `updated_at` | `TIMESTAMPTZ` | No | `NOW()` | - | Audit timestamp of last update. |

### 2.2 Table: `session_packages`
Configurable bulk prepaid passes offering flat discounted rates for fixed durations.

| Column | Type | Nullable | Default | Constraints | Description |
|---|---|---|---|---|---|
| `id` | `UUID` | No | `gen_random_uuid()` | `PRIMARY KEY` | Unique package identifier. |
| `name` | `VARCHAR(100)` | No | - | - | Package name (e.g., '1 Hour Quick Play', 'Night Owl 5hr'). |
| `description` | `TEXT` | Yes | `NULL` | - | Customer-facing marketing description. |
| `duration_minutes` | `INT` | No | - | `> 0` | Total granted gaming duration in minutes. |
| `price` | `NUMERIC(10, 2)` | No | - | `>= 0.00` | Flat upfront price in INR. |
| `is_active` | `BOOLEAN` | No | `true` | - | Active for new session purchases. |
| `sort_order` | `INT` | No | `0` | - | Display order in the Admin Dashboard booking UI. |
| `created_at` | `TIMESTAMPTZ` | No | `NOW()` | - | Audit timestamp of creation. |
| `updated_at` | `TIMESTAMPTZ` | No | `NOW()` | - | Audit timestamp of modification. |

### 2.3 Table: `gaming_sessions`
Core stateful entity tracking allocated PC time, customer identity, timer status, and billing summaries.

| Column | Type | Nullable | Default | Constraints | Description |
|---|---|---|---|---|---|
| `id` | `UUID` | No | `gen_random_uuid()` | `PRIMARY KEY` | Unique session identifier. |
| `device_id` | `UUID` | No | - | `FK -> devices(id) ON DELETE RESTRICT` | Target physical Gaming PC. |
| `customer_name` | `VARCHAR(100)` | No | - | - | Name of customer or guest. |
| `customer_phone` | `VARCHAR(20)` | Yes | `NULL` | - | Mobile number for SMS/WhatsApp receipt & verification. |
| `session_status` | `VARCHAR(30)` | No | `'CREATED'` | Status enum check | `CREATED`, `ACTIVE`, `PAUSED`, `COMPLETED`, `CANCELLED`, `TERMINATED`. |
| `pricing_type` | `VARCHAR(30)` | No | `'HOURLY'` | Type enum check | `HOURLY`, `PACKAGE`, `CUSTOM`. |
| `rate_id` | `UUID` | Yes | `NULL` | `FK -> session_rates(id) ON DELETE SET NULL` | Reference to parent rate definition. |
| `applied_rate_name` | `VARCHAR(100)` | No | - | - | Immutable snapshot of rate name at creation. |
| `applied_hourly_rate` | `NUMERIC(10, 2)` | No | - | `>= 0.00` | Immutable snapshot of base hourly rate. |
| `package_id` | `UUID` | Yes | `NULL` | `FK -> session_packages(id) ON DELETE SET NULL` | Reference to parent package definition. |
| `package_name_snapshot` | `VARCHAR(100)` | Yes | `NULL` | - | Immutable snapshot of package name. |
| `package_duration_minutes_snapshot` | `INT` | Yes | `NULL` | `> 0` | Immutable snapshot of package duration. |
| `package_price_snapshot` | `NUMERIC(10, 2)` | Yes | `NULL` | `>= 0.00` | Immutable snapshot of package price. |
| `allocated_duration_minutes` | `INT` | No | - | `> 0` | Total granted playtime including approved extensions. |
| `elapsed_seconds` | `INT` | No | `0` | `>= 0` | Total seconds of active play consumed. |
| `start_time_utc` | `TIMESTAMPTZ` | Yes | `NULL` | - | Server timestamp when session was activated/unlocked. |
| `end_time_utc` | `TIMESTAMPTZ` | Yes | `NULL` | `>= start_time_utc` | Authoritative server expiry timestamp. |
| `actual_end_time_utc` | `TIMESTAMPTZ` | Yes | `NULL` | `>= start_time_utc` | Actual timestamp when session was concluded/locked. |
| `paused_at_utc` | `TIMESTAMPTZ` | Yes | `NULL` | - | Timestamp when current pause started (NULL if active). |
| `total_paused_seconds` | `INT` | No | `0` | `>= 0` | Cumulative seconds spent in PAUSED state. |
| `base_amount` | `NUMERIC(10, 2)` | No | `0.00` | `>= 0.00` | Gross calculated fee before discounts and taxes. |
| `discount_amount` | `NUMERIC(10, 2)` | No | `0.00` | `<= base_amount` | Promotional discount applied. |
| `tax_amount` | `NUMERIC(10, 2)` | No | `0.00` | `>= 0.00` | GST or local sales tax component. |
| `total_amount` | `NUMERIC(10, 2)` | No | `0.00` | `>= 0.00` | Net payable amount (`base - discount + tax`). |
| `payment_status` | `VARCHAR(30)` | No | `'PENDING'` | Payment enum check | `PENDING`, `PAID`, `PARTIALLY_PAID`, `REFUNDED`. |
| `payment_method` | `VARCHAR(30)` | No | `'CASH'` | Method enum check | `CASH`, `UPI`, `CARD`, `WALLET`, `SPLIT`. |
| `created_by_user_id` | `UUID` | Yes | `NULL` | `FK -> users(id) ON DELETE SET NULL` | Staff member who initiated the session booking. |
| `notes` | `TEXT` | Yes | `NULL` | - | Operator notes or customer requests. |
| `created_at` | `TIMESTAMPTZ` | No | `NOW()` | - | Session creation timestamp. |
| `updated_at` | `TIMESTAMPTZ` | No | `NOW()` | - | Session last update timestamp. |

### 2.4 Table: `session_extension_requests`
Customer-initiated time extension requests dispatched from the Client Agent lockscreen/HUD.

| Column | Type | Nullable | Default | Constraints | Description |
|---|---|---|---|---|---|
| `id` | `UUID` | No | `gen_random_uuid()` | `PRIMARY KEY` | Unique request identifier. |
| `session_id` | `UUID` | No | - | `FK -> gaming_sessions(id)` | Target gaming session. |
| `device_id` | `UUID` | No | - | Composite FK with `session_id` | Gaming station requesting extension. |
| `requested_duration_minutes` | `INT` | No | - | `> 0` | Requested additional minutes (e.g., 30, 60). |
| `calculated_amount` | `NUMERIC(10, 2)` | No | `0.00` | `>= 0.00` | Prorated price for additional time. |
| `request_status` | `VARCHAR(30)` | No | `'PENDING'` | Status enum check | `PENDING`, `APPROVED`, `REJECTED`, `EXPIRED`, `CANCELLED`. |
| `admin_notes` | `TEXT` | Yes | `NULL` | - | Reason for approval/rejection. |
| `reviewed_by_user_id` | `UUID` | Yes | `NULL` | `FK -> users(id) ON DELETE SET NULL` | Staff member who acted on the request. |
| `requested_at` | `TIMESTAMPTZ` | No | `NOW()` | - | Timestamp request was submitted. |
| `reviewed_at` | `TIMESTAMPTZ` | Yes | `NULL` | `>= requested_at` | Timestamp request was approved or rejected. |

### 2.5 Table: `session_transactions`
Immutable, append-only financial ledger of payments, charges, and refunds.

| Column | Type | Nullable | Default | Constraints | Description |
|---|---|---|---|---|---|
| `id` | `UUID` | No | `gen_random_uuid()` | `PRIMARY KEY` | Unique transaction record identifier. |
| `session_id` | `UUID` | No | - | `FK -> gaming_sessions(id) ON DELETE RESTRICT` | Associated session. |
| `transaction_type` | `VARCHAR(30)` | No | - | Type enum check | `INITIAL_PAYMENT`, `EXTENSION_PAYMENT`, `ADJUSTMENT`, `REFUND`. |
| `amount` | `NUMERIC(10, 2)` | No | - | `<> 0.00`, Sign check | Monetary amount in INR (+ for payments, - for refunds). |
| `currency` | `VARCHAR(10)` | No | `'INR'` | - | Currency ISO code. |
| `payment_status` | `VARCHAR(30)` | No | `'PAID'` | Status enum check | `PENDING`, `PAID`, `FAILED`, `REFUNDED`. |
| `payment_method` | `VARCHAR(30)` | No | `'CASH'` | Method enum check | `CASH`, `UPI`, `CARD`, `WALLET`. |
| `reference_id` | `VARCHAR(100)` | Yes | `NULL` | - | External payment gateway transaction ID or UPI UTR. |
| `idempotency_key` | `VARCHAR(128)` | No | - | `UNIQUE` | Client/API idempotency token preventing duplicate charges. |
| `processed_by_user_id` | `UUID` | Yes | `NULL` | `FK -> users(id) ON DELETE SET NULL` | Staff member who collected/verified payment. |
| `notes` | `TEXT` | Yes | `NULL` | - | Audit remarks or customer reference. |
| `created_at` | `TIMESTAMPTZ` | No | `NOW()` | - | Transaction execution timestamp. |

### 2.6 Table: `session_events`
Immutable event store recording granular session lifecycle transitions for auditing and analytics.

| Column | Type | Nullable | Default | Constraints | Description |
|---|---|---|---|---|---|
| `id` | `BIGINT` | No | `GENERATED ALWAYS AS IDENTITY` | `PRIMARY KEY` | Monotonically increasing sequential event ID. |
| `session_id` | `UUID` | No | - | `FK -> gaming_sessions(id) ON DELETE RESTRICT` | Target session. |
| `device_id` | `UUID` | No | - | `FK -> devices(id) ON DELETE RESTRICT` | Associated physical PC. |
| `event_type` | `VARCHAR(50)` | No | - | Event enum check | Lifecycle event code (e.g. `SESSION_STARTED`). |
| `elapsed_seconds_at_event` | `INT` | No | `0` | `>= 0` | Elapsed play seconds at moment of event. |
| `remaining_seconds_at_event` | `INT` | No | `0` | `>= 0` | Remaining seconds at moment of event. |
| `triggered_by_user_id` | `UUID` | Yes | `NULL` | `FK -> users(id) ON DELETE SET NULL` | Staff user (if manually triggered). |
| `actor_type` | `VARCHAR(20)` | No | `'SYSTEM'` | Actor enum check | `ADMIN`, `CUSTOMER`, `AGENT`, `SYSTEM`. |
| `event_data` | `JSONB` | Yes | `NULL` | - | Structured contextual payload (e.g. previous state, error). |
| `occurred_at` | `TIMESTAMPTZ` | No | `NOW()` | - | Event timestamp. |

---

## 3. Foreign Key & Referential Integrity Matrix

| Child Table | Foreign Key Column(s) | Parent Table | Parent Key | On Delete | On Update | Rationale & Protection |
|---|---|---|---|---|---|---|
| `gaming_sessions` | `device_id` | `devices` | `id` | `RESTRICT` | `CASCADE` | Prevents deletion of physical PC hardware records if session history exists. |
| `gaming_sessions` | `rate_id` | `session_rates` | `id` | `SET NULL` | `CASCADE` | Retains session record if rate tier is retired; snapshot preserves billing. |
| `gaming_sessions` | `package_id` | `session_packages` | `id` | `SET NULL` | `CASCADE` | Retains session record if package is retired; snapshot preserves billing. |
| `gaming_sessions` | `created_by_user_id` | `users` | `id` | `SET NULL` | `CASCADE` | Retains session record if admin user account is deleted. |
| `session_extension_requests` | `(session_id, device_id)` | `gaming_sessions` | `(id, device_id)` | `RESTRICT` | `CASCADE` | **Composite FK**: Enforces that extension request PC matches the session PC. |
| `session_extension_requests` | `reviewed_by_user_id` | `users` | `id` | `SET NULL` | `CASCADE` | Retains extension audit record if reviewing staff account is deleted. |
| `session_transactions` | `session_id` | `gaming_sessions` | `id` | `RESTRICT` | `CASCADE` | **Strict Financial Protection**: Cannot delete sessions with ledger transactions. |
| `session_transactions` | `processed_by_user_id` | `users` | `id` | `SET NULL` | `CASCADE` | Retains cashier audit record if staff account is deleted. |
| `session_events` | `session_id` | `gaming_sessions` | `id` | `RESTRICT` | `CASCADE` | Preserves immutable lifecycle timeline. |
| `session_events` | `device_id` | `devices` | `id` | `RESTRICT` | `CASCADE` | Preserves device station history. |
| `session_events` | `triggered_by_user_id` | `users` | `id` | `SET NULL` | `CASCADE` | Retains actor audit history. |

---

## 4. Complete Index Catalog

| Table | Index Name | Columns / Expressions | Type | Condition | Query Pattern Optimization |
|---|---|---|---|---|---|
| `session_rates` | `uq_session_rates_default` | `(is_default)` | Unique B-Tree | `WHERE is_default = true` | Fast lookup of system default rate; prevents multiple defaults. |
| `session_packages` | `idx_session_packages_active` | `(is_active, sort_order)` | B-Tree | - | Fast display of available prepaid packages in UI. |
| `gaming_sessions` | `uq_single_active_session_per_device` | `(device_id)` | Unique B-Tree | `WHERE session_status IN ('CREATED', 'ACTIVE', 'PAUSED')` | **Zero-Overlap Guarantee**: Enforces 1 active session per PC. |
| `gaming_sessions` | `idx_gaming_sessions_device_status` | `(device_id, session_status)` | B-Tree | - | Station grid queries (Admin Dashboard PC status). |
| `gaming_sessions` | `idx_gaming_sessions_status_end_time` | `(session_status, end_time_utc)` | B-Tree | `WHERE session_status = 'ACTIVE'` | Server-side expiry worker scanning for expired sessions. |
| `gaming_sessions` | `idx_gaming_sessions_created_at` | `(created_at DESC)` | B-Tree | - | Session history pagination and reporting. |
| `session_extension_requests` | `uq_single_pending_extension_per_session` | `(session_id)` | Unique B-Tree | `WHERE request_status = 'PENDING'` | Prevents duplicate pending extension requests for a session. |
| `session_extension_requests` | `idx_session_extensions_status_time` | `(request_status, requested_at DESC)` | B-Tree | - | Admin Dashboard pending notification badge & approval queue. |
| `session_transactions` | `uq_session_transactions_idempotency` | `(idempotency_key)` | Unique B-Tree | - | Network retry & double-payment deduplication. |
| `session_transactions` | `idx_session_transactions_session` | `(session_id, created_at DESC)` | B-Tree | - | Session invoice generation and balance checks. |
| `session_transactions` | `idx_session_transactions_status_created` | `(payment_status, created_at DESC)` | B-Tree | - | Daily financial reconciliation and cash drawer reporting. |
| `session_events` | `idx_session_events_session_timeline` | `(session_id, occurred_at ASC)` | B-Tree | - | Customer dispute playback and session timeline rendering. |
| `session_events` | `idx_session_events_device_time` | `(device_id, occurred_at DESC)` | B-Tree | - | Hardware utilization reports. |
