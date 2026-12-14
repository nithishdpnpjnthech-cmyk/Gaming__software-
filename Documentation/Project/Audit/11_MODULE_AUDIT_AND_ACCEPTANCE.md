# GCMS source audit and development work allocation

Audit date: 14 December 2026. The supplied baseline is inventoried and traced to available source; some detailed behaviors remain unverified. “Needs verification” is not a failure or a claim of completion. Automated and physical acceptance are separate. No application changes were made.

## Audit scope and interpretation

The authoritative task is audit-only. The attached 14 December baseline contains 79 uniquely identified requirements and WP01–WP12. The master tracker describes a 78-section prompt, but that prompt was not found in the supplied Downloads directory or repository; the older 19/27-section master documents are related material, not proven substitutes. Every baseline ID is included in the comparison inventory. A source locator establishes what was inspected, not that an end-to-end workflow passed. No production database or paid provider was used. Distinguish source, historical release notes, tests actually run, and physical acceptance.

## Release history and provenance

RC1–RC9 directories exist for version 1.0.2; RC10 exists as release notes only. RC4 added code-based certificate pairing, RC5 booking occupancy protection, RC6 account and device enrollment, RC7 wallet-paid starts, RC8 failed-unlock recovery and customer extensions, and RC9 WPF/timer/food work according to release notes and inspected sources. The RC8 notes report 249 PostgreSQL integration tests; this is historical, not a current rerun. RC9 Setup 1.0.2.9 is NotSigned; its SHA-256 is 7B97B70215E4BE7E383D90307FA4AD0EA736BDCF1EFEA642762A5B416A15C406. All 963 entries in its checksum list match. This verifies those listed bytes, not authenticity, full secret exclusion, operation or correspondence to current working source. Current source fingerprint and package manifest fingerprint differ. Latest installed, tested and physically verified binary are not independently established.

## Configuration and deployment architecture

The backend is ASP.NET Core / EF Core with PostgreSQL and SignalR; the browser Admin uses React/Vite; an Agent and WPF companion run on Windows. Backend/Hosting/EnvironmentFiles.cs:16–35 and GcmsSettings.cs:62 define configuration handling; Frontend/vite.config.ts:12 detects conflicting frontend endpoint settings. Backend/.env and Frontend/.env exist and are ignored; values are deliberately not reproduced. Local and LAN scripts exist. Environment precedence, machine-specific adapter selection and cloud profiles need isolated operational verification. The checked-in .github/workflows/ci.yml establishes that CI exists, but not that any candidate passed it.

## Installer, trust and TLS

Client/Setup/Services/SetupPrerequisites.cs:43–124 evaluates Windows version/edition, x64, elevation, disk, runtime, existing install and rollback; edition and restart may be warnings. InstallerService.cs:140–195 fetches the presented server certificate without trusting the connection, then requires operator verification before installing trust. Pairing code and enrollment code have separate purposes; retain the RC4 code workflow rather than requiring manual certificate copying. Validate negative code, DNS/IP SAN, expiry, EKU, key access, renewal, exact binding, substitution, rollback, migrations and identity retention on authorized disposable hardware. Diagnostic callbacks inspected in ServerTlsDiagnostics.cs:86 and RecoveryCenterService.cs:197 require no TLS policy errors; a complete callback-by-callback bypass audit remains open. Current RC9 Setup and many artifacts are unsigned.

## Agent command execution and acknowledgement

The Agent receives commands, journals execution once and replays acknowledgements (Client/Agent/Agent/AgentWorkerService.cs:488, :537, :742). CommandExecutor.cs:130–420 covers status, lock, unlock, power, messages, maintenance, refresh, application close, update and game launch. Lock/unlock use companion observations; sleep and hibernate report UNKNOWN when physical transition cannot be proved. Wake is sent by the backend; a running Agent reports it unsupported rather than proving wake. Generic START/PAUSE/RESUME/END/TIMER command cases deliberately fail because session state follows the session channel; test the actual session API flow independently. Bulk dispatch needs one outcome per device. No actual power, kiosk, launch or update was executed during the audit.

## Accounts, OTP and enrollment

