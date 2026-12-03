# Project Status Report — Gaming Cafe Management System

**Repository:** `Gaming__software-` (branch `main`, HEAD `2b03d6d`)  
**Audit Date:** 2026-12-01  
**Audit Scope:** Read-only end-to-end technical audit of the latest checked-out codebase.

---

## 1. Project Overview
The Gaming Cafe Management System (GCMS) is a LAN-first Windows gaming cafe platform comprising:
- **Backend API (`backend/GamingCafeApi/`)**: ASP.NET Core .NET 10 Web API, EF Core + Npgsql (PostgreSQL), SignalR (`/hubs/agent`), Serilog, JWT + RBAC.
- **Admin Frontend (`frontend/GamingCafeAdmin/`)**: React 18 + TypeScript + Vite (`index.html` wired to backend + separate `operations.html`/`shared-ui` demo shell).
- **Windows Client Suite (`client/`)**:
  - `client/GamingCafeClientAgent/` (.NET 10 Windows Worker Service)
  - `client/GamingCafeLockScreen/` (.NET 10 WPF interactive desktop companion)
  - `client/GamingCafeAgentSetup/` (.NET 10 WPF 6-step setup wizard)
  - `client/GamingCafeClientShared/` (Shared DTOs, SignalR/IPC contracts, constants)
- **Database (`Database/`)**: `01_schema.sql` (17 infrastructure tables), `04_business_session_schema.sql` (7 business tables + `session_transactions` view), `02_seeds.sql`.
- **Tests (`Tests/`)**: `BackendTests`, `ClientTests`, `IntegrationTests`, `SecurityTests` (51/51 passing).
- **Deployment (`Deployment/`)**: PowerShell firewall, server, client suite, and kiosk hardening scripts + safe config templates.

---

## 2. Actual Repository Structure (Tracked vs Leftover Local)
`GamingCafe.slnx` and `GamingCafe.sln` reference the **tracked** structure:
```text
Gaming__software-/
├── backend/GamingCafeApi/          # Tracked ASP.NET Core .NET 10 API (Program.cs, Controllers, Services, Hubs, Repositories)
├── client/
│   ├── GamingCafeClientShared/     # Tracked shared DTOs & contracts
│   ├── GamingCafeClientAgent/      # Tracked Windows Service agent
│   ├── GamingCafeLockScreen/       # Tracked WPF lock screen companion
│   └── GamingCafeAgentSetup/       # Tracked WPF 6-step setup wizard
├── frontend/GamingCafeAdmin/       # Tracked React 18 + TS + Vite Admin UI (+ shared-ui/ demo entry)
├── Database/                       # Tracked SQL schemas, rollback & seeds
├── Deployment/                     # Tracked PowerShell scripts & templates
├── Documentation/                  # Existing phase & audit docs
├── Tests/
│   ├── BackendTests/               # GamingCafe.Api.Tests (21 tests)
│   ├── ClientTests/                # GamingCafe.Agent.Tests (11 tests)
│   ├── IntegrationTests/           # GamingCafe.IntegrationTests (7 tests)
│   └── SecurityTests/              # GamingCafe.SecurityTests (12 tests)
├── GamingCafe.slnx / GamingCafe.sln
└── Directory.Build.props / nuget.config / .gitignore
```
**Structural Anomaly Observed:** Untracked/ignored leftover folders (`src/`, `Tests/GamingCafe.*`, `Tools/GamingCafe.DeviceSimulator/`, `.local/`, `.env`, `frontend/package-lock.json`) still exist alongside the tracked `backend/` + `client/` + `Tests/*Tests/` layout, and `backend/GamingCafeApi/logs/server-20261201.log` is currently tracked in Git.

---

## 3. Module Status Summary
- **Implemented & Verified (Core Technical Platform):** Auth/RBAC, Device Registration & Approval, X.509 RSA-2048 Challenge-Response (`VerifyChallengeSignature`), SignalR `AgentHub` & `DeviceTimeoutBackgroundService`, Customer CRUD (`CustomerController` + `CustomerPage`), Session Lifecycle APIs & Timer Background Service, PostgreSQL 17+7 schema.
- **Partially Implemented:**
  - **Admin Dashboard (`frontend/GamingCafeAdmin/`):** 12 operational pages exist (`index.html`), while `operations.html` (`shared-ui/`) is a disconnected Zustand/demo UI (`demo.ts`).
  - **Billing & POS:** Backend services & DB tables (`session_invoices`, `session_payments`) exist, but no `BillingController` or `BillingPage.tsx` UI exists.
  - **Session Extension:** Backend + LockScreen `+30m` + `SessionsPage` polling exist, but `SessionsPage.tsx` polls every 4s instead of using SignalR `ExtensionRequestReceived`, and LockScreen does not display extension pricing.
  - **Client Agent:** Core lifecycle works, but `AgentHub.SendHeartbeat` has no monotonic sequence/ACK, `ApiClient` swallows errors silently, `OnExtensionRequested` is `async void`, `HardwareMonitor` uses fabricated GPU / `SYSTEM` user, and `BackendDeviceId` is in plaintext `agent_config.json`.
- **Not Implemented:** Food & Beverage, Bookings, Games Library, Tournaments, Reports UI/API, Notifications Center, Device Maintenance Mode.

---

## 4. Overall Status
**NOT PRODUCTION READY.** Core backend + RSA device auth + automated tests (51/51) pass, but physical Windows 11 / 10-PC LAN / LockScreen / anti-cheat verification has not been run, Billing/Reports/Maintenance are incomplete, and `client/` lacks the ClientAgent reliability/heartbeat-ACK/SignalR-patch updates.
