# GCMS PHASE 21 — FOLDER MAPPING AND SCHEMA RECONCILIATION REPORT

**Project:** Gaming Cafe Management System (GCMS)  
**Workspace:** `C:\Users\Roope\OneDrive\Desktop\Gaming_cafe`  
**Reference Documents:**  
1. `Gaming_Cafe_Management_System_Revised_Full_Scope_v1_1.pdf`  
2. `Gaming_Cafe_Backend_Foundation_Detailed_Walkthrough.pdf`  
3. `Documentation/Phase21/Phase21-Business-Schema-Review.md`  
4. `Documentation/Phase21/Phase21-Database-ERD.md`  
5. `Documentation/Phase21/Phase21-Session-Lifecycle.md`  
6. `Documentation/Phase21/Phase21-Billing-Rules.md`  
**Date:** November 30, 2026  
**Status:** Awaiting Approval (Step 1 & Step 4 Gate)  

---

## 1. Executive Summary

This report establishes the baseline for **GCMS Phase 21 — Gaming Session Management Implementation**, strictly following the approved Master Architecture (`Gaming_Cafe_Management_System_Revised_Full_Scope_v1_1`) while preserving the existing, tested project structure and the authoritative 17 infrastructure tables in `Database/Scripts/01_schema.sql`.

### Key Constraints & Integrity Commitments:
1. **Zero Greenfield Re-creation:** No secondary root project, no duplicate solutions, and no destruction of working modules.
2. **Authoritative Infrastructure Schema:** The 17 infrastructure tables in `01_schema.sql` remain **100% untouched**.
3. **Preservation of Phase 20 Security Hardening:** X.509 challenge-response device authentication, Device JWT, DPAPI credential protection, WSS SignalR encryption, Windows Firewall rules, and USB peripheral controls are fully preserved.
4. **Approval Gate:** In accordance with the prompt's explicit instruction, this report provides the full **Existing-versus-Target Folder Mapping** and **Business Schema Reconciliation** for review prior to executing any destructive restructuring or applying database migrations.

---

## 2. Existing Project Inspection & Architecture Inventory

A complete inspection of `C:\Users\Roope\OneDrive\Desktop\Gaming_cafe` reveals the following structure:

### 2.1 Backend Solution (`GamingCafe.slnx` & `GamingCafe.sln`)
- **Technology Stack:** C# .NET 10, ASP.NET Core Web API, Entity Framework Core 10.0, Npgsql PostgreSQL Provider, Serilog structured rolling file logging.
- **Root Solution Files:**
  - `GamingCafe.slnx` (authoritative .NET 10 solution file)
  - `GamingCafe.sln` (classic format)
  - `Directory.Build.props` (configured with single-node build safeguards and vulnerability audit policies)
  - `nuget.config`
- **Source Projects (`src/`):**
  1. `client/GamingCafeClientShared/GamingCafe.Shared.csproj`: Class library (`net10.0`) containing shared contracts (`IAgentHubClient`), DTOs (`GamingSessionDto`, `PriceCalculationResultDto`, `IpcDtos`), and models.
  2. `backend/GamingCafeApi/GamingCafe.Api.csproj`: ASP.NET Core Web API (`net10.0`) hosting REST controllers, SignalR AgentHub (`/hubs/agent`), JWT/X.509 authentication middleware, background services (`DeviceTimeoutBackgroundService`, `SessionTimerBackgroundService`), and EF Core DbContext (`GamingCafeDbContext`).
  3. `client/GamingCafeClientAgent/GamingCafe.ClientAgent.csproj`: Windows Worker Service (`net10.0-windows`) running in Session 0, hosting `AgentWorkerService`, `HardwareMonitor`, `CommandExecutor`, `DeviceIdentityManager` (DPAPI), and `LockScreenIpcServer` (Named Pipe IPC).
  4. `client/GamingCafeAgentSetup/GamingCafe.AgentSetup.csproj`: WPF desktop application (`net10.0-windows`, `win-x64`) serving as the installer wizard and interactive customer overlay (`CustomerOverlayWindow.xaml.cs`).

### 2.2 Test Projects (`Tests/`)
- All projects target `net10.0` or `net10.0-windows` using xUnit, Moq, and FluentAssertions:
  1. `Tests/BackendTests`: Tests API endpoints, JWT authentication, device registration, dynamic pricing engine, and session lifecycle.
  2. `Tests/ClientTests`: Tests agent heartbeat, hardware telemetry gathering, and command dispatching.
  3. `Tests/SecurityTests`: Tests Phase 20 security enforcement, anti-tamper, DPAPI, and token validation.
  4. `Tests/IntegrationTests`: Tests end-to-end device approval and communication workflows.