CustomerPortalController.cs:15 requires the Device role and exposes registration, login, OTP resend, recovery and logout. CustomerAuthService.cs:28–41 describes BCrypt passwords, HMAC OTP, expiration, attempt and resend limits; Program.cs:247 refuses Test SMS outside Development. These source controls do not prove a real SMS service works. At CustomerAuthService.cs:104–107, registration returns distinct username-taken and mobile-registered errors. An approved device can therefore distinguish existing accounts before proof of mobile ownership; assess and fix according to the privacy requirement, while preserving usable registration. DeviceEnrollmentService.cs separately handles expiring, revocable, limited-use enrollment codes. Exercise every negative, concurrent and privacy path in a disposable database and with an approved provider.

## Wallet, payments and financial integrity

CustomerWalletService in NotificationsAndWalletServices.cs contains ledger-based top-up, debit and refund paths. Staff-recorded UPI/card must not be presented as verified online payment. No demonstrated hosted payment gateway, signed webhook or external reconciliation was found in this audit. CustomerSessionService.cs:293 approves extension time before :322–337 settles the wallet; failure leaves time granted and asks the customer to pay at the counter. This is a source-confirmed operational inconsistency, not a claim that actual loss occurred. Design a transactional reservation or compensating settlement consistent with occupancy rules and protect idempotency, crash recovery and ledger reconciliation.

## Failed activation and reservation safety

SessionActivationReconciler.cs:139–225 handles pending unlock, refunds by an idempotency key, cancels the session and cancels pending unlocks. Some failures escalate to REVIEW and staff intervention, so universal automatic repayment cannot be asserted. Inspect correlation of activation to an exact command and validate delayed, duplicate and lost acknowledgements, backend/Agent restart, staff supersession and physical relock. BookingOccupancyProtection migration adds PostgreSQL exclusion for overlapping confirmed bookings; StationOccupancy.cs provides shared station locking and preparation buffers. The exact 16:00 / 16:30 / five-minute scenario is encoded in BookingOccupancyPostgreSqlTests.cs:112–152. That test was not rerun against an isolated PostgreSQL instance here, and its presence does not prove direct API or every call path is protected.

## WPF player, timer and gameplay

The ElectricArena resource dictionary contains the requested background, card, lime, cyan and text colors (Client/LockScreen/Styles/ElectricArena.xaml:8–17); Admin styling is separate. MainWindow, CustomerAccountPanel, QuickHudWindow, ExtendSessionWindow and FoodMenuView are real XAML files. SessionWarningScheduler.cs:15 uses 15/10/5/4/3/2/1 defaults; the current focused Client test run passed 24 tests across warning, extension, food and bill view models. This is not gameplay, layout, DPI, multi-monitor, resource consumption, actual screenshot, hardware or full end-to-end acceptance. Licensed artwork and exact shortcut/position/opacity behavior require a real UI review.

## Food, kitchen and inventory

FoodImageProcessor.cs:12–37 checks image signatures and dimensions and re-encodes images; FoodController.cs:66 provides an Admin upload route. FoodOrderService.cs:83–130 stages validated order, stock and wallet debit, with a serializable transaction at :172 and stock concurrency token in FoodModelBuilderExtensions.cs:11. Cancellation stages a refund and stock restoration at FoodOrderService.cs:273–294. Current PostgreSQL race tests and physical food flow were not run. FoodEntities.cs:49–53 has NEW, PREPARING, READY, DELIVERED and CANCELLED but no distinct ACCEPTED state. Establish the required workflow and permissions. Polling exists in Kitchen.tsx:39; verify propagation and reconnect. Supplier, recipe, waste and low-stock completeness is unproven.

## Billing, business reports and membership

The current bill includes gaming and food source data (CustomerSessionService.cs:160–187), but FinalInvoiceComposer.cs:71–85 creates session and extension lines only. A food-inclusive final invoice and tax/refund policy therefore remain open. ReportingAndAnalyticsService.cs:128, :136 and :145 hard-code wallet top-up and cash inflow amounts to zero; :240–248 also emits zero wallet liability. Since wallet top-up is implemented separately, analytics/CSV can misreport cash and liability. Reconcile ledger, recharges, spending, refunds and sales using owner-approved accounting rules; do not count a recharge again as revenue when spent. The default backend project explicitly removes the experimental membership controller, service, model and migration (GamingCafe.Api.csproj:25–31). Do not confuse the Members navigation route with functioning membership entitlements.

