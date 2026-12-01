# Gaming Cafe repository recovery and verification

December 1, 2026

## Repository audit and layout

The existing solution had five application projects, four xUnit projects, and 12 React page files before this work. The API covered administration, authentication, device operations, and sessions. The Windows client consisted of the background Agent, the WPF Lock Screen, and the WPF Setup Wizard. The shipped database installation used versioned SQL scripts.

```text
Gaming__software-/
  backend/GamingCafeApi/
  client/
    GamingCafeClientAgent/
    GamingCafeLockScreen/
    GamingCafeAgentSetup/
    GamingCafeClientShared/
  frontend/GamingCafeAdmin/
  Database/{Scripts,Seeds}/
  Deployment/{Scripts,Templates,Firewall}/
  Documentation/
  Tests/
    BackendTests/
    ClientTests/
    IntegrationTests/
    SecurityTests/
  GamingCafe.sln
  GamingCafe.slnx
```

Moved source from all five legacy application project folders, the four legacy test folders, and the original admin frontend folder into the paths above. The project filenames, namespaces and assembly names were preserved. Both solution files and the publish script point to the new paths. The checkout remains at the configured workspace root. Renaming the root requires changing the workspace path.

## Files changed

| Area | Files and changes |
| --- | --- |
| API | `Data/GamingCafeDbContext.cs` maps the compatibility view without declaring a PostgreSQL view index or store-generated currency. The unique idempotency constraint remains on the underlying payments data. `Services/Services.cs` gets the dashboard session count from persisted sessions, including paused sessions. The initial session, invoice, payment, lifecycle events, and audit entry are saved together through `SessionRepository`. |
| React | `src/pages/DashboardPage.tsx` shows persisted session counts separately from online devices, reports load failures, and labels absent Agent versions as unknown. |
| Customer management | New `customerController.cs`, `customerService.cs`, `customerDto.cs`, and `customerPage.tsx` implement registration, profile editing, activation and deactivation, search, and paginated session history. Writes are restricted to administrators and record an audit entry with each change. |
| Session form | `SessionsPage.tsx` uses the backend pricing endpoint for estimates and accepts customer selection from the Customers page. The server takes the registered customer's name and contact from PostgreSQL and rejects inactive profiles. |
| Agent and Lock Screen | `LockScreenIpcServer.cs` grants the server process identity explicit access. `LockScreenIpcClient.cs` opens the pipe with explicit read, write, and synchronization rights. Both sides send UTF-8 without a BOM, honor cancellation during reads, and reject oversized frames. `DeviceIdentity.cs` allows a temporary storage path for tests. Service startup still uses the default ProgramData path. |
| Setup Wizard | `GamingCafe.AgentSetup.csproj` builds without an inferred runtime and requires an explicit x64 publish with an embedded Agent. |
| Tests | `AgentTests.cs` verifies identity stability across reinitialization. `IntegrationWorkflowTests.cs` isolates the device identity test from ProgramData. `DeviceRegistrationTests.cs` checks that an online station with no session contributes zero active sessions. |
| Deployment | New `Publish-GamingCafe.ps1` stages application binaries, admin assets, SQL, scripts, and templates. `Install-Server.ps1` recognizes a freshly published default configuration and safely serializes database credentials and the generated JWT key. `Start-Server.ps1` hides background launches. |
| Documentation | This report is new. |

No SQL source files or existing databases were changed. The schema, seed, business schema, and command patch ran in order in a fresh PostgreSQL 16 workspace instance, which was stopped after testing. EF Core migration authoring and upgrade checks for an existing production database remain pending.

## Verification

| Check | Result |
| --- | --- |
| .NET solution build | Succeeded with zero errors and zero warnings in the build run. |
| Admin production build | Succeeded. Vite reported annotation warnings from the existing SignalR client dependency. |
| Agent and Lock Screen tests | 11 passed, including DPAPI identity persistence, pipe round trip, and reconnect state replay. |
| API tests | 21 passed. |
| Integration tests | 6 passed, including 4 with real PostgreSQL. The customer endpoint test covers unauthenticated denial, staff read access, administrator writes, and persisted deactivation. |
| Security tests | 12 passed. The suite is narrower than the requested production security review. |
| Individual release publishes | Server, x64 Agent, x64 Lock Screen, and x64 Setup Wizard succeeded. |
| Staged x64 release | Published application executables, admin entry point, SQL patch, deployment scripts, and server template in `.local/customer-verified-release`. |

## Feature status

