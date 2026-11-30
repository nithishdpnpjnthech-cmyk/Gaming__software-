# GCMS PHASE 21 — FINAL SCHEMA REVIEW & MIGRATION PACKAGE

**Project:** Gaming Cafe Management System (GCMS)  
**Workspace:** `C:\Users\Roope\OneDrive\Desktop\Gaming_cafe`  
**Reference Document:** Gaming Cafe Management System Revised Full-Scope Master Document v1.1  
**Status:** Submitted for Final Schema Review (Prior to Migration Application)  
**Date:** November 30, 2026  

---

## 1. Confirmation of Infrastructure Schema Integrity

> [!IMPORTANT]
> The original 17 infrastructure tables defined in [Database/Scripts/01_schema.sql](file:///c:/Users/Roope/OneDrive/Desktop/Gaming_cafe/Database/Scripts/01_schema.sql) remain **100% untouched and authoritative**:
> 1. `roles`  
> 2. `permissions`  
> 3. `users`  
> 4. `user_roles`  
> 5. `role_permissions`  
> 6. `audit_logs`  
> 7. `system_settings`  
> 8. `devices`  
> 9. `device_credentials`  
> 10. `device_status`  
> 11. `device_network_interfaces`  
> 12. `device_heartbeats`  
> 13. `device_connection_logs`  
> 14. `agent_logs`  
> 15. `device_commands`  
> 16. `device_command_logs`  
> 17. `security_events`

### Verification of `command_acknowledgements` Non-Existence:
As noted in the condition audit, `command_acknowledgements` does **not** exist in `01_schema.sql`. In the approved infrastructure schema, command lifecycles are tracked exclusively via:
- `device_commands`: Records `command_type`, `command_payload`, `status` (`PENDING`, `DELIVERED`, `EXECUTED`, `FAILED`, `EXPIRED`), `created_at`, `expires_at`, and `executed_at`.
- `device_command_logs`: Records execution responses, timestamps, and status acknowledgements (`command_id`, `device_id`, `status`, `response_payload`).
No non-existent tables are referenced.

---

## 2. Invoices & Payments Architecture Reconciliation

In accordance with Condition 4 (*"Maintain separate entities and tables for invoices and payments. Verify the existing session_transactions implementation before deciding whether it should be retained, replaced or extended"*):

### Reconciliation Decision:
1. **`session_invoices` (Master Document Section 9.2, 23.2 & 24):** Dedicated entity and table capturing the commercial bill (`invoice_number`, `subtotal`, `discount_amount`, `tax_amount`, `total_amount`, `currency`, `invoice_status`).
2. **`session_payments` (Master Document Section 9.2, 23.2 & 24):** Dedicated entity and table capturing financial settlement events (`amount`, `payment_method`, `payment_reference`, `payment_status`, `idempotency_key`, `recorded_by_user_id`).
3. **Immutability Protection:** Enforced on `session_payments` via PostgreSQL trigger `trg_session_payments_immutability`. Deletions are forbidden; completed payments cannot be edited; refunds must be signed negative entries (`amount < 0.00`).
4. **`session_transactions` Compatibility View:** A zero-cost database view (`session_transactions`) is created over `session_payments`, ensuring full backwards-compatibility for existing queries, reports, or background workers without breaking invoice/payment separation.

---

## 3. Updated Entity-Relationship Diagram (ERD)

```mermaid
erDiagram
    devices ||--o{ gaming_sessions : "hosts"
    users ||--o{ gaming_sessions : "creates"
    users ||--o{ session_extension_requests : "reviews"
    users ||--o{ session_payments : "records"
    
    customers ||--o{ gaming_sessions : "books (nullable for guest)"
    session_rates ||--o{ gaming_sessions : "applies tier"
    session_rates ||--o{ session_packages : "categorizes"
    session_packages ||--o{ gaming_sessions : "applies flat pkg"
    
    gaming_sessions ||--o{ session_extension_requests : "requests (composite FK)"
    gaming_sessions ||--o{ session_invoices : "bills (1:N)"
    gaming_sessions ||--o{ session_events : "audits (1:N)"
    
    session_invoices ||--o{ session_payments : "settles (1:N)"
```

### Text / Structural Representation:
```
[17 Infrastructure Tables]
  devices ────────────────────────┐
  users ──────────────────────┐   │ (FK)
                              │   │
[Business Domain Tables]      │   │
  customers (guest mode: null)│   │
      │ (1:N)                 │   │
      ▼                       │   │
  gaming_sessions ◄───────────┼───┘
      │ (1:N)                 │ (Composite FK: session_id, device_id)
      ├───────────────────────┼───────────────────────────┐
      │                       ▼                           ▼
      │           session_extension_requests        session_events (audit)
      ▼
  session_invoices (Invoice Header & Tax Totals)
      │ (1:N)
      ▼
  session_payments (Financial Ledger, Immutability Trigger, Idempotency, Signed Refunds)
      │
      └─► [session_transactions VIEW] (Backwards-compatible interface)
```

---

## 4. Entity-to-Table Mapping

| C# Entity Class | PostgreSQL Table / View | EF Core DbContext DbSet | Purpose & Master Doc Ref |
| :--- | :--- | :--- | :--- |
| `Customer` | `customers` | `DbSet<Customer> Customers` | Registered customer profiles with phone lookup (Sec 9.2, 23.1). |
| `SessionRate` | `session_rates` | `DbSet<SessionRate> SessionRates` | Hourly rate definitions, weekend & peak pricing tiers (Sec 23.2). |
| `SessionPackage` | `session_packages` | `DbSet<SessionPackage> SessionPackages` | Prepaid flat-duration packages (1hr, 2hr, 3hr, 5hr) (Sec 23.2). |
| `GamingSession` | `gaming_sessions` | `DbSet<GamingSession> GamingSessions` | Active/completed PC session with pricing snapshots (Sec 23, 24). |
| `SessionExtensionRequest` | `session_extension_requests` | `DbSet<SessionExtensionRequest> SessionExtensionRequests` | In-session extension requests from client/admin (Sec 23.1). |
| `SessionInvoice` | `session_invoices` | `DbSet<SessionInvoice> SessionInvoices` | Fiscal billing record with subtotal, tax, and totals (Sec 23.2). |
| `SessionPayment` | `session_payments` | `DbSet<SessionPayment> SessionPayments` | Immutable financial ledger recording payments & refunds (Sec 23.2). |
| `SessionTransaction` | `session_transactions` (VIEW) | Read-only mapping / transitional | Backwards-compatible financial ledger interface. |
| `SessionEvent` | `session_events` | `DbSet<SessionEvent> SessionEvents` | Chronological append-only lifecycle event sourcing log (Sec 24). |

---

## 5. Foreign Key & Index Details

### Foreign Keys & Cascade Policies:
1. `gaming_sessions.device_id` → `devices(id) ON DELETE RESTRICT` (Prevents deleting a registered PC that has session records).
2. `gaming_sessions.customer_id` → `customers(id) ON DELETE SET NULL` (Nullable; preserves session history if customer profile is deleted; supports guest mode).
3. `gaming_sessions.rate_id` → `session_rates(id) ON DELETE SET NULL` (Preserves session; snapshot fields guarantee immutable billing).
4. `gaming_sessions.package_id` → `session_packages(id) ON DELETE SET NULL` (Preserves session; snapshot fields guarantee immutable billing).
5. `session_extension_requests(session_id, device_id)` → `gaming_sessions(id, device_id) ON DELETE RESTRICT` (Composite FK matches composite unique key).
6. `session_invoices.session_id` → `gaming_sessions(id) ON DELETE RESTRICT` (Invoice cannot be orphaned).
7. `session_payments.invoice_id` → `session_invoices(id) ON DELETE RESTRICT` (Payment cannot be orphaned).
8. `session_payments.session_id` → `gaming_sessions(id) ON DELETE RESTRICT` (Direct session reference).
9. `session_events.session_id` → `gaming_sessions(id) ON DELETE RESTRICT`.
10. `session_events.device_id` → `devices(id) ON DELETE RESTRICT`.

### Partial Unique & B-Tree Indexes:
1. `uq_single_active_session_per_device` (Partial Unique):
   ```sql
   ON gaming_sessions(device_id) WHERE session_status IN ('CREATED', 'ACTIVE', 'PAUSED')
   ```
2. `uq_single_pending_extension_per_session` (Partial Unique):
   ```sql
   ON session_extension_requests(session_id) WHERE request_status = 'PENDING'
   ```
3. `uq_session_rates_default` (Partial Unique):
   ```sql
   ON session_rates(is_default) WHERE is_default = true
   ```
4. `idx_customers_phone` on `customers(phone)`.
5. `idx_customers_code` on `customers(customer_code)`.
6. `idx_session_invoices_number` on `session_invoices(invoice_number)`.
7. `idx_session_payments_idempotency` on `session_payments(idempotency_key)`.
8. `idx_session_events_session_timeline` on `session_events(session_id, occurred_at ASC)`.

---

## 6. Migration and Rollback Scripts

### Migration Script:
- File location: [Database/Scripts/04_business_session_schema.sql](file:///c:/Users/Roope/OneDrive/Desktop/Gaming_cafe/Database/Scripts/04_business_session_schema.sql)
- Mirrored to: `Release/Server/Database/Scripts/04_business_session_schema.sql`
- Encapsulated in a single `BEGIN; ... COMMIT;` transaction.

### Rollback Script:
- File location: [Database/Scripts/04_business_session_schema_rollback.sql](file:///c:/Users/Roope/OneDrive/Desktop/Gaming_cafe/Database/Scripts/04_business_session_schema_rollback.sql)
- Mirrored to: `Release/Server/Database/Scripts/04_business_session_schema_rollback.sql`
- Safely removes business tables in reverse dependency order without touching any infrastructure table.

---

## 7. Next Step

As instructed:
> *"Proceed with the approved incremental implementation only after the final schema review."*

The complete schema package, rollback script, ERD, and mapping are ready for your final schema review. Once you confirm, we will proceed immediately with the incremental EF Core and service implementation.