### 2.3 Frontend Application (`frontend/GamingCafeAdmin/`)
- **Technology Stack:** React 19, TypeScript, Vite v6.4.6, Tailwind CSS.
- **Key Modules:**
  - `src/pages/SessionsPage.tsx`: Live session monitoring grid, dynamic rate/package selection modal, extend session modal, countdown timers, and pause/resume controls.
  - `src/pages/DevicesPage.tsx`, `CommandsPage.tsx`, `PendingApprovalsPage.tsx`, `SecurityPoliciesPage.tsx`, `UsersPage.tsx`, `AuditLogsPage.tsx`.
  - `src/services/api.ts` (Axios REST client) and `src/services/signalr.ts` (SignalR client).

### 2.4 Database Scripts (`Database/Scripts/`)
- `01_schema.sql`: The authoritative 17 infrastructure tables.
- `03_session_schema.sql`: Legacy initial session draft (archived).
- `04_business_session_schema.sql`: Current Phase 21 six-table business schema migration script.

### 2.5 Deployment & Release Assets (`Deployment/` & `Release/`)
- `Deployment/Firewall/`: `Configure-Firewall.ps1`, `Remove-Firewall.ps1`, `Test-Connectivity.ps1`.
- `Deployment/Scripts/`: `Apply-GamingPCPolicy.ps1`, `Restore-GamingPCPolicy.ps1`, `Set-UsbPeripheralPolicy.ps1`.
- `Release/Server/`: Self-contained API binaries (`GamingCafe.Api.exe`, `GamingCafe.Server.exe`), database scripts, and management scripts.
- `Release/Client/`: Standalone installer package (`GamingCafeAgentSetup-x64.exe`).
- `Release/AdminDashboard/`: Pre-compiled Vite production bundle (`dist/`).

---

## 3. Existing-Versus-Target Folder Mapping

To ensure strict compliance with Section 14 of the Master Document and prevent duplicate projects or arbitrary folder shifts, the following mapping defines the authoritative organization:

| Master Document Architectural Layer | Existing Workspace Folder | Target Status & Rules |
| :--- | :--- | :--- |
| **Solution Root** | `C:\Users\Roope\OneDrive\Desktop\Gaming_cafe` | **Retain as sole root.** Do not create nested root or duplicate solutions. |
| **API / Presentation Layer** | `backend/GamingCafeApi/Controllers/` | **Retain & Extend.** Add `SessionsController.cs`, `CustomersController.cs`, `PricingController.cs`. |
| **SignalR Hubs & Realtime** | `backend/GamingCafeApi/Hubs/` | **Retain.** `AgentHub.cs` handling bidirectional WSS communication. |
| **Application Services** | `backend/GamingCafeApi/Services/` | **Retain & Extend.** `GamingSessionService.cs`, `PricingEngine.cs`, `DeviceService.cs`. |
| **Background Services** | `backend/GamingCafeApi/BackgroundServices/` | **Retain.** `SessionTimerBackgroundService.cs` (2s timer loop), `DeviceTimeoutBackgroundService.cs`. |
| **Domain Entities & Models** | `backend/GamingCafeApi/Models/Entities.cs` | **Retain & Extend.** EF Core entity definitions mapped to PostgreSQL tables. |
| **Shared Contracts & DTOs** | `client/GamingCafeClientShared/DTOs/`, `Contracts/` | **Retain & Extend.** Shared DTOs (`GamingSessionDto`, `IpcDtos`) and typed contracts (`IAgentHubClient`). |
| **Data Access & EF Core** | `backend/GamingCafeApi/Data/`, `Repositories/` | **Retain & Extend.** `GamingCafeDbContext.cs`, `SessionRepository.cs`, `DeviceRepository.cs`. |
| **Windows Client Agent (Service)** | `client/GamingCafeClientAgent/` | **Retain.** Runs in Session 0 (`AgentWorkerService.cs`, `LockScreenIpcServer.cs`). |
| **Windows Kiosk UI Companion** | `client/GamingCafeAgentSetup/Views/` | **Retain.** Interactive desktop companion (`CustomerOverlayWindow.xaml.cs`). |
| **Admin Frontend (Web UI)** | `frontend/GamingCafeAdmin/` | **Retain & Extend.** Vite + React + TypeScript web application (`SessionsPage.tsx`). |
| **Database Migrations & DDL** | `Database/Scripts/` | **Retain.** Versioned SQL migrations (`01_schema.sql` authoritative, `04_...` business schema). |
| **Automated Tests** | `Tests/` | **Retain & Extend.** 4 dedicated test projects (`Api.Tests`, `Agent.Tests`, `SecurityTests`, `IntegrationTests`). |
| **Release Deliverables** | `Release/` | **Retain & Update.** Server, Client, AdminDashboard, and Documentation release folders. |

