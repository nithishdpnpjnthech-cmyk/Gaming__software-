# 02 — Project Structure Audit

**Audit Date**: 2026-11-30  
**Repository Root**: `C:\Users\Roope\OneDrive\Desktop\Gaming_cafe`

---

> **Layout note (added after the Stage 1 restructure).** Section 1 below is a point-in-time snapshot taken on 2026-11-30
> of an earlier layout (`src/`, `frontend/gamingcafe-admin`, `Tests/GamingCafe.*`) and is kept unchanged as audit evidence.
> The repository now looks like this; the full old-to-new mapping is in
> [IMPLEMENTATION_TRACKER.md](../IMPLEMENTATION_TRACKER.md).
>
> ```text
> Gaming__software-/
> ├── Backend/            ASP.NET Core API (GamingCafe.Api.csproj directly inside)
> │   └── Tests/          BackendTests, IntegrationTests, SecurityTests
> ├── Frontend/           React admin console (Vite + TypeScript)
> ├── Client/             Agent, LockScreen, Setup, Shared, Tests
> ├── Release/            empty in git (.gitkeep); build output goes here
> ├── Documentation/      guides, audits, Archive/
> ├── Scripts/            Database, Deployment, Tools, Tests
> └── GamingCafe.slnx, Directory.Build.props, nuget.config, Readme.md
> ```

## 1. Directory Tree at Audit Time (Excluding `bin/`, `obj/`, `node_modules/`, `.git/`)

```text
Gaming_cafe/
├── .dotnet/                          # Local .NET SDK/template cache inside workspace
├── .gitignore
├── Directory.Build.props             # Suppresses NuGet vulnerability warnings (NU1901-NU1904)
├── GamingCafe.sln                    # Classic Visual Studio solution
├── GamingCafe.slnx                   # Modern XML solution file (duplicate)
├── nuget.config
├── README.md
├── Scripts/Database/
│   ├── README.md
│   ├── Backup/                       # Empty directory
│   ├── Scripts/
│   │   ├── 01_schema.sql             # Authoritative 17 infrastructure tables
│   │   ├── 03_session_schema.sql     # Legacy Phase 12 schema (conflicts with 04)
│   │   ├── 04_business_session_schema.sql
│   │   └── 04_business_session_schema_rollback.sql
│   └── Seeds/
│       └── 02_seeds.sql
├── Scripts/Deployment/
│   ├── Certificates/                 # Empty
│   ├── Client/                       # Empty
│   ├── Documentation/                # Empty
│   ├── Firewall/
│   │   ├── Configure-Firewall.ps1
│   │   ├── Remove-Firewall.ps1
│   │   └── Test-Connectivity.ps1
│   ├── Scripts/
│   │   ├── Apply-GamingPCPolicy.ps1
│   │   ├── Restore-GamingPCPolicy.ps1
│   │   └── Set-UsbPeripheralPolicy.ps1
│   └── Server/                       # Empty
├── Documentation/
│   ├── (*.md — 15 root docs including API.md, Architecture.md, ProductionHardeningAssessment.md, etc.)
│   └── Phase21/                      # 14 Phase 21 design, audit, and validation docs
├── frontend/
│   └── gamingcafe-admin/
│       ├── dist/                     # Committed frontend build artifacts
│       ├── public/
│       ├── src/                      # React + TypeScript + Tailwind + SignalR
│       ├── index.html, package.json, package-lock.json, tailwind.config.js, tsconfig.json, vite.config.ts
├── Release/
│   ├── AdminDashboard/               # Has 3 stale/duplicate asset bundle hashes in assets/
│   ├── Client/
│   │   ├── GamingCafeAgentSetup-x64.exe (216.7 MB)
│   │   └── README.md
│   ├── Documentation/                # Duplicate copies of Documentation/*.md
│   └── Server/
│       ├── BuildHost-net472/         # Stray Roslyn/MSBuild design-time artifact
│       ├── BuildHost-netcore/        # Stray Roslyn/MSBuild design-time artifact
│       ├── Scripts/Database/                 # Synced SQL scripts & seeds
│       ├── GamingCafe.Api.exe        # 117.5 MB binary (duplicate #1)
│       ├── GamingCafe.Server.exe     # 117.4 MB binary (duplicate #2)
│       ├── GamingCafe.Api.pdb, GamingCafe.Shared.pdb
│       ├── appsettings.json          # CONTAINS PLAINTEXT DEFAULT SECRETS
│       ├── appsettings.template.json
│       ├── web.config                # References GamingCafe.Api.exe
│       └── (*.ps1 deployment scripts)
├── src/
│   ├── GamingCafe.AgentSetup/        # WPF Setup Wizard + orphaned CustomerOverlayWindow.xaml
│   ├── GamingCafe.Api/               # ASP.NET Core 10 Backend API + SignalR Hub
│   │   ├── Authentication/, BackgroundServices/, Controllers/, Data/, Hubs/, Interfaces/, Middleware/, Models/, Properties/, Repositories/, Services/
│   │   ├── Authorization/, Configuration/, DTOs/, Extensions/, HealthChecks/, Logging/, Migrations/, Validators/  (ALL 8 ARE EMPTY!)
│   ├── GamingCafe.ClientAgent/       # Windows Service Worker
│   │   └── publish/                  # 76.9 MB published binaries embedded into AgentSetup
│   └── GamingCafe.Shared/            # Shared DTOs, Contracts, Constants + unused Class1.cs
└── Tests/
    ├── GamingCafe.Agent.Tests/       # AgentTests.cs + unused UnitTest1.cs
    ├── GamingCafe.Api.Tests/         # 3 test files + unused UnitTest1.cs
    ├── GamingCafe.IntegrationTests/  # 1 test file + unused UnitTest1.cs
    └── GamingCafe.SecurityTests/     # 2 test files + unused UnitTest1.cs
```

