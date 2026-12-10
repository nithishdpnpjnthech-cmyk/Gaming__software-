# Gaming Cafe Management System (GCMS) – Database Architecture

## 1. Schema Authority Notice

The database strictly complies with the authoritative **17-table Gaming Cafe Management System ER Diagram**. No custom tables or unmapped columns exist.

```mermaid
erDiagram
    users ||--o{ user_roles : "assigned"
    roles ||--o{ user_roles : "grants"
    roles ||--o{ role_permissions : "includes"
    permissions ||--o{ role_permissions : "granted_to"
    users ||--o{ audit_logs : "triggers"
    users ||--o{ devices : "approves"
    users ||--o{ device_commands : "issues"
    devices ||--o{ device_credentials : "owns"
    devices ||--|| device_status : "maintains"
    devices ||--o{ device_network_interfaces : "features"
    devices ||--o{ device_heartbeats : "streams"
    devices ||--o{ device_connection_logs : "records"
    devices ||--o{ agent_logs : "reports"
    devices ||--o{ device_commands : "receives"
    devices ||--o{ security_events : "involves"
    device_commands ||--o{ device_command_logs : "audits"
```

---

## 2. Table Specifications

### 2.1 Identity, RBAC & Administration
1. **`users`**: Store cafe administrators, managers, and staff accounts.
   - Primary Key: `id` (UUID)
   - Columns: `username` (VARCHAR(50), UNIQUE), `email` (VARCHAR(255)), `password_hash` (VARCHAR(255)), `is_active` (BOOLEAN), `created_at`, `updated_at` (TIMESTAMPTZ).
2. **`roles`**: Authorization roles (`SUPER_ADMIN`, `ADMIN`, `STAFF`).
   - Primary Key: `id` (UUID)
   - Columns: `code` (VARCHAR(50), UNIQUE), `name` (VARCHAR(100)), `is_system_role` (BOOLEAN), `created_at` (TIMESTAMPTZ).
3. **`permissions`**: Granular functional privileges across system modules.
   - Primary Key: `id` (UUID)
   - Columns: `code` (VARCHAR(100), UNIQUE), `module` (VARCHAR(50)), `action` (VARCHAR(50)), `description` (TEXT), `created_at` (TIMESTAMPTZ).
4. **`user_roles`**: Many-to-many relationship mapping users to roles.
   - Composite Key: (`user_id`, `role_id`)
   - Foreign Keys: `users(id)` ON DELETE CASCADE, `roles(id)` ON DELETE CASCADE.
5. **`role_permissions`**: Many-to-many relationship mapping roles to permissions.
   - Composite Key: (`role_id`, `permission_id`)
   - Foreign Keys: `roles(id)` ON DELETE CASCADE, `permissions(id)` ON DELETE CASCADE.
6. **`audit_logs`**: Tamper-evident administrative action history.
   - Primary Key: `id` (BIGINT GENERATED ALWAYS AS IDENTITY)
   - Columns: `user_id` (UUID FK), `action` (VARCHAR(100)), `target_type` (VARCHAR(100)), `target_id` (UUID), `details` (JSONB), `ip_address` (INET), `user_agent` (TEXT), `occurred_at` (TIMESTAMPTZ).
7. **`system_settings`**: Central configuration registry for system timeouts, limits, and behavior.
   - Primary Key: `key` (VARCHAR(100))
   - Columns: `value` (TEXT), `value_type` (VARCHAR(30)), `description` (TEXT), `updated_at` (TIMESTAMPTZ).

### 2.2 Device & Fleet Operations
8. **`devices`**: Core registry of all enrolled gaming client stations.
   - Primary Key: `id` (UUID) - Generated strictly by backend server.
   - Columns: `device_code` (VARCHAR(50), UNIQUE) - Stable hardware ID, `display_name` (VARCHAR(100)), `hostname` (VARCHAR(255)), `hardware_fingerprint_hash` (VARCHAR(64)), `agent_version` (VARCHAR(30)), `registration_status` (VARCHAR(30)), `approved_by` (UUID FK), `approved_at`, `registered_at`, `updated_at` (TIMESTAMPTZ).
9. **`device_credentials`**: Public cryptographic credentials provisioned for devices.
   - Primary Key: `id` (UUID)
   - Columns: `device_id` (UUID FK), `certificate_thumbprint` (VARCHAR(64), UNIQUE), `certificate_serial_number` (VARCHAR(128)), `certificate_subject` (VARCHAR(255)), `credential_status` (VARCHAR(30)), `issued_at`, `expires_at`, `revoked_at` (TIMESTAMPTZ).
