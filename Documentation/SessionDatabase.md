# Gaming Session Management – Database Specification

## 1. Schema Extensions
The original 17 infrastructure tables are untouched. The Session Management Module introduces 5 business tables connecting to `devices(id)` and `users(id)`:

```mermaid
erDiagram
    devices ||--o{ gaming_sessions : "hosts"
    users ||--o{ gaming_sessions : "creates"
    session_packages ||--o{ gaming_sessions : "applies_to"
    gaming_sessions ||--o{ session_extension_requests : "receives"
    gaming_sessions ||--o{ session_transactions : "generates"
    users ||--o{ session_extension_requests : "reviews"
    users ||--o{ session_transactions : "processes"
```

---

## 2. Table Definitions

### 2.1 `session_rates`
Pricing tiers supporting Standard, Peak, and Weekend hourly rates.
- `id` (UUID PK)
- `name` (VARCHAR(100))
- `hourly_rate` (NUMERIC(10, 2))
- `weekend_rate` (NUMERIC(10, 2))
- `peak_rate` (NUMERIC(10, 2))
- `peak_start_hour` / `peak_end_hour` (INT)
- `is_active` (BOOLEAN)

### 2.2 `session_packages`
Prepaid gaming passes (e.g. 1hr Quick Play, 3hr Pro Pass, 5hr Night Out).
- `id` (UUID PK)
- `name` (VARCHAR(100))
- `description` (TEXT)
- `duration_minutes` (INT)
- `price` (NUMERIC(10, 2))
- `is_active` (BOOLEAN)

### 2.3 `gaming_sessions`
Core stateful session records with calculated remaining time.
- `id` (UUID PK)
- `device_id` (UUID FK -> devices.id)
- `customer_name` (VARCHAR(100))
- `customer_phone` (VARCHAR(20))
- `session_status` (VARCHAR(30))
- `pricing_type` (VARCHAR(30))
- `package_id` (UUID FK)
- `allocated_duration_minutes` (INT)
- `elapsed_seconds` (INT)
- `start_time_utc` / `end_time_utc` / `actual_end_time_utc` (TIMESTAMPTZ)
- `paused_at_utc` (TIMESTAMPTZ)
- `total_paused_seconds` (INT)
- `base_amount`, `discount_amount`, `tax_amount`, `total_amount` (NUMERIC(10, 2))
- `payment_status` (VARCHAR(30))
- `payment_method` (VARCHAR(30))
- `created_by_user_id` (UUID FK -> users.id)
- Unique Index: `idx_single_active_session_per_device` ON `gaming_sessions(device_id)` WHERE `session_status IN ('CREATED', 'ACTIVE', 'PAUSED')`

### 2.4 `session_extension_requests`
Customer-initiated time extension requests.
- `id` (UUID PK)
- `session_id` (UUID FK)
- `device_id` (UUID FK)
- `requested_duration_minutes` (INT)
- `calculated_amount` (NUMERIC(10, 2))
- `request_status` (VARCHAR(30))
- `admin_notes` (TEXT)
- `reviewed_by_user_id` (UUID FK)
- `requested_at` / `reviewed_at` (TIMESTAMPTZ)

### 2.5 `session_transactions`
Immutable financial audit trail for initial charges, extensions, and refunds.
- `id` (UUID PK)
- `session_id` (UUID FK)
- `transaction_type` (VARCHAR(30))
- `amount` (NUMERIC(10, 2))
- `currency` (VARCHAR(10) DEFAULT 'INR')
- `payment_status` (VARCHAR(30))
- `payment_method` (VARCHAR(30))
- `processed_by_user_id` (UUID FK)
- `created_at` (TIMESTAMPTZ)