---

## 2. Structural & Hygiene Findings

| Category | Finding | Technical Impact |
| :--- | :--- | :--- |
| **Duplicate Solution Files** | Both `GamingCafe.sln` and `GamingCafe.slnx` exist at root. | Risk of project membership drift between IDE and CLI builds. |
| **Duplicate & Stale Server Binaries** | `Release/Server/` contains both `GamingCafe.Api.exe` (117.5 MB) and `GamingCafe.Server.exe` (117.4 MB). `Start-Server.ps1` runs `GamingCafe.Server.exe`, while `web.config` points to `GamingCafe.Api.exe`. Both predate Phase 21 edits. | Operators can easily launch an outdated binary or configure firewall rules against the wrong executable. |
| **Build Artifacts in `Release/Server/`** | `BuildHost-net472/`, `BuildHost-netcore/`, and `.pdb` debug symbols are inside `Release/Server/`. | Bloats deployment footprint and exposes internal symbol metadata. |
| **Stale Multi-Version Bundles in `Release/AdminDashboard/assets/`** | Contains 3 sets of hashed JS/CSS bundles (`index-CWZPtfMn.css`, `index-CXLWZRgs.css`, `index-Dfda1g3x.css`, etc.). | Indicates incremental copies without cleaning target folder first. |
| **Build Artifacts Inside `src/`** | `Client/Agent/publish/` (76.9 MB) is stored under `src/` and embedded via relative path into `GamingCafe.AgentSetup.csproj`. | Pollutes source tree; breaks if `ClientAgent` wasn't pre-published to that folder before building `AgentSetup`. |
| **Sensitive/Default Secrets in Repo** | `Release/Server/appsettings.json` and `Backend/appsettings.json` contain plaintext DB password `postgres` and placeholder JWT `SecretKey`. | Critical security exposure if deployed as-is or pushed to a remote repository. |
| **Suppressed Security Warnings** | `Directory.Build.props` sets `<NoWarn>$(NoWarn);NU1901;NU1902;NU1903;NU1904</NoWarn>`. | Silences known NuGet CVE vulnerability advisories during build. |
| **Production Dependency on InMemory EF** | `GamingCafe.Api.csproj` includes `Microsoft.EntityFrameworkCore.InMemory` and `Program.cs` has a `UseInMemoryDatabase` flag. | Increases production attack/misconfiguration surface if `UseInMemoryDatabase: true` is accidentally set. |
| **Incorrect Separation of Concerns** | `CustomerOverlayWindow.xaml` (kiosk/customer session overlay) is placed inside `GamingCafe.AgentSetup` (the one-time installer wizard). | Cannot run independently as a lightweight interactive desktop companion without bundling the 216 MB installer. |
| **Unused / Empty Scaffolding** | `Client/Shared/Class1.cs`, 4× `Tests/*/UnitTest1.cs`, 8 empty folders in `Backend/`, and 4 empty folders in `Scripts/Deployment/`. | Creates false impression of implemented modules (e.g., `HealthChecks/`, `Validators/`, `Migrations/`, `Authorization/`). |
| **Legacy Conflicting SQL Script** | `Scripts/Database/Scripts/03_session_schema.sql` coexists alongside `04_business_session_schema.sql`. | Running `03` before `04` causes `session_transactions` table-vs-view collision. |
| **Circular Project Dependencies** | **None found.** Dependency graph is acyclic: `Shared` <- (`Api`, `ClientAgent`, `AgentSetup`). | Clean dependency direction. |
