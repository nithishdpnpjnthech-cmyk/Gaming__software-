# Gaming Cafe Management System (GCMS) – Architecture Guide

## 1. High-Level System Architecture

The Gaming Cafe Management System (GCMS) is an enterprise-grade, distributed client-server platform engineered specifically for modern cyber cafes, esports arenas, and PC gaming centers.

```
 +-------------------------------------------------------------------------+
 |                          LAN / WAN Boundary                             |
 +-------------------------------------------------------------------------+
                                      |
       +------------------------------+------------------------------+
       |                                                             |
+------v-----------------------------+             +-----------------v---------------+
| Admin Operator Workstation         |             | Gaming Station Client Agent     |
| (Browser: Chrome / Edge / Firefox) |             | (Windows Background Service)    |
| - Single Page App (React 18 + TS)  |             | - Local Identity (X.509 cert)   |
| - SignalR WebSockets Live Updates  |             | - Windows DPAPI Encrypted Vault |
| - REST API Management Dashboard    |             | - Strict Hardware Telemetry (5s)|
| - Real-time Remote Commands        |             | - Allowlisted Command Executor  |
+------------------------------------+             +---------------------------------+
       |                              \                           /
  HTTPS| / WSS                         \                         / HTTPS / WSS
       |                                \                       /
+------v---------------------------------v---------------------v---------------------+
|                     ASP.NET Core Web API Server (.NET 10)                          |
|  - Kestrel High-Performance LAN Listener (HTTPS / Port 5000 / 5001)               |
|  - Rate Limiter & Security Header Hardening Middleware                             |
|  - JWT Authentication & Granular RBAC Authorization (SuperAdmin/Admin/Staff)      |
|  - SignalR Agent Hub (/hubs/agent) with Device Grouping & Connection Tracking      |
|  - Cryptographic Challenge-Response Device Enrollment Verification                 |
|  - Device Timeout Monitor Background Service (Configurable 5s Heartbeat Eviction) |
|  - Centralized Serilog Structured Logging & Audit Trail Engine                     |
+-----------------------------------------------------------------------------------+
                                         |
                                  Npgsql / EF Core
                                         |
+----------------------------------------v------------------------------------------+
|                     PostgreSQL Database Engine (17 ERD Tables)                    |
|  - Strict relational design, JSONB telemetry, INET/MACADDR network datatypes       |
|  - High-throughput indexing on heartbeats, connection logs, commands & audits     |
+-----------------------------------------------------------------------------------+
```

---

## 2. Core Architectural Principles

1. **Strict Greenfield Separation**: Zero runtime or compile-time dependencies on legacy prototypes.
2. **Deterministic Device Identity**:
   - `device_code`: Client-generated hardware-bound identifier (`PC-XXXXXX`).
   - `devices.id`: Backend-generated cryptographic UUID primary key.
3. **Zero-Trust Device Authentication**:
   - Device enrollment issues an isolated RSA-2048 / SHA256 self-signed X.509 certificate to Windows Certificate Store (`CurrentUser\My`).
   - Authentications require nonced challenge-response signing (`SHA256withRSA`).
   - Private keys never leave the gaming PC.
4. **Calculated Presence**:
   - Devices are marked `ONLINE` only if a validated heartbeat (`/hubs/agent` or `/api/devices/{id}/heartbeat`) occurred within the configured timeout window (default: 15s).
   - `DeviceTimeoutBackgroundService` evaluates heartbeats and broadcasts state transitions automatically.
5. **Defense-in-Depth Command Execution**:
   - Command dispatching validates against an immutable allowlist (`WAKE`, `SHUTDOWN`, `RESTART`, `SLEEP`, `HIBERNATE`, `LOCK`, `UNLOCK`, `GET_STATUS`).
   - Injections, arbitrary batch scripts, and dynamic command strings are rejected upfront by both API and Client Agent.

---

## 3. Communication Protocols

| Channel | Transport | Security | Purpose |
|---|---|---|---|
| REST Management API | HTTPS | TLS 1.3 / JWT Bearer | Operator CRUD, settings, audit trail, reports |
| REST Device Registration | HTTPS | TLS 1.3 / Ephemeral | Initial handshake, certificate submission |
| REST Device Challenge | HTTPS | TLS 1.3 / Crypto Nonce | Device authentication challenge issuance |
| SignalR Agent Hub | WSS | TLS 1.3 / JWT Bearer | Sub-second command dispatch, live telemetry stream |
| Local IPC | Named Pipes / DPAPI | Windows ACLs | Setup Wizard to Client Agent configuration transfer |

---

## 4. Scalability & Resilience

- **Stateless Web API Layer**: Easily horizontally scaled across multiple nodes behind a reverse proxy (e.g., NGINX / HAProxy) with sticky sessions or Redis SignalR backplane.
- **Batched Database Commits**: Heartbeat logs and connection sessions use indexed inserts with foreign keys enforcing referential integrity.
- **Failover & Autonomous Recovery**: The Windows Client Agent implements exponential backoff with jitter (5s up to 60s) to gracefully handle server restarts or LAN outages without overwhelming the API server.
