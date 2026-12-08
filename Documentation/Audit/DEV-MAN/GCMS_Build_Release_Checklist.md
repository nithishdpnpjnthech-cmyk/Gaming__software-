# GCMS – Repeatable Build and Release Checklist

| Field | Value |
|---|---|
| Task owner | Manjunath (per the audit master prompt) |
| Last verified | 2 December 2026, Windows 11 Pro, .NET SDK 10.0.404, PostgreSQL 17.12 |
| Status | **Steps 1–12 and 14 verified on one machine. Steps 13, 15–18 need the café LAN, test PCs or Project Head sign-off.** |

Run all commands from the repository root in Windows PowerShell unless stated. **Status** shows what this audit actually ran; evidence files are in `Documentation/Audit/DEV-MAN/evidence/`.


> **Revision 2 – 3 December 2026.** Re-verified against `main` `d85a30d` merged with `feature/pricing-tax-rules` and `feature/dev-man-05-08-agent-network` (integration branch `integration/manjunath-dev-man-all`). The text below the revision box is the original review of `2b03d6d`; where it conflicts with this box, this box is current.
> Steps 1–12 and 14 re-verified on the integration branch. Before step 11, an owner must set the approved billing settings (`billing.tax_percent`, `billing.tax_method`; see the pricing report) or pricing endpoints return an actionable 409.

---

### 1. Clean repository checkout — ✅ Verified
```powershell
git clone https://github.com/nithishdpnpjnthech-cmyk/Gaming__software-.git
cd Gaming__software-
git checkout main
git status   # must be clean
```

### 2. Dependency installation — ✅ Verified
Install .NET SDK 10.0.x (with Windows Desktop support), Node.js LTS with npm, PostgreSQL 17 (server + `psql`). Check:
```powershell
dotnet --version
node --version; npm --version
psql --version
```

### 3. Backend restore — ✅ Verified
```powershell
dotnet restore .\GamingCafe.slnx
```