## Cloud, security and operations

The reviewed project does not establish a production-ready standalone cloud deployment, reverse proxy forwarding, staging backup restore or public Agent acceptance. The Agent has strict diagnostic TLS behavior but that is not proof of cloud readiness. Review MFA, role boundaries, device/customer isolation, secure IPC, authenticated uploads, CORS, tokens, replay, signed updates, provider webhook signatures, dependency advisories, log redaction and secret storage. NuGet vulnerability metadata could not be retrieved during restore. Backup and restore scripts exist; independent encrypted restore and RPO/RTO evidence remain open. Do not weaken TLS, activate kiosk, generate certificates or alter host policies to complete this audit.

## Test results and interpretation

Backend tests: 416 passed, one failed; a focused rerun showed Windows DPAPI and missing or unavailable development HTTPS certificate errors. Security tests: 27 passed, two failed on certificate/key provisioning; one test attempted CurrentUser store provisioning despite the audit restriction and reported failure. No further provisioning tests were run. Frontend: 518 passed, one navigation test failed under the full suite; that test passed in a focused rerun. Frontend lint and TypeScript checks passed. Selected Client view-model and scheduler tests: 24 passed. These test sets overlap any earlier focused Backend run and must not be summed as unique tests. No isolated PostgreSQL full suite, real provider, privileged Setup, live kiosk, two-PC, cloud or restore test was performed.

## Physical and external acceptance plan

Use a dedicated, owner-authorized gaming PC and an isolated test database. Before kiosk activation demonstrate a separate administrative recovery route. Capture fresh install, upgrade, repair, rollback, wrong/right certificate code, separate enrollment, network loss, service reboot, each command outcome, expired/cancelled session relock, timer over real games, resolution/DPI/multi-monitor and UI performance. Exercise reservation overlap and 25-minute boundary under concurrency, failure/late-ACK compensation, food order/stock/refund, combined billing and restore on isolated PostgreSQL. Real SMS, WhatsApp, payment gateway, public DNS/cloud, signing certificate and authorized devices require external provisioning or approval. Record candidate hash, workstation edition, timestamps and sanitized evidence.

## Previous work package crosswalk

The source report's WP01 / QA covers RC8 evidence and maps to AUD-02 and AUD-08; WP02 / NET covers pairing and PC2 network (AUD-03); WP03 / AGT covers Setup, recovery, commands and kiosk (AUD-03 and AUD-14); WP04 / SES-RES covers activation, extension and occupancy (AUD-01 and AUD-02); WP05 / CUS covers OTP and CRM (AUD-06 and AUD-11); WP06 / UI covers WPF and timer (AUD-04); WP07 / FNB covers food, kitchen and inventory (AUD-05 and AUD-12); WP08 / FIN covers gateway, wallet and billing (AUD-01, AUD-10 and AUD-13, plus provider work); WP09 / BIZ covers membership, staffing and reports (AUD-06 and AUD-10); WP10 / OPS covers cloud (AUD-07); WP11 / SEC-QA covers signing, security and physical/cloud acceptance (AUD-08 and AUD-14); WP12 / DOC covers screenshots and handover (AUD-09). The AUD identifiers are new audit-backlog IDs so they do not overwrite the original WP meanings. Mapping is proposed, not approved ownership.

## Decision and handoff

Local isolated development may continue conditionally; controlled two-PC internal testing requires authorized hardware and recovery. Local production, cloud production and paying-customer use are NO-GO until financial reporting and payment gaps, security, full tests, signing, installation, recovery, provider and physical release gates are satisfied. The team-lead owns approval of the proposed assignments and estimates. Preserve standalone scope, existing Admin colors, RC4 trust workflow, RC5 booking protection, RC6 identity and RC7 wallet sessions; verify RC8/RC9 behavior rather than rebuilding working modules.

