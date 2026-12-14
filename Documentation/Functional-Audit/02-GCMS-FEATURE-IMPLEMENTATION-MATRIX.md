# GCMS Feature Implementation Matrix

Audit date 10 December 2026

| ID | Functionality | Backend | Admin | Client | Database | Automated | Runtime | Physical | Overall | Source evidence | Remaining work |
| --- | --- | --- | --- | --- | --- | --- | --- | --- | --- | --- | --- |
| B01 | Backend startup schema guard | Implemented | N A | N A | 24 of 24 | 282 tests | Healthy Ready | Unverified | Runtime verified | Program.cs; DatabaseSchemaCompatibility | Keep guard fail closed |
| B02 | Human authentication refresh revocation | Implemented | Implemented | N A | Implemented | Backend tests | 401 session guard | Unverified | Automated verified | AuthControllers.cs; Services.cs | Credentialed role expiry acceptance |
| B03 | Branch authorization | Implemented | Implemented | N A | Implemented | Backend tests | Protected route guard | Unverified | Automated verified | BranchesController.cs; BranchAccessService | Cross branch acceptance |
| B04 | Device registration approval re-enrollment | Implemented | Implemented | Implemented | Implemented | Backend Agent tests | Route and guard | Unverified | Automated verified | DeviceControllers; DeviceEnrollmentService | Disposable lifecycle acceptance |
| B05 | Station layout assignment | Implemented | Implemented | N A | Implemented | Backend Admin tests | Protected route guard | Unverified | Automated verified | StationsController; LayoutsController; ServerLayoutEditor | Two PC restoration |
| B06 | SignalR Agent heartbeat | Implemented | Implemented | Implemented | Implemented | Backend Agent tests | Hub 401 guard | Unverified | Automated verified | AgentHub; AgentWorkerService | Real WSS reconnect soak |
| B07 | Remote command lifecycle | Implemented | Implemented | Implemented | Implemented | Backend Agent tests | Dispatch guard | Unverified | Automated verified | DeviceCommands; AgentHub; CommandExecutor | Physical execution proof |
| B08 | Session lifecycle and billing | Implemented | Implemented | Implemented | Implemented | Backend tests | Session guard | Unverified | Automated verified | SessionsController; SessionSyncService | Device LockScreen lifecycle |
| B09 | Pricing quote invoice wallet | Implemented | Implemented | N A | Implemented | Backend tests | Schema Ready | Unverified | Automated verified | Pricing; FinalInvoices; Wallet controllers | Financial acceptance |
| B10 | Audit notification outbox | Implemented | Implemented | Implemented | Implemented | Backend tests | Schema Ready | Unverified | Automated verified | NotificationOutboxDispatcher; DeviceLogs | Operational observation |
| A01 | Admin login navigation role gates | Implemented | Implemented | N A | N A | Admin tests | 401 session guard | Unverified | Automated verified | App.tsx; AuthControllers | Browser role matrix |
| A02 | Overview live dashboard | Implemented | Partial | N A | Implemented | Admin tests | Build only | Unverified | Partial | Overview.tsx; DashboardController | Live values and availability scope |
| A03 | Device management and commands | Implemented | Implemented | Requires Agent | Implemented | Admin Backend tests | 401 dispatch guard | Unverified | Automated verified | device-operations.tsx | Physical command proof |
| A04 | Floor layout editor | Implemented | Implemented | N A | Implemented | Admin tests | Build only | Unverified | Automated verified | Floor.tsx; ServerLayoutEditor | Cross browser acceptance |
| A05 | Sessions billing receipts | Implemented | Implemented | Requires Agent | Implemented | Backend Admin tests | 401 session guard | Unverified | Automated verified | Sessions.tsx; BillingController | Authenticated lifecycle |
| A06 | Commercial module pages | Implemented | Partial | N A | Implemented | Business module tests | OpenAPI paths | Unverified | Partial | BusinessModulesController; modulesApi | Rules and browser coverage |
| C01 | Windows Agent service | N A | N A | Implemented | N A | Agent tests | N A | Unverified | Automated verified | Agent Program; Install-ClientSuite | Installed service acceptance |
| C02 | TLS identity enrollment | Implemented | N A | Implemented | Implemented | Agent tests | N A | Unverified | Partial | DeviceIdentity; DeviceAuthentication | Elevated certificate acceptance |
| C03 | Correlated named pipe IPC | N A | N A | Implemented | N A | Agent LockScreen tests | N A | Unverified | Automated verified | LockScreenIpcServer; IpcClient | Interactive desktop proof |
| C04 | LockScreen recovery | N A | N A | Implemented | N A | Agent tests | N A | Unverified | Partial | StateMachine; InteractiveSessionLauncher | Reboot crash multi monitor |
| C05 | Kiosk policy recovery | N A | N A | Partial | N A | Source tests | N A | Unverified | Partial | Gaming PC policy; MaintenanceAccess | Fail closed recovery design |
| C06 | Gaming client approved games | Implemented | Implemented | Partial | Implemented | Agent tests | N A | Unverified | Partial | GameCatalog; Standalone launcher | Interactive game proof |
| I01 | Installer upgrade rollback | N A | N A | Implemented | N A | Installer tests | N A | Unverified | Automated verified | Install-ClientSuite; InstallerService | Late failure acceptance |
| I02 | Current release package | Implemented | Implemented | Implemented | N A | Historical only | No package exists | Unverified | Blocked | Release; Build-ProductionRelease | Clean current package signing |
| S01 | Membership wallet | Implemented | Partial | N A | Implemented | Backend tests | Routes present | Unverified | Partial | Wallet membership controllers | Customer acceptance |
| S02 | POS inventory food bookings games tournaments | Implemented | Partial | N A | Implemented | Business tests | 40 related paths | Unverified | Partial | BusinessModulesController; modulesApi | Business and browser acceptance |
| S03 | Reports analytics exports | Implemented | Partial | N A | Implemented | Source tests | Routes present | Unverified | Partial | ReportsController; ReportsPage | Finance reconciliation |
## Reading the matrix

Implemented means source exists. It does not establish a physical or commercial acceptance claim. All Client kiosk and power-command physical values remain unverified because no disposable installed gaming PC was available.