---

## 4. Reconciling Phase 21 Business Schema with Master Document

The Master Document (Sections 9, 23, and 24) defines the business domain for customers, sessions, pricing, invoices, payments, and kiosk events.

### 4.1 Schema Reconciliation Analysis

| Master Document Requirement | Original Phase 21 Proposal (5-6 Tables) | Reconciliation Analysis & Recommended Implementation |
| :--- | :--- | :--- |
| **Customers vs Guest Mode** | No dedicated `customers` table; customer name stored as plain string in `gaming_sessions`. | **Reconciliation:** Create `customers` table (`id`, `customer_code`, `name`, `phone`, `email`, `created_at_utc`). To satisfy Master Doc Section 23.1 ("approved guest mode"), `customer_id` in `gaming_sessions` is **nullable**, with `guest_customer_name` populated when `customer_id` is null. |
| **Rate Definitions & Packages** | Proposed `session_rates` and `session_packages`. | **Reconciliation:** Fully aligns with Master Document `pricing_plans`. Retain `session_rates` (hourly rate tiers: Standard, VIP, Weekend, Peak) and `session_packages` (prepaid bundles: 1hr, 2hr, 3hr, 5hr). |
| **Historical Pricing Snapshots** | Snapshotted in `gaming_sessions`. | **Reconciliation:** Confirmed. `applied_rate_name`, `applied_hourly_rate`, `package_name_snapshot`, and `gst_percentage_snapshot` are stored on `gaming_sessions` so historical billing remains immutable when rates change. |
| **Invoices vs Payments vs Transactions** | Proposed single `session_transactions` ledger table. | **Reconciliation:** Master Document Section 23.2 & 24 mandates explicit separation of **Invoices** (billing line items, taxes, totals, invoice number) and **Payments** (transactions, methods, references, payment status). We propose a dual-level reconciliation: either split into `session_invoices` and `session_payments`, or enrich `session_transactions` with complete invoice fields (`invoice_number`, `subtotal`, `tax_amount`, `total_amount`, `discount_amount`) while enforcing strict ledger immutability and signed refund entries (`amount < 0`). |
| **Session Events & Audit** | Proposed `session_events`. | **Reconciliation:** Fully aligns with Master Document Section 24 (`session_events`: `session_id`, `event_type`, `actor`, `reason`, `occurred_at`). Append-only event log capturing every lifecycle transition. |
| **Device Commands & Kiosk Events** | Proposed handling via business tables. | **Reconciliation:** Master Document Section 21 & 24 notes that `device_commands`, `device_command_logs`, and `command_acknowledgements` **already exist in the 17 infrastructure tables** in `01_schema.sql`. Business session operations will dispatch standard lock/unlock commands through these existing infrastructure tables rather than duplicating them. |
| **Desired vs Observed Kiosk State** | Desired/Observed state machine on devices. | **Reconciliation:** Master Document Section 22 requires separate tracking of connectivity (`Online`/`Offline`), agent health (`Healthy`/`Degraded`), and kiosk state (`Locked`/`Unlocked`/`Error`). In the database, `device_status` stores connectivity and last seen, while `gaming_sessions` and `device_commands` track the session state. We can track `desired_kiosk_state` and `observed_kiosk_state` via the command lifecycle. |

---

## 5. Proposed Final ERD & Reconciled Table Structure

To achieve 100% compliance with both the Master Document and the 17 infrastructure tables, the business schema comprises:

### 1. `customers` (Master Document Section 9.2 & 23.1)
```sql
CREATE TABLE IF NOT EXISTS customers (
    id UUID PRIMARY KEY DEFAULT gen_random_uuid(),
    customer_code VARCHAR(50) NOT NULL UNIQUE,
    name VARCHAR(100) NOT NULL,
    phone VARCHAR(20),
    email VARCHAR(100),
    is_active BOOLEAN NOT NULL DEFAULT TRUE,
    created_at_utc TIMESTAMPTZ NOT NULL DEFAULT NOW(),
    updated_at_utc TIMESTAMPTZ NOT NULL DEFAULT NOW()
);
CREATE INDEX ix_customers_phone ON customers(phone);
```