10. **`device_status`**: Cached 1:1 real-time state for rapid dashboard querying.
    - Primary Key: `device_id` (UUID FK)
    - Columns: `last_seen_at` (TIMESTAMPTZ), `reported_power_state` (VARCHAR(20)), `ip_address` (INET), `mac_address` (MACADDR), `cpu_usage_percent`, `ram_usage_percent`, `disk_usage_percent` (DOUBLE PRECISION), `gpu_name` (VARCHAR(150)), `gpu_usage_percent` (DOUBLE PRECISION), `active_windows_user` (VARCHAR(100)).
11. **`device_network_interfaces`**: Multi-NIC tracking for wake-on-LAN and subnet grouping.
    - Primary Key: `id` (UUID)
    - Columns: `device_id` (UUID FK), `interface_name` (VARCHAR(100)), `mac_address` (MACADDR), `ip_address` (INET), `subnet_mask` (CIDR), `is_primary` (BOOLEAN).
12. **`device_heartbeats`**: High-frequency telemetry log records.
    - Primary Key: `id` (BIGINT GENERATED ALWAYS AS IDENTITY)
    - Columns: `device_id` (UUID FK), `agent_version` (VARCHAR(30)), `cpu_usage_percent`, `ram_usage_percent`, `disk_usage_percent`, `gpu_usage_percent` (DOUBLE PRECISION), `gpu_name` (VARCHAR(150)), `power_state` (VARCHAR(20)), `active_windows_user` (VARCHAR(100)), `telemetry_payload` (JSONB), `received_at` (TIMESTAMPTZ).
13. **`device_connection_logs`**: WebSocket / SignalR session lifecycles.
    - Primary Key: `id` (BIGINT GENERATED ALWAYS AS IDENTITY)
    - Columns: `device_id` (UUID FK), `connection_id` (VARCHAR(128)), `ip_address` (INET), `connected_at`, `disconnected_at` (TIMESTAMPTZ), `disconnect_reason` (TEXT).
14. **`agent_logs`**: Client-side diagnostic and error telemetry buffer.
    - Primary Key: `id` (BIGINT GENERATED ALWAYS AS IDENTITY)
    - Columns: `device_id` (UUID FK), `log_level` (VARCHAR(20)), `event_type` (VARCHAR(50)), `message` (TEXT), `exception_details` (TEXT), `correlation_id` (UUID), `occurred_at` (TIMESTAMPTZ).
15. **`device_commands`**: Remote operational commands sent to gaming PCs.
    - Primary Key: `id` (UUID)
    - Columns: `device_id` (UUID FK), `requested_by` (UUID FK), `command_type` (VARCHAR(30)), `command_status` (VARCHAR(30)), `reason` (TEXT), `requested_at`, `expires_at`, `dispatched_at`, `completed_at` (TIMESTAMPTZ), `error_message` (TEXT).
16. **`device_command_logs`**: Full state transition audit trail per command.
    - Primary Key: `id` (BIGINT GENERATED ALWAYS AS IDENTITY)
    - Columns: `command_id` (UUID FK), `event_type` (VARCHAR(30)), `details` (TEXT), `event_time` (TIMESTAMPTZ).
17. **`security_events`**: Security alerts, failed challenge signatures, and unauthorized attempts.
    - Primary Key: `id` (BIGINT GENERATED ALWAYS AS IDENTITY)
    - Columns: `device_id` (UUID FK, Nullable), `event_type` (VARCHAR(50)), `outcome` (VARCHAR(30)), `details` (TEXT), `ip_address` (INET), `occurred_at` (TIMESTAMPTZ).

---

## 3. Performance Indexes & Partitions

The database script in `Scripts/Database/Scripts/01_schema.sql` establishes covering indexes on high-query paths:
- `idx_devices_code` on `devices(device_code)`
- `idx_devices_status` on `devices(registration_status)`
- `idx_device_heartbeats_device_time` on `device_heartbeats(device_id, received_at DESC)`
- `idx_device_commands_device_status` on `device_commands(device_id, command_status, requested_at)`
- `idx_agent_logs_device_time` on `agent_logs(device_id, occurred_at DESC)`
- `idx_audit_logs_user_time` on `audit_logs(user_id, occurred_at DESC)`