| Feature | Status | Scope and outstanding work |
| --- | --- | --- |
| Dashboard online and session metrics | Implemented, testing pending. | API coverage verifies device and session metric separation. React production build passed. Browser interaction testing is pending. |
| Agent and Lock Screen pipe round trip | Completed and verified. | Automated connection, extension message, and reconnect replay under one Windows account. |
| Device registration, approval, heartbeat and revocation | Partially implemented. | Existing lifecycle covered in integration. Backend UUID persistence through real enrollment, service restarts, and multiple workstations still need validation. |
| Device authentication | Partially implemented. | Existing challenge handling uses the public certificate thumbprint for HMAC. Replace it with proof of private-key possession and a compatible re-enrollment path before production use. |
| Staff authentication, roles, and permissions | Partially implemented. | Existing JWT and administration routes. Requested role matrix, comprehensive permission enforcement, token rotation, reset delivery and revocation remain open. |
| Session, timers, and extensions | Partially implemented. | Database-backed session lifecycle exercised. Concurrent start, authoritative cross-restart recovery, full extension approval across a workstation and admin browser, and kiosk enforcement need further work. |
| Command handling and remote lock | Partially implemented. | Existing dispatch and acknowledgement code. Cross-session ACL behavior and remote lock/unlock on real service-managed PCs are pending. |
| Billing and POS | Partially implemented. | Existing session invoices and payment records. Full POS, retry idempotency, shift reconciliation and payment-provider confirmation remain open. |
| Live floor map | Partially implemented. | Existing dashboard station grid. Full floor availability, reservations and health dimensions are pending. |
| Customers | Partially implemented. | Registration, search, deactivation and session-history API backed by the existing customer table. The admin page builds. Browser interaction, purchase history, memberships and loyalty remain pending. |
| Food and beverage, inventory, suppliers, memberships, bookings, games, tournaments | Pending. | Complete workflows and admin pages remain to be implemented in this repository. |
| Reporting and notifications | Partially implemented. | Existing live device and security data. Business report suite, exports, and persisted read/unread notifications are pending. |
| Settings and design system | Partially implemented. | Existing settings and UI components. Full requested workflows are pending. |
| Physical workstation, kiosk, and upgrade tests | Blocked by external dependency. | Requires an x64 Windows test PC, administrative access, a standard gaming user, and a second PC for multi-station testing. |
| Payment provider and reset delivery | Blocked by external dependency. | Requires a selected payment provider and an email or SMS delivery configuration. |
| Production hosting, migration and recovery | Partially implemented. | SQL bootstrap and publish verified. Production TLS, installer acceptance, backup and restore rehearsal, and upgrade validation remain open. |

## Local run and release commands

From the repository root, configure a dedicated PostgreSQL database. The following commands apply the schema and development seeds to that database. Use a separately configured test database when running integration tests.

```powershell
psql -v ON_ERROR_STOP=1 -d gamingcafe_gcms -f Database/Scripts/01_schema.sql
psql -v ON_ERROR_STOP=1 -d gamingcafe_gcms -f Database/Seeds/02_seeds.sql
psql -v ON_ERROR_STOP=1 -d gamingcafe_gcms -f Database/Scripts/04_business_session_schema.sql
psql -v ON_ERROR_STOP=1 -d gamingcafe_gcms -f Database/Scripts/05_command_types_patch.sql
```

Set `ConnectionStrings__DefaultConnection` and `Jwt__SecretKey` in the API and test shells through environment variables or configure development user secrets. The checked-in examples document the keys. ASP.NET Core reads environment variables directly.

```powershell
dotnet build GamingCafe.slnx -m:1
dotnet test GamingCafe.slnx --no-build -m:1
dotnet run --project backend/GamingCafeApi
```

In another shell, set the frontend API address in `frontend/GamingCafeAdmin/.env.local`, then run the console.

```powershell
Set-Location frontend/GamingCafeAdmin
npm ci
npm run dev
```

Build an x64 release from the repository root after installing the frontend dependencies.

```powershell
.\Deployment\Scripts\Publish-GamingCafe.ps1 -OutputDirectory .local/release
```

The release contains `Server`, `Agent`, `LockScreen`, `Setup`, and `Admin` outputs together with deployment scripts, templates, firewall scripts and database bootstrap SQL. The Setup Wizard embeds the Agent. The separate Client Suite installation script deploys the Agent and Lock Screen together. Elevated installer execution, HTTPS configuration and service behavior need validation on the target Windows machines.
