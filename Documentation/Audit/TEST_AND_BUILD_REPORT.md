# Test and Build Report

**Repository:** `Gaming__software-` (HEAD `2b03d6d`)  
**Audit Date:** 2026-12-01  

---

## 1. Backend & Client `.NET 10` Build and Test Results
Ran from `C:\Users\Roope\OneDrive\Desktop\Gamingcafe1\Gaming__software-`:

- **Command:** `dotnet restore .\GamingCafe.slnx -m:1` -> **PASSED**
- **Command:** `dotnet build .\GamingCafe.slnx -m:1 --no-restore` -> **PASSED (0 Warning(s), 0 Error(s))** across all 9 projects (`GamingCafe.Shared`, `GamingCafe.Api`, `GamingCafe.AgentSetup`, `GamingCafe.ClientAgent`, `GamingCafe.LockScreen`, `GamingCafe.Api.Tests`, `GamingCafe.Agent.Tests`, `GamingCafe.IntegrationTests`, `GamingCafe.SecurityTests`).
- **Command:** `dotnet test .\GamingCafe.slnx -m:1 --no-build` -> **PASSED (51/51 Passed, 0 Failed, 0 Skipped)**:
  - `Tests/BackendTests/` (`GamingCafe.Api.Tests`): **21/21 Passed**
  - `Tests/ClientTests/` (`GamingCafe.Agent.Tests`): **11/11 Passed**
  - `Tests/IntegrationTests/` (`GamingCafe.IntegrationTests`): **7/7 Passed**
  - `Tests/SecurityTests/` (`GamingCafe.SecurityTests`): **12/12 Passed**

---

## 2. Frontend (`frontend/GamingCafeAdmin/`) Build & Audit
- **Command:** `npm run build` (`tsc && vite build`) -> **PASSED in 15.84s** (`3,587` modules transformed; produced `dist/index.html` and `dist/operations.html`).
- **Command:** `npm audit` -> **3 Vulnerabilities** (2 Moderate: `react-router` / `react-router-dom`; 1 High: `zod <4.6.6`).
- **Frontend Automated Tests:** **NOT IMPLEMENTED** (no Vitest/Jest/Playwright test script in `package.json`).

---

## 3. NuGet Vulnerability Scan
- **Command:** `dotnet list .\GamingCafe.slnx package --vulnerable --include-transitive`:
  - `GamingCafe.ClientAgent`, `GamingCafe.Agent.Tests`, `GamingCafe.IntegrationTests`: `Microsoft.AspNetCore.SignalR.Common 10.0.0` (**High**, `GHSA-334f-vvp4-7g6p`).
  - `GamingCafe.Api`, `GamingCafe.Api.Tests`, `GamingCafe.IntegrationTests`, `GamingCafe.SecurityTests`: `Microsoft.OpenApi 2.0.0` (**High**, `GHSA-v5pm-xwqc-g5wc`), `System.Security.Cryptography.Pkcs 9.0.0` (**High** `GHSA-846f-f764-76mx`, **Moderate** `GHSA-2fmv-rv2c-59x7`).

---

## 4. Blocked / Untested Environments
- **BLOCKED (Environment):** Physical / VMware Windows 11 interactive desktop verification of `GamingCafe.LockScreen` (`Session 0 -> Session 1` launch, fullscreen games, anti-cheat matrix) — not executed in this audit.
- **BLOCKED (Environment):** 10-PC physical LAN test with HTTPS/TLS (`SslMode=VerifyFull`) and PostgreSQL backup/restore drill — not executed in this audit.