### 2. `session_rates` (Master Document `pricing_plans`)
```sql
CREATE TABLE IF NOT EXISTS session_rates (
    id UUID PRIMARY KEY DEFAULT gen_random_uuid(),
    rate_name VARCHAR(100) NOT NULL,
    rate_type VARCHAR(50) NOT NULL CHECK (rate_type IN ('STANDARD', 'VIP', 'WEEKEND', 'PEAK')),
    hourly_rate NUMERIC(10, 2) NOT NULL CHECK (hourly_rate > 0),
    is_active BOOLEAN NOT NULL DEFAULT TRUE,
    created_at_utc TIMESTAMPTZ NOT NULL DEFAULT NOW(),
    updated_at_utc TIMESTAMPTZ NOT NULL DEFAULT NOW()
);
```

### 3. `session_packages` (Master Document Section 23.2)
```sql
CREATE TABLE IF NOT EXISTS session_packages (
    id UUID PRIMARY KEY DEFAULT gen_random_uuid(),
    package_name VARCHAR(100) NOT NULL,
    duration_minutes INTEGER NOT NULL CHECK (duration_minutes > 0),
    fixed_price NUMERIC(10, 2) NOT NULL CHECK (fixed_price > 0),
    rate_id UUID NOT NULL REFERENCES session_rates(id) ON DELETE RESTRICT,
    is_active BOOLEAN NOT NULL DEFAULT TRUE,
    created_at_utc TIMESTAMPTZ NOT NULL DEFAULT NOW(),
    updated_at_utc TIMESTAMPTZ NOT NULL DEFAULT NOW()
);
```

### 4. `gaming_sessions` (Master Document Section 23 & 24)
```sql
CREATE TABLE IF NOT EXISTS gaming_sessions (
    id UUID PRIMARY KEY DEFAULT gen_random_uuid(),
    device_id UUID NOT NULL REFERENCES devices(id) ON DELETE RESTRICT,
    customer_id UUID REFERENCES customers(id) ON DELETE RESTRICT, -- Nullable for approved guest mode
    guest_customer_name VARCHAR(100),                             -- Populated when customer_id is null
    rate_id UUID NOT NULL REFERENCES session_rates(id) ON DELETE RESTRICT,
    package_id UUID REFERENCES session_packages(id) ON DELETE RESTRICT,
    session_status VARCHAR(50) NOT NULL CHECK (session_status IN ('CREATED', 'ACTIVE', 'PAUSED', 'COMPLETED', 'CANCELLED', 'EXPIRED')),
    start_time TIMESTAMPTZ,
    end_time TIMESTAMPTZ,
    allocated_duration_minutes INTEGER NOT NULL CHECK (allocated_duration_minutes > 0),
    planned_end_time TIMESTAMPTZ,
    paused_at TIMESTAMPTZ,
    total_paused_seconds INTEGER NOT NULL DEFAULT 0,
    applied_hourly_rate NUMERIC(10, 2) NOT NULL,
    applied_rate_name VARCHAR(100) NOT NULL,
    package_name_snapshot VARCHAR(100),
    gst_percentage_snapshot NUMERIC(5, 2) NOT NULL DEFAULT 18.00,
    total_amount NUMERIC(10, 2) NOT NULL DEFAULT 0.00,
    payment_status VARCHAR(50) NOT NULL CHECK (payment_status IN ('PENDING', 'PAID', 'REFUNDED')),
    notes TEXT,
    state_version INTEGER NOT NULL DEFAULT 1,
    created_at TIMESTAMPTZ NOT NULL DEFAULT NOW(),
    updated_at TIMESTAMPTZ NOT NULL DEFAULT NOW(),
    CONSTRAINT uq_gaming_session_device_composite UNIQUE (id, device_id)
);

-- Partial Unique Index: Exactly one active session per PC
CREATE UNIQUE INDEX uq_single_active_session_per_device
ON gaming_sessions (device_id)
WHERE session_status IN ('CREATED', 'ACTIVE', 'PAUSED');
```

