# Gaming Cafe Management System — Deployment Verification Report

**Date:** 2026-12-02  
**Target Platform:** Windows `win-x64` (self-contained .NET 10 + PostgreSQL 18 + React/Vite)  
**Release Root:** `Release/GamingCafe/`

---

## 1. Passed Verification Items

| # | Check | Verification Evidence |
|---|---|---|
| 1 | **Server Package Contents** | `Release/GamingCafe/Server/` verified with `GamingCafe.Api.exe`, `GamingCafe.Api.dll`, `GamingCafe.Shared.dll`, `wwwroot/index.html` (+ CSS/JS bundle, no `operations.html`), `Database/`, `Scripts/`, `Firewall/`, and `Templates/`. |
| 2 | **Client Package Contents** | `Release/GamingCafe/Client/` verified with `Agent/GamingCafe.ClientAgent.exe` (single-file), `LockScreen/GamingCafe.LockScreen.exe` + WPF native runtime DLLs (`wpfgfx_cor3.dll`, `PresentationNative_cor3.dll`, `D3DCompiler_47_cor3.dll`, `PenImc_cor3.dll`, `vcruntime140_cor3.dll`), `Setup/GamingCafeAgentSetup-x64.exe` (bundling `ClientAgent` payload), and `Scripts/` (`Install-ClientSuite.ps1`, `Uninstall-ClientSuite.ps1`, `Apply-LockScreenHardening.ps1`). |
| 3 | **Self-Contained `win-x64` (No SDK Required)** | `coreclr.dll` present in `Release/GamingCafe/Server/`, `GamingCafe.Api.runtimeconfig.json` embeds `Microsoft.NETCore.App` `10.0.15` + `Microsoft.AspNetCore.App` `10.0.15`, and all 3 Client binaries are single-file self-contained `win-x64` executables. |
| 4 | **Configurable LAN Hostname / IP** | `AgentConfig` validates and uses configurable `ServerHost` + `ServerPort` + `UseHttps=true`; `agent_config.template.json` uses `{{SERVER_LAN_IP}}`; `appsettings.template.json` binds `https://0.0.0.0:{{SERVER_PORT}}`; frontend `api.ts` / `signalr.ts` use `VITE_API_BASE_URL` or `window.location.origin` (HTTPS required in production). |
| 5 | **Server Package Live Startup & Health** | Launched `Release/GamingCafe/Server/GamingCafe.Api.exe` against PostgreSQL 18 (`gamingcafe_gcms`), confirmed `Program.cs` does not call `EnsureCreated()` or unapproved auto-migrations, probed `/api/health` (`HTTP 200`, `{"status":"Healthy","databaseConnected":true,"activeConnections":1}`) and `/` (`HTTP 200`, `412` bytes), and stopped cleanly. |
| 6 | **NotificationOutboxDispatcher Reliability** | `NotificationOutboxDispatcher_DeliversAndRetriesWithBackoffOnFailure` verified: exponential backoff on transient failure, duplicate delivery protection (skips `DELIVERED`), restart recovery (new instance delivers pre-existing `PENDING` row), and `FAILED` transition after exhausting `MaxAttempts`. |
| 7 | **Financial & PostgreSQL Transaction Behavior** | `BillingServiceTests` and `PostgreSqlIntegrationTests` verified explicit cash confirmation, partial payments, failure recording, idempotency, append-only `session_payments` ledger trigger, and concurrent-transaction optimistic locking preventing double payment. |
| 8 | **Full .NET Test Suite** | `dotnet test .\GamingCafe.slnx -m:1`: **76/76 passed** (`GamingCafe.Api.Tests` 34/34, `GamingCafe.Agent.Tests` 21/21, `GamingCafe.IntegrationTests` 9/9, `GamingCafe.SecurityTests` 12/12). |
| 9 | **Frontend Tests, Build & Security Audits** | `npm test`: **2/2 passed** (`BillingPage`, `SessionsPage`); `npm run build`: **passed**; `npm audit`: **0 vulnerabilities**; `dotnet list .\GamingCafe.slnx package --vulnerable --include-transitive`: **0 vulnerabilities** across all 9 projects. |
| 10 | **SHA-256 Artifact Checksums** | Generated `Release/GamingCafe/SHA256SUMS.txt` covering all primary Server and Client release binaries. |

---

## 2. Failed Items

- **None** in software build, packaging, unit/integration/security tests, or vulnerability scans.

---

## 3. Blocked Items

- **Physical Multi-PC LAN Execution:** Not executable from this single-workstation environment (requires physical Server PC, separate Admin PC, and 3+ Gaming PCs connected over a cafe LAN switch/router).

---

## 4. Not-Yet-Physically-Tested Items

Pending physical execution using [Physical_LAN_Acceptance_Checklist.md](file:///C:/Users/Roope/OneDrive/Desktop/Gamingcafe1/Gaming__software-/Documentation/Project/Physical_LAN_Acceptance_Checklist.md):
- `LAN-01`: Fresh Agent enrollment & certificate pinning across 3 physical Gaming PCs.
- `LAN-02` – `LAN-05`: End-to-end session start/unlock, cash/partial/failure billing, extension approval, and maintenance mode blocking from a separate Admin PC.
- `LAN-06` – `LAN-07`: Ethernet cable unplug/reconnect SignalR recovery and reboot Lock Screen watchdog behavior on physical Windows 10/11 Pro stations.
- `LAN-08`: 10-station concurrent soak test (2+ hours).
- `LAN-09`: `Backup-Database.ps1` and `Restore-Database.ps1` disaster-recovery drill on the physical Server PC.

---

## 5. Overall Readiness Assessment

- **Software Implementation & Release Packaging Readiness:** **PASSED**
- **Physical Deployment & Operational Acceptance:** **PENDING** (must be executed on physical cafe hardware before live production go-live)