### 4. Database setup — ✅ Verified (on a disposable local cluster)
Create a login and an empty database. Replace the port if your PostgreSQL service does not use 5432 (the audit PC's service uses **5433**).
```powershell
psql -h localhost -p 5432 -U postgres -c "CREATE ROLE gcms_app LOGIN PASSWORD '<strong password>';"
psql -h localhost -p 5432 -U postgres -c "CREATE DATABASE gamingcafe_gcms OWNER gcms_app;"
```

### 5. Database schema scripts ("migrations") — ✅ Verified
Either run the EF migration bundle (`Deployment/Scripts/Build-ProductionRelease.ps1` produces `GamingCafe.Migrations.exe`; migrations `InitialPostgreSqlSchema` and `PricingSnapshotAndQuotes`), or apply the SQL scripts **in this order** and stop on the first error (revision 2 adds `Database/Seeds/03_roles_permissions.sql` after 02 and scripts 06–09 after 05):
```powershell
psql -h localhost -p 5432 -U gcms_app -d gamingcafe_gcms -v ON_ERROR_STOP=1 -f Database/Scripts/01_schema.sql
psql -h localhost -p 5432 -U gcms_app -d gamingcafe_gcms -v ON_ERROR_STOP=1 -f Database/Seeds/02_seeds.sql
psql -h localhost -p 5432 -U gcms_app -d gamingcafe_gcms -v ON_ERROR_STOP=1 -f Database/Scripts/04_business_session_schema.sql
psql -h localhost -p 5432 -U gcms_app -d gamingcafe_gcms -v ON_ERROR_STOP=1 -f Database/Scripts/05_command_types_patch.sql
psql -h localhost -p 5432 -U gcms_app -d gamingcafe_gcms -c "select count(*) from information_schema.tables where table_schema='public';"   # expect 26
```
Do **not** run `03_session_schema.sql`; it is an earlier variant superseded by `04`.
After first login, change the seeded `admin` password (`Admin@12345`).

### 6. Backend build — ✅ Verified
```powershell
dotnet build .\GamingCafe.slnx -c Release
```
Expect `0 Error(s)`. NuGet advisory warnings are suppressed, so also run:
```powershell
dotnet list .\GamingCafe.slnx package --vulnerable --include-transitive
```
(Revision 2: reports no vulnerable packages on the current code.)

### 7. Backend unit tests — ✅ Verified (44 / 44)
```powershell
dotnet test .\GamingCafe.slnx --filter "FullyQualifiedName!~GamingCafe.IntegrationTests"
```

### 8. Backend integration tests — ✅ Verified (7 / 7, needs PostgreSQL)
```powershell
$env:ConnectionStrings__DefaultConnection = "Host=localhost;Port=5432;Database=gamingcafe_gcms;Username=gcms_app;Password=<password>"
$env:Jwt__SecretKey = "<random string of at least 32 bytes>"
dotnet test .\GamingCafe.slnx
```
Expected (revision 2, integration branch): Agent 25, Api 79, Security 12, Integration 16 → **132 passed**. Without the connection string, 4 integration tests fail by design.

### 9. Frontend installation — ✅ Verified
```powershell
cd frontend\GamingCafeAdmin
npm ci
npm audit          # revision 2: 0 vulnerabilities
npm test           # vitest: 4 tests
```

### 10. Frontend build — ✅ Verified
```powershell
npm run build      # tsc && vite build → dist\
cd ..\..
```
A >500 kB chunk warning is expected.

### 11. API verification — ✅ Verified (development)
```powershell
$env:ASPNETCORE_ENVIRONMENT = "Development"
dotnet run --project backend/GamingCafeApi    # listens on http://localhost:5268
```
In a second window:
```powershell
Invoke-RestMethod http://localhost:5268/api/health                       # status Healthy, databaseConnected True
$t = (Invoke-RestMethod http://localhost:5268/api/auth/login -Method Post -ContentType application/json -Body '{"username":"admin","password":"Admin@12345"}').token
Invoke-RestMethod http://localhost:5268/api/auth/me -Headers @{Authorization="Bearer $t"}
Invoke-WebRequest http://localhost:5268/openapi/v1.json -UseBasicParsing | Select-Object StatusCode   # 200 (Development only; no Swagger UI)
```
Quick local run without PostgreSQL: `dotnet run --project backend/GamingCafeApi -- --UseInMemoryDatabase=true` (requires the in-memory seeding and JWT fixes – summary §3).

### 12. Client Agent publishing — ✅ Verified
```powershell
dotnet publish client/GamingCafeClientAgent -c Release -r win-x64 --self-contained true -p:PublishSingleFile=true -p:IncludeNativeLibrariesForSelfExtract=true -o client/GamingCafeClientAgent/publish
dotnet publish client/GamingCafeLockScreen -c Release -r win-x64
dotnet publish client/GamingCafeAgentSetup -c Release -r win-x64
```
The setup wizard **must** be published after the agent (it embeds `client/GamingCafeClientAgent/publish/GamingCafe.ClientAgent.exe`).

### 13. LAN connectivity testing — ❌ Not run (needs café LAN)
On the server (administrator):
```powershell
.\Deployment\Firewall\Configure-Firewall.ps1 -Port 5022 -RemoteAddress "LocalSubnet"
```
From each gaming PC:
```powershell
.\Deployment\Firewall\Test-Connectivity.ps1 -ServerHost <server LAN IP> -Port 5022
```
Then confirm the PC appears as PENDING, approve it, and watch it go ONLINE and back OFFLINE when unplugged.

### 14. Release packaging — ✅ Verified
```powershell
.\Deployment\Scripts\Publish-GamingCafe.ps1 -OutputDirectory C:\GCMS-Release\<version>
```
Expected folders: `Admin, Agent, Database, Firewall, LockScreen, Scripts, Server, Setup, Templates`. Record the git commit hash with the package.

### 15. Deployment — ❌ Not run (needs target machines)
Server (administrator, from the release folder):
```powershell
.\Scripts\Install-Server.ps1 -DbHost localhost -DbPort 5432 -DbName gamingcafe_gcms -DbUser gcms_app -DbPassword <password> -ServerPort 5022
.\Scripts\Start-Server.ps1
```
Each gaming PC (administrator):
```powershell
.\Scripts\Install-ClientSuite.ps1 -ServerHost <server LAN IP> -ServerPort 5022
```
`-ApplyHardening` and the policy scripts change Windows security policy; apply only with explicit approval.

### 16. Backup and restore — ❌ No script exists (manual procedure)
```powershell
pg_dump -h localhost -p 5432 -U gcms_app -F c -f gcms_<date>.dump gamingcafe_gcms
pg_restore -h localhost -p 5432 -U gcms_app -d gamingcafe_gcms_restore --clean --if-exists gcms_<date>.dump
```
Not tested in this audit. Recommended: add a scheduled backup script and a tested restore drill.

### 17. Rollback — 🟡 Partial
* Application: stop server (`Stop-Server.ps1`), reinstall the previous release folder, start again.
* Database: restore the pre-release backup (step 16). `Database/Scripts/04_business_session_schema_rollback.sql` removes the business-session tables (**data loss**).
* Gaming PCs: `Uninstall-ClientSuite.ps1`, `Restore-GamingPCPolicy.ps1`, `Remove-Firewall.ps1`.
No documented, tested application-level rollback exists yet.

### 18. Final release approval — ❌ Pending
| Item | Who | Status |
|---|---|---|
| Steps 1–14 evidence reviewed | Project Head | Pending |
| LAN / physical PC acceptance (13, 15) | QA + Project Head | Not run |
| Backup/restore drill (16) | Ops | Not run |
| Sign-off | Project Head | **Pending** |