### 5. `session_extension_requests`
```sql
CREATE TABLE IF NOT EXISTS session_extension_requests (
    id UUID PRIMARY KEY DEFAULT gen_random_uuid(),
    session_id UUID NOT NULL,
    device_id UUID NOT NULL,
    requested_duration_minutes INTEGER NOT NULL CHECK (requested_duration_minutes > 0),
    extension_price NUMERIC(10, 2) NOT NULL DEFAULT 0.00,
    request_status VARCHAR(50) NOT NULL CHECK (request_status IN ('PENDING', 'APPROVED', 'REJECTED')),
    requested_at TIMESTAMPTZ NOT NULL DEFAULT NOW(),
    resolved_at TIMESTAMPTZ,
    resolved_by_user_id UUID REFERENCES users(id) ON DELETE RESTRICT,
    notes TEXT,
    CONSTRAINT fk_session_extension_composite FOREIGN KEY (session_id, device_id)
        REFERENCES gaming_sessions(id, device_id) ON DELETE RESTRICT
);

-- Partial Unique Index: At most one pending extension per session
CREATE UNIQUE INDEX uq_single_pending_extension_per_session
ON session_extension_requests (session_id)
WHERE request_status = 'PENDING';
```

### 6. `session_invoices` & `session_payments` (Reconciled Financial Ledger)
Enforces the Master Document's explicit invoice/payment separation:
```sql
CREATE TABLE IF NOT EXISTS session_invoices (
    id UUID PRIMARY KEY DEFAULT gen_random_uuid(),
    session_id UUID NOT NULL REFERENCES gaming_sessions(id) ON DELETE RESTRICT,
    invoice_number VARCHAR(100) NOT NULL UNIQUE,
    subtotal NUMERIC(10, 2) NOT NULL,
    discount_amount NUMERIC(10, 2) NOT NULL DEFAULT 0.00,
    tax_amount NUMERIC(10, 2) NOT NULL,
    total_amount NUMERIC(10, 2) NOT NULL,
    currency VARCHAR(10) NOT NULL DEFAULT 'INR',
    invoice_status VARCHAR(50) NOT NULL CHECK (invoice_status IN ('DRAFT', 'ISSUED', 'PAID', 'CANCELLED', 'REFUNDED')),
    created_at_utc TIMESTAMPTZ NOT NULL DEFAULT NOW(),
    updated_at_utc TIMESTAMPTZ NOT NULL DEFAULT NOW()
);

CREATE TABLE IF NOT EXISTS session_payments (
    id UUID PRIMARY KEY DEFAULT gen_random_uuid(),
    invoice_id UUID NOT NULL REFERENCES session_invoices(id) ON DELETE RESTRICT,
    session_id UUID NOT NULL REFERENCES gaming_sessions(id) ON DELETE RESTRICT,
    idempotency_key VARCHAR(100) NOT NULL UNIQUE,
    amount NUMERIC(10, 2) NOT NULL CHECK (amount != 0), -- negative for refunds
    payment_method VARCHAR(50) NOT NULL CHECK (payment_method IN ('CASH', 'UPI', 'CARD', 'WALLET')),
    payment_reference VARCHAR(100),
    payment_status VARCHAR(50) NOT NULL CHECK (payment_status IN ('PENDING', 'COMPLETED', 'FAILED', 'REFUNDED')),
    recorded_by_user_id UUID REFERENCES users(id) ON DELETE RESTRICT,
    paid_at_utc TIMESTAMPTZ NOT NULL DEFAULT NOW(),
    created_at_utc TIMESTAMPTZ NOT NULL DEFAULT NOW()
);

-- Database-Level Immutability Trigger
CREATE OR REPLACE FUNCTION fn_protect_session_payments_immutability()
RETURNS TRIGGER AS $$
BEGIN
    IF TG_OP = 'DELETE' THEN
        RAISE EXCEPTION 'Financial payment records are immutable and cannot be deleted (Payment ID: %)', OLD.id;
    END IF;

    IF TG_OP = 'UPDATE' THEN
        IF OLD.payment_status IN ('COMPLETED', 'REFUNDED') THEN
            RAISE EXCEPTION 'Settled payment transactions are immutable and cannot be modified (Payment ID: %)', OLD.id;
        END IF;
    END IF;

    RETURN NEW;
END;
$$ LANGUAGE plpgsql;

CREATE TRIGGER trg_session_payments_immutability
BEFORE UPDATE OR DELETE ON session_payments
FOR EACH ROW
EXECUTE FUNCTION fn_protect_session_payments_immutability();
```

### 7. `session_events` (Append-Only Chronological Event Sourcing)
```sql
CREATE TABLE IF NOT EXISTS session_events (
    id UUID PRIMARY KEY DEFAULT gen_random_uuid(),
    session_id UUID NOT NULL REFERENCES gaming_sessions(id) ON DELETE RESTRICT,
    event_type VARCHAR(50) NOT NULL,
    actor VARCHAR(100) NOT NULL,
    reason TEXT,
    event_metadata JSONB,
    occurred_at_utc TIMESTAMPTZ NOT NULL DEFAULT NOW()
);
CREATE INDEX ix_session_events_session_id ON session_events(session_id, occurred_at_utc);
```

---

## 6. Implementation Alignment with Master Workflows

### 6.1 Session Lifecycle State Machine (Step 5)
```
[AVAILABLE] 
     │
     ▼ (Select PC, Customer/Guest, Rate/Package)
[CREATED] (Atomic creation, idempotency key, unique constraint check)
     │
     ▼ (Verify Payment / Admin Override)
[ACTIVE] (Dispatches UNLOCK command via device_commands, timer begins)
     │
     ├──────────────┬────────────────────────┐
     ▼ (Pause)      ▼ (Extend Time)          ▼ (Timer Expired)
  [PAUSED]     [PENDING EXTENSION]       [EXPIRED]
     │              │                        │
     ▼ (Resume)     ▼ (Approve/Reject)       │
  [ACTIVE] ◄────────┘                        │
     │                                       │
     └───────────────────────────────────────┘
     │
     ▼ (End Session / Force Terminate)
[COMPLETED] / [CANCELLED] (Final invoice generated, DISPATCH LOCK command, PC released to AVAILABLE)
```

### 6.2 Desired vs Observed Kiosk State Workflow (Step 6)
- **Separation of Dimensions:**
  - Connectivity: `Online` / `Offline` (derived by heartbeat freshness).
  - Agent Health: `Healthy` / `Degraded` / `Stopped` (from service heartbeat telemetry).
  - Kiosk State: `Locked` / `Unlocked` / `Transitioning` / `Error` (reported by interactive overlay).
  - Session State: `None` / `Created` / `Active` / `Paused` / `Completed` (managed by server).
- **Command Lifecycle:** `Requested` → `Queued` → `Delivered` → `Acknowledged` → `Applied` (or `Failed`/`Expired`).
- **Security Boundary:** Zero kernel hooks, zero DLL injection. Layered defense combines:
  1. Registry Kiosk Policies (`DisableTaskMgr = 1`, `DisableLockWorkstation = 1`).
  2. Fullscreen Topmost WPF Kiosk window in Session 1+.
  3. Session 0 Service watchdog monitoring process health.
  4. Named Pipe IPC (`\\.\pipe\GamingCafe_IPC`) protected by strict DACL (`SYSTEM`, `BUILTIN\Administrators`, `INTERACTIVE`).
  5. Emergency PIN override (`Ctrl + Alt + F12`).

### 6.3 Financial Calculations & Invoicing (Step 7)
- Authoritative server-side decimal math in Indian Standard Time (`Asia/Kolkata`).
- Dynamic rate determination: Weekday vs Weekend, Peak hours (18:00–22:00 IST), Prepaid Package flat rates.
- 18% GST itemized breakdown: `Subtotal + GST = Total`.
- Idempotency enforced on payments to prevent double-charging.
- Signed refunds (`amount < 0`) creating new immutable ledger records.

### 6.4 Admin Frontend (Step 8)
- [SessionsPage.tsx](file:///c:/Users/Roope/OneDrive/Desktop/Gaming_cafe/frontend/GamingCafeAdmin/src/pages/SessionsPage.tsx) integrates:
  - Live PC grid with status indicators, customer names, allocated packages, and time progress bars.
  - New Session creation modal with customer picker / guest mode and dynamic package rates.
  - Pause, Resume, Extend Time, and End Session action triggers.
  - Real-time SignalR push updates (`ActiveSessionsUpdated`, `SessionUpdated`).

---

## 7. Next Steps & Approval Decision

In strict accordance with the instructions:
> *"First produce the folder mapping and schema reconciliation report. Wait for approval before destructive restructuring or database migration. Then implement incrementally within the existing project."*

### Items Submitted for Review:
1. **Existing-versus-Target Folder Mapping** (Section 3).
2. **Reconciled Business Schema & Migration SQL** (Section 5) featuring `customers`, `session_rates`, `session_packages`, `gaming_sessions`, `session_extension_requests`, `session_invoices`, `session_payments`, and `session_events`.
3. **Master Document Alignment** for guest mode, command dispatching via the 17 infrastructure tables, and invoice/payment separation.

**Status:** Awaiting review and approval to proceed with the incremental implementation.
