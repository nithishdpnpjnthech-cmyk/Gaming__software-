# GCMS source audit and development work allocation

Audit date: 14 December 2026. The supplied baseline is inventoried and traced to available source; some detailed behaviors remain unverified. “Needs verification” is not a failure or a claim of completion. Automated and physical acceptance are separate. No application changes were made.

Baseline report IDs only; original 78-section prompt and every button were not fully verified. Prior statuses are claims in the supplied report. Automated and physical tests are **not independently passed** unless explicitly stated in test results.

## INF-01 — Stack and core repository

Previous: Done. Current: **PARTIALLY IMPLEMENTED**.

Evidence: `Backend/GamingCafe.Api.csproj:3; GamingCafe.slnx; Frontend/package.json; Client/Agent/Agent/AgentWorkerService.cs:203`.

Remaining: Architecture present; integration, build and runtime not fully audited.

Previous report evidence: Existing .NET 10, React/TypeScript/Vite, PostgreSQL, SignalR, WPF and Agent. Verify current structure and module boundaries.

API, entity/migration, UI, authorization and test linkage: only as identified by evidence above; other dimensions need verification. Physical status: not independently verified. Priority/owner: determine from work packages in 08 and 09.

## INF-02 — Actual Backend/.env and Frontend/.env

Previous: Done. Current: **PARTIALLY IMPLEMENTED**.

Evidence: `Backend/Hosting/EnvironmentFiles.cs:16; Backend/Hosting/EnvironmentFiles.cs:21; Backend/Hosting/GcmsSettings.cs:62; Frontend/vite.config.ts:12`.

Remaining: Both actual env files exist and are ignored; loader and conflicting endpoint checks exist. Effective values, every key and installed precedence were not run; never expose values.

Previous report evidence: Previously reported working files and GCMS_CONFIG_DIR loader. Verify actual keys, precedence and ignored secrets.

API, entity/migration, UI, authorization and test linkage: only as identified by evidence above; other dimensions need verification. Physical status: not independently verified. Priority/owner: determine from work packages in 08 and 09.

## INF-03 — Local / LAN startup

Previous: Partial. Current: **NEEDS VERIFICATION**.

Evidence: `Start-LocalGCMS.ps1; Start-LanGCMS.ps1; Test-GCMSConfiguration.ps1`.

Remaining: Scripts exist; no configuration or running services were changed.

Previous report evidence: Configure-GCMS, Start/Stop-LocalGCMS, Start/Stop-LanGCMS and Test-GCMSConfiguration reported. Rerun against current source.

API, entity/migration, UI, authorization and test linkage: only as identified by evidence above; other dimensions need verification. Physical status: not independently verified. Priority/owner: determine from work packages in 08 and 09.

## INF-04 — Dev isolation and production profiles

Previous: Verify. Current: **PARTIALLY IMPLEMENTED**.

Evidence: `Client/Agent/DevelopmentInstance.cs; Backend/Hosting/EnvironmentFiles.cs:16; Backend/Program.cs:155`.

Remaining: Development isolation and production checks exist; all profiles and physical separation require independent acceptance.

Previous report evidence: Check isolated DB, Agent identity, data and IPC; prohibit production kiosk on dev PC; finish cloud staging/production settings.

API, entity/migration, UI, authorization and test linkage: only as identified by evidence above; other dimensions need verification. Physical status: not independently verified. Priority/owner: determine from work packages in 08 and 09.

## NET-01 — LAN certificate manager

Previous: Done. Current: **IMPLEMENTED — TESTING PENDING**.

Evidence: `Backend/Services/LanCertificateService.cs; Server/CertificateManager/Program.cs; Client/Setup/Services/InstallerService.cs:140`.

Remaining: Certificate management exists; physical service-account key access, renewal and rollback remain pending.

Previous report evidence: Generation/import, DNS/IP SAN, EKU, expiry and private-key checks reported. Actual service-account access and renewal still need evidence.

API, entity/migration, UI, authorization and test linkage: only as identified by evidence above; other dimensions need verification. Physical status: not independently verified. Priority/owner: determine from work packages in 08 and 09.

## NET-02 — RC4 code workflow

Previous: Done. Current: **IMPLEMENTED — TESTING PENDING**.

Evidence: `Client/Setup/Services/InstallerService.cs:140; Client/Setup/Services/InstallerService.cs:189; Client/Shared/Security/PublicCertificateTrust.cs`.

Remaining: Retrieval rejects the TLS handshake while collecting the presented certificate and code validation precedes trust. Wrong-code and physical pairing require safe independent verification.

Previous report evidence: Fetch certificate, compare 20-character SHA-256 prefix, trust and test HTTPS. No mandatory .cer copying. Keep full-fingerprint fallback.

API, entity/migration, UI, authorization and test linkage: only as identified by evidence above; other dimensions need verification. Physical status: not independently verified. Priority/owner: determine from work packages in 08 and 09.

## NET-03 — TLS verification and migration

Previous: Partial. Current: **PARTIALLY IMPLEMENTED**.

Evidence: `Client/Agent/Security/EndpointMigration.cs; Client/Agent/Security/ServerTlsDiagnostics.cs:86; Client/Shared/Security/PublicCertificateTrust.cs`.

Remaining: Endpoint migration and strict diagnostic validation exist; full substitution, rollback, identity preservation and all TLS callbacks need independent tests.

Previous report evidence: Verify exact certificate binding, substitution rejection, no credentials before trust, renew/rollback and device identity preservation.

API, entity/migration, UI, authorization and test linkage: only as identified by evidence above; other dimensions need verification. Physical status: not independently verified. Priority/owner: determine from work packages in 08 and 09.

## NET-04 — LAN network readiness

Previous: Blocked. Current: **BLOCKED — EXTERNAL DEPENDENCY**.

Evidence: `Start-LanGCMS.ps1; Test-GCMSConfiguration.ps1; Documentation/Project/GCMS_RC4_TWO_PC_ACCEPTANCE.md`.

Remaining: Physical network and second PC require authorized acceptance. Do not modify firewall or network profile during audit.

Previous report evidence: Trusted Private profile only with approval; narrow firewall on intended LAN/5022; resolve ROOPESH to physical LAN rather than WSL.

API, entity/migration, UI, authorization and test linkage: only as identified by evidence above; other dimensions need verification. Physical status: not independently verified. Priority/owner: determine from work packages in 08 and 09.

## NET-05 — Cloud TLS and endpoint

Previous: Missing. Current: **PARTIALLY IMPLEMENTED**.

Evidence: `Client/Agent/Security/ServerTlsDiagnostics.cs:86; Backend/Program.cs:125`.

Remaining: Normal strict certificate validation is present; public DNS, proxy, deployment and external HTTPS/WSS are not demonstrated.

Previous report evidence: Stable DNS, public CA trust and outbound HTTPS/WSS on 443; no normal cloud LAN certificate copying or inbound client ports.

API, entity/migration, UI, authorization and test linkage: only as identified by evidence above; other dimensions need verification. Physical status: not independently verified. Priority/owner: determine from work packages in 08 and 09.

## INF-05 — Diagnostics and secrets

Previous: Partial. Current: **PARTIALLY IMPLEMENTED**.

Evidence: `Test-GCMSConfiguration.ps1; Backend/Hosting/EnvironmentFiles.cs:76`.

Remaining: Diagnostics exist and production file secret rejection is coded; provider, cloud and backup diagnostics need verification.

Previous report evidence: Existing checks; extend to providers, backups, cloud and installed service config. Protect private keys and never expose VITE secrets.

API, entity/migration, UI, authorization and test linkage: only as identified by evidence above; other dimensions need verification. Physical status: not independently verified. Priority/owner: determine from work packages in 08 and 09.

## AGT-01 — Single graphical Setup

Previous: Partial. Current: **IMPLEMENTED — TESTING PENDING**.

Evidence: `Client/Setup/MainWindow.xaml; Client/Setup/ViewModels/MainViewModel.cs; Release/GCMS-1.0.2-rc9/Client/GamingCafe.ClientSetup.exe`.

Remaining: A graphical installer and packaged executable exist. No elevated install or PC2 screen test was performed.

Previous report evidence: GamingCafe.ClientSetup.exe exists; bundles Agent, service and WPF. Latest graphical wizard untested on real PC.

API, entity/migration, UI, authorization and test linkage: only as identified by evidence above; other dimensions need verification. Physical status: not independently verified. Priority/owner: determine from work packages in 08 and 09.

## AGT-02 — Install / upgrade / repair

Previous: Partial. Current: **IMPLEMENTED — TESTING PENDING**.

Evidence: `Client/Setup/Services/SetupPrerequisites.cs:97; Client/Setup/Services/InstallerService.cs; Scripts/Deployment/Scripts/Install-ClientSuite.ps1`.

Remaining: Existing version, downgrade, repair and rollback source exist; interrupted installation and upgrade must be tested on an authorized disposable workstation.

Previous report evidence: In-place upgrade, identity preservation and same-version repair reported. Verify binary revision, interruption, rollback and uninstall.

API, entity/migration, UI, authorization and test linkage: only as identified by evidence above; other dimensions need verification. Physical status: not independently verified. Priority/owner: determine from work packages in 08 and 09.

## AGT-03 — Prerequisite checks

Previous: Verify. Current: **IMPLEMENTED — TESTING PENDING**.

Evidence: `Client/Setup/Services/SetupPrerequisites.cs:43; Client/Setup/Services/SetupPrerequisites.cs:69; Client/Setup/Services/SetupPrerequisites.cs:88`.

Remaining: OS, edition, x64, admin, disk, PowerShell and restart checks exist; Home and pending reboot can be warnings. Physical health checks remain unproven.

Previous report evidence: Windows edition/version, architecture, disk, administrator, runtime, pending reboot and actual component readiness.

API, entity/migration, UI, authorization and test linkage: only as identified by evidence above; other dimensions need verification. Physical status: not independently verified. Priority/owner: determine from work packages in 08 and 09.

## AGT-04 — Service and heartbeat

Previous: Partial. Current: **PARTIALLY IMPLEMENTED**.

Evidence: `Client/Agent/Agent/AgentWorkerService.cs:203; Client/Agent/Agent/HeartbeatService.cs; Client/Agent/Security/DeviceIdentity.cs`.

Remaining: Heartbeat, reconnect, identity and worker source exist; long-running installed service, renewal and reboot require physical testing.

Previous report evidence: Single-instance, service recovery, CLI handling and SignalR foundation; test long-running connections, token refresh/revocation and reconnect.

API, entity/migration, UI, authorization and test linkage: only as identified by evidence above; other dimensions need verification. Physical status: not independently verified. Priority/owner: determine from work packages in 08 and 09.

## AGT-05 — Device enrollment

Previous: Done. Current: **IMPLEMENTED — TESTING PENDING**.

Evidence: `Backend/Controllers/CustomerPortalController.cs:199; Backend/Services/DeviceEnrollmentService.cs`.

Remaining: Endpoints exist; lifecycle and physical enrollment not independently verified.

Previous report evidence: RC6 Admin-issued single-use expiring codes; approve/name intended station. Verify rate limits and preservation on repair.

API, entity/migration, UI, authorization and test linkage: only as identified by evidence above; other dimensions need verification. Physical status: not independently verified. Priority/owner: determine from work packages in 08 and 09.

## AGT-06 — Command lifecycle

Previous: Partial. Current: **PARTIALLY IMPLEMENTED**.

Evidence: `Client/Agent/Agent/AgentWorkerService.cs:488; Client/Agent/Commands/CommandExecutor.cs:130`.

Remaining: Journal, acknowledgements and handlers exist; per-command end-to-end acceptance incomplete.

Previous report evidence: Existing persistence/acknowledgement; verify execution, timeout, deduplication and truthful results for every command.

API, entity/migration, UI, authorization and test linkage: only as identified by evidence above; other dimensions need verification. Physical status: not independently verified. Priority/owner: determine from work packages in 08 and 09.

## AGT-07 — WPF companion and IPC

Previous: Partial. Current: **PARTIALLY IMPLEMENTED**.

Evidence: `Client/Agent/LockScreen/LockScreenIpcServer.cs; Client/LockScreen/Services/LockScreenIpcClient.cs`.

Remaining: Companion IPC and reconnect exist; IPC ACL, service session isolation, multi-user desktop and crash recovery need a security and workstation test.

Previous report evidence: Existing supervision and IPC; verify session-0 separation, ACLs, correct user desktop, crash/reboot restoration.

API, entity/migration, UI, authorization and test linkage: only as identified by evidence above; other dimensions need verification. Physical status: not independently verified. Priority/owner: determine from work packages in 08 and 09.

## AGT-08 — Kiosk protection

Previous: Verify. Current: **PARTIALLY IMPLEMENTED**.

Evidence: `Scripts/Deployment/Scripts/Set-GcmsCustomerShellRestrictions.ps1; Client/Setup/Services/KioskPolicyService.cs`.

Remaining: Restrictions and policies exist, but fullscreen overlay alone is not proven kiosk enforcement. Edition-dependent controls and independent recovery require PC2 testing.

Previous report evidence: Supported edition-specific standard-user restrictions, allowlisting, maintenance policies and independent admin recovery.

API, entity/migration, UI, authorization and test linkage: only as identified by evidence above; other dimensions need verification. Physical status: not independently verified. Priority/owner: determine from work packages in 08 and 09.

## AGT-09 — Maintenance / recovery

Previous: Partial. Current: **IMPLEMENTED — TESTING PENDING**.

Evidence: `Client/Agent/Security/MaintenanceAccess.cs; Client/LockScreen/RecoveryCenterWindow.xaml`.

Remaining: Maintenance and recovery UI/service source exists; password, independent recovery, rollback and reboot require authorized physical test.

Previous report evidence: Existing protected credentials and recovery; physically prove authorized unlock, re-lock, timeout, rollback and reboot.

API, entity/migration, UI, authorization and test linkage: only as identified by evidence above; other dimensions need verification. Physical status: not independently verified. Priority/owner: determine from work packages in 08 and 09.

## AGT-10 — Updates and signing

Previous: Blocked. Current: **PARTIALLY IMPLEMENTED**.

Evidence: `Client/Agent/Commands/CommandExecutor.cs:363; Release/GCMS-1.0.2-rc9/RELEASE_STATUS.md`.

Remaining: Update handler exists; RC9 installer is unsigned. Verify update trust and signing before deployment.

Previous report evidence: Signed metadata/packages, publisher verification, staged rollout, idle upgrade and rollback; signing certificate needed.

API, entity/migration, UI, authorization and test linkage: only as identified by evidence above; other dimensions need verification. Physical status: not independently verified. Priority/owner: determine from work packages in 08 and 09.

## CUS-01 — Self-registration

Previous: Done. Current: **IMPLEMENTED — TESTING PENDING**.

Evidence: `Backend/Controllers/CustomerPortalController.cs:41; Backend/Services/CustomerAuthService.cs; Client/LockScreen/CustomerAccountPanel.xaml`.

Remaining: Registration source exists; no end-to-end or live SMS acceptance in this audit.

Previous report evidence: RC6 name/mobile/username/password/optional email/terms; customer appears in Admin. Verify identity uniqueness and validation.

API, entity/migration, UI, authorization and test linkage: only as identified by evidence above; other dimensions need verification. Physical status: not independently verified. Priority/owner: determine from work packages in 08 and 09.

## CUS-02 — Login and account recovery

Previous: Done. Current: **IMPLEMENTED — TESTING PENDING**.

Evidence: `Backend/Controllers/CustomerPortalController.cs:50; Backend/Controllers/CustomerPortalController.cs:62`.

Remaining: Login and recovery endpoints exist; independent end-to-end verification pending.

Previous report evidence: Username/mobile + password + OTP, resend, forgot/reset, logout. Reported signed-out and attempt-message defects fixed.

API, entity/migration, UI, authorization and test linkage: only as identified by evidence above; other dimensions need verification. Physical status: not independently verified. Priority/owner: determine from work packages in 08 and 09.

## CUS-03 — OTP safety

Previous: Done. Current: **IMPLEMENTED — BUG FOUND**.

Evidence: `Backend/Services/CustomerAuthService.cs:104; Backend/Controllers/CustomerPortalController.cs:15`.

Remaining: Existing username and mobile return distinct messages before verification, allowing enumeration from an authorized gaming device. OTP HMAC, expiry and lockout source exists; full abuse tests pending.

Previous report evidence: Protected storage, 5-minute expiry, 5 attempts, single-use, rate limits, 15-minute login lockout; test provider refused outside development.

API, entity/migration, UI, authorization and test linkage: only as identified by evidence above; other dimensions need verification. Physical status: not independently verified. Priority/owner: determine from work packages in 08 and 09.

## CUS-04 — Live SMS

Previous: Blocked. Current: **BLOCKED — EXTERNAL DEPENDENCY**.

Evidence: `Backend/Services/SmsProviders.cs:64; Backend/Program.cs:254`.

Remaining: Generic HTTP provider exists; real provider credentials and delivery acceptance unavailable.

Previous report evidence: Real provider implementation/configuration and actual delivery still needed; no production test OTP.

API, entity/migration, UI, authorization and test linkage: only as identified by evidence above; other dimensions need verification. Physical status: not independently verified. Priority/owner: determine from work packages in 08 and 09.

## CUS-05 — CRM completeness

Previous: Partial. Current: **PARTIALLY IMPLEMENTED**.

Evidence: `Backend/Controllers/customerController.cs:18; Backend/Controllers/customerController.cs:51; Backend/Controllers/customerController.cs:75`.

Remaining: Customer list, sessions and payments endpoints exist. Complete consolidated food, reservation, invoice, export, deactivation and privacy behavior needs tracing.

Previous report evidence: Existing customer APIs. Verify verified status, deactivate, visits, gaming/payment/order/booking history, invoice export and data retention.

API, entity/migration, UI, authorization and test linkage: only as identified by evidence above; other dimensions need verification. Physical status: not independently verified. Priority/owner: determine from work packages in 08 and 09.

## FIN-01 — Admin rates and packages

Previous: Done. Current: **PARTIALLY IMPLEMENTED**.

Evidence: `Backend/Controllers/PricingAdminController.cs:17; Backend/Controllers/PricingAdminController.cs:28`.

Remaining: Rate and package CRUD exists. Zone, VIP, peak, discount and historical rules require detailed acceptance.

Previous report evidence: Existing pricing/package APIs; RC7 same pricing at counter and PC. Verify custom durations, zones, VIP, peak/off-peak, discounts and price snapshots.

API, entity/migration, UI, authorization and test linkage: only as identified by evidence above; other dimensions need verification. Physical status: not independently verified. Priority/owner: determine from work packages in 08 and 09.

## FIN-02 — Package selection

Previous: Done. Current: **IMPLEMENTED — TESTING PENDING**.

Evidence: `Backend/Services/CustomerSessionService.cs:50; Client/LockScreen/CustomerAccountPanel.xaml`.

Remaining: Selection and availability source exists; package selection was not independently exercised in the focused extension test. Live payment and station acceptance remain pending.

Previous report evidence: RC7 wallet display; packages disabled for booking conflict, insufficient balance or active session.

API, entity/migration, UI, authorization and test linkage: only as identified by evidence above; other dimensions need verification. Physical status: not independently verified. Priority/owner: determine from work packages in 08 and 09.

## FIN-03 — Wallet and counter top-up

Previous: Done. Current: **IMPLEMENTED — TESTING PENDING**.

Evidence: `Backend/Controllers/WalletController.cs:17; Backend/Controllers/WalletController.cs:49; Backend/Services/NotificationsAndWalletServices.cs:539`.

Remaining: Wallet and cash recharge with idempotency exist. Current PostgreSQL concurrency and ledger reconciliation are pending.

Previous report evidence: Existing ledger and counter top-up; RC7 gaming debit with duplicate request protection.

API, entity/migration, UI, authorization and test linkage: only as identified by evidence above; other dimensions need verification. Physical status: not independently verified. Priority/owner: determine from work packages in 08 and 09.

## FIN-04 — Wallet adjustments / refunds

Previous: Partial. Current: **PARTIALLY IMPLEMENTED**.

Evidence: `Backend/Controllers/WalletController.cs:59; Backend/Controllers/WalletController.cs:70; Backend/Services/NotificationsAndWalletServices.cs:639`.

Remaining: Wallet debit/refund paths exist; complete adjustments, permissions, concurrent refund and accounting treatment require tests.

Previous report evidence: Verify permissions, audit reason, transactional ledger, concurrent balance, reversals and refunds.

API, entity/migration, UI, authorization and test linkage: only as identified by evidence above; other dimensions need verification. Physical status: not independently verified. Priority/owner: determine from work packages in 08 and 09.

## FIN-05 — Online payment provider

Previous: Missing. Current: **PARTIALLY IMPLEMENTED**.

Evidence: `Backend/Controllers/BillingController.cs; Documentation/Project/ReleaseNotes/1.0.2-rc10.md`.

Remaining: Manual payment paths exist; online gateway, signed webhooks and reconciliation were not established, and a provider sandbox is needed.

Previous report evidence: Hosted checkout/QR, UPI gateway, signed webhooks, idempotency, reconciliation, refunds; sandbox/live account needed.

API, entity/migration, UI, authorization and test linkage: only as identified by evidence above; other dimensions need verification. Physical status: not independently verified. Priority/owner: determine from work packages in 08 and 09.

## SES-01 — Paid self-service purchase

Previous: Done. Current: **PARTIALLY IMPLEMENTED**.

Evidence: `Backend/Services/CustomerSessionService.cs:77; Backend/Services/CustomerSessionService.cs:112`.

Remaining: Start occurs before wallet debit; recovery exists, transactional payment reservation before unlock is not established.

Previous report evidence: RC7 uses existing session and booking protection; repeated request returns same session; wallet failure cancels.

API, entity/migration, UI, authorization and test linkage: only as identified by evidence above; other dimensions need verification. Physical status: not independently verified. Priority/owner: determine from work packages in 08 and 09.

## SES-02 — Physical unlock

Previous: Verify. Current: **BLOCKED — EXTERNAL DEPENDENCY**.

Evidence: `Backend/Tests/IntegrationTests/CustomerSessionPostgreSqlTests.cs:230`.

Remaining: Physical unlock on a dedicated workstation has not been independently verified.

Previous report evidence: No actual gaming PC acceptance for recent releases. Confirm activation acknowledgement and workstation state.

API, entity/migration, UI, authorization and test linkage: only as identified by evidence above; other dimensions need verification. Physical status: not independently verified. Priority/owner: determine from work packages in 08 and 09.

## SES-03 — Automatic failed-unlock compensation

Previous: Verify. Current: **PARTIALLY IMPLEMENTED**.

Evidence: `Backend/Services/SessionActivationReconciler.cs:139; Backend/Services/SessionActivationReconciler.cs:171; Backend/Tests/IntegrationTests/CustomerSessionPostgreSqlTests.cs:257`.

Remaining: Refund, cancellation and late-ack tests exist; refund failures enter REVIEW; no current PostgreSQL or real workstation test.

Previous report evidence: Explicitly missing in RC7. RC8 test counts alone do not prove implementation. Inspect reserve/debit/refund and recovery.

API, entity/migration, UI, authorization and test linkage: only as identified by evidence above; other dimensions need verification. Physical status: not independently verified. Priority/owner: determine from work packages in 08 and 09.

## SES-04 — Customer extension

Previous: Verify. Current: **IMPLEMENTED — BUG FOUND**.

Evidence: `Backend/Services/CustomerSessionService.cs:293; Backend/Services/CustomerSessionService.cs:322; Backend/Services/CustomerSessionService.cs:334`.

Remaining: Approved time can remain after wallet debit fails; staff are alerted to collect. P0 financial consistency gap.

Previous report evidence: RC7 explicitly pending; confirm RC8 code, ownership, transaction, price, wallet and timer synchronization.

API, entity/migration, UI, authorization and test linkage: only as identified by evidence above; other dimensions need verification. Physical status: not independently verified. Priority/owner: determine from work packages in 08 and 09.

## SES-05 — Lifecycle and admin changes

Previous: Partial. Current: **PARTIALLY IMPLEMENTED**.

Evidence: `Backend/Controllers/SessionsController.cs:69; Backend/Controllers/SessionsController.cs:170; Backend/Controllers/SessionsController.cs:237; Backend/Controllers/SessionsController.cs:270`.

Remaining: Lifecycle API paths exist; all price, transfer, complimentary, offline and clock-change paths were not independently demonstrated.

Previous report evidence: Existing start/end/pause/resume/extension/transfer. Verify complimentary time, reductions/refunds, restart and clock-change safety.

API, entity/migration, UI, authorization and test linkage: only as identified by evidence above; other dimensions need verification. Physical status: not independently verified. Priority/owner: determine from work packages in 08 and 09.

## RES-01 — Database booking protection

Previous: Done. Current: **IMPLEMENTED — TESTING PENDING**.

Evidence: `Backend/Data/Migrations/20261213120000_BookingOccupancyProtection.cs; Backend/Tests/IntegrationTests/BookingOccupancyPostgreSqlTests.cs:92`.

Remaining: Migration and overlap tests exist; current isolated PostgreSQL execution pending.

Previous report evidence: RC5 overlap constraint and serialized occupancy changes; migration needs btree_gist and stops on existing overlaps.

API, entity/migration, UI, authorization and test linkage: only as identified by evidence above; other dimensions need verification. Physical status: not independently verified. Priority/owner: determine from work packages in 08 and 09.

## RES-02 — Reservation-aware occupancy

Previous: Done. Current: **IMPLEMENTED — TESTING PENDING**.

Evidence: `Backend/Services/StationOccupancy.cs:49; Backend/Tests/IntegrationTests/BookingOccupancyPostgreSqlTests.cs:112`.

Remaining: Shared occupancy guard and boundary test exist; all call paths and current concurrent integration remain unverified.

Previous report evidence: RC5 booking versus active session, start/extend/resume/transfer, booking ownership and no shortening paid sessions.

API, entity/migration, UI, authorization and test linkage: only as identified by evidence above; other dimensions need verification. Physical status: not independently verified. Priority/owner: determine from work packages in 08 and 09.

## RES-03 — Buffers and payment holds

Previous: Done. Current: **IMPLEMENTED — TESTING PENDING**.

Evidence: `Backend/Services/StationOccupancy.cs:54; Backend/Data/Migrations/20261213120000_BookingOccupancyProtection.cs`.

Remaining: Preparation buffer and hold expiry fields exist; payment-hold semantics and concurrent expiration revalidation require PostgreSQL evidence.

Previous report evidence: Configurable five-minute preparation gap and 15-minute pending hold. Confirm expired hold revalidation.

API, entity/migration, UI, authorization and test linkage: only as identified by evidence above; other dimensions need verification. Physical status: not independently verified. Priority/owner: determine from work packages in 08 and 09.

## RES-04 — Extension UI and transfer

Previous: Partial. Current: **PARTIALLY IMPLEMENTED**.

Evidence: `Client/LockScreen/ExtendSessionWindow.xaml; Client/LockScreen/ViewModels/CustomerExtensionViewModel.cs; Backend/Tests/IntegrationTests/CustomerSessionPostgreSqlTests.cs:428`.

Remaining: Restriction UI and alternatives have source; live station transfer and physical acceptance remain pending.

Previous report evidence: Admin duration filtering reported. Gamer professional popup/shorter packages/alternative stations need RC8 evidence.

API, entity/migration, UI, authorization and test linkage: only as identified by evidence above; other dimensions need verification. Physical status: not independently verified. Priority/owner: determine from work packages in 08 and 09.

## RES-05 — Full reservation operations

Previous: Verify. Current: **PARTIALLY IMPLEMENTED**.

Evidence: `Backend/Controllers/BusinessModulesController.cs:297; Backend/Controllers/BusinessModulesController.cs:320; Frontend/AdminDashboard/src/features/bookings/pages/Bookings.tsx`.

Remaining: Create, confirm, cancel and convert-to-session exist. Full calendar, group, reschedule, no-show, deposits, check-in and reminder workflows need verification.

Previous report evidence: Daily/weekly/monthly calendar, group bookings, deposits, no-show, cancel/reschedule, reminders, maintenance blocks and staff overrides.

API, entity/migration, UI, authorization and test linkage: only as identified by evidence above; other dimensions need verification. Physical status: not independently verified. Priority/owner: determine from work packages in 08 and 09.

## UI-01 — Existing Admin theme

Previous: Done. Current: **NEEDS VERIFICATION**.

Evidence: `Frontend/shared-ui/src/main.css; Client/LockScreen/Styles/ElectricArena.xaml:8`.

Remaining: Admin source remains separate from WPF tokens; no authoritative before/after visual comparison was made.

Previous report evidence: Reported unchanged in RC6. Preserve palette, branding and design tokens; add consistent live-data screens.

API, entity/migration, UI, authorization and test linkage: only as identified by evidence above; other dimensions need verification. Physical status: not independently verified. Priority/owner: determine from work packages in 08 and 09.

## UI-02 — Gamer authentication panel

Previous: Done. Current: **IMPLEMENTED — TESTING PENDING**.

Evidence: `Client/LockScreen/CustomerAccountPanel.xaml; Client/LockScreen/ViewModels/CustomerAccountViewModel.cs`.

Remaining: Account panel and view model exist. Actual registration and login on PC2 with real SMS remains unverified.

Previous report evidence: Dark lime-accented login and registration panel; real rendered panel screenshots reported, not full physical acceptance.

API, entity/migration, UI, authorization and test linkage: only as identified by evidence above; other dimensions need verification. Physical status: not independently verified. Priority/owner: determine from work packages in 08 and 09.

## UI-03 — Fullscreen esports Lock Screen

Previous: Missing. Current: **IMPLEMENTED — TESTING PENDING**.

Evidence: `Client/LockScreen/MainWindow.xaml; Client/LockScreen/Styles/ElectricArena.xaml:8`.

Remaining: Five requested colors present in WPF resources; design, artwork and physical displays not fully verified.

Previous report evidence: Cinematic artwork and desktop layout; complete shared WPF styles, typography, accessibility and licensed assets.

API, entity/migration, UI, authorization and test linkage: only as identified by evidence above; other dimensions need verification. Physical status: not independently verified. Priority/owner: determine from work packages in 08 and 09.

## UI-04 — Player Hub and game library

Previous: Partial. Current: **PARTIALLY IMPLEMENTED**.

Evidence: `Client/LockScreen/QuickHudWindow.xaml; Client/LockScreen/ViewModels/DashboardViewModel.cs; Client/LockScreen/FoodMenuView.xaml`.

Remaining: Player Hub and food source exist; customer transfer, full profile and real launch/physical integration need verification.

Previous report evidence: Existing game catalogue; full player-facing navigation, cover art, approved launch, wallet, bill, orders, assistance and profile pending.

API, entity/migration, UI, authorization and test linkage: only as identified by evidence above; other dimensions need verification. Physical status: not independently verified. Priority/owner: determine from work packages in 08 and 09.

## UI-05 — Floating HUD

Previous: Partial. Current: **IMPLEMENTED — TESTING PENDING**.

Evidence: `Client/LockScreen/QuickHudWindow.xaml; Client/LockScreen/Services/GlobalHotkey.cs`.

Remaining: Timer source exists; gameplay, multi-monitor and DPI acceptance pending.

Previous report evidence: Existing timer foundation. Verify automatic popup, HH:MM:SS, drag, minimize/restore, expand, opacity, position, shortcut and multi-monitor.

API, entity/migration, UI, authorization and test linkage: only as identified by evidence above; other dimensions need verification. Physical status: not independently verified. Priority/owner: determine from work packages in 08 and 09.

## UI-06 — Warning schedule

Previous: Verify. Current: **IMPLEMENTED — TESTING PENDING**.

Evidence: `Client/LockScreen/Services/SessionWarningScheduler.cs:15; Client/Tests/SessionWarningSchedulerTests.cs`.

Remaining: Required seven warning thresholds are defaults; current tests and physical behavior pending.

Previous report evidence: 15, 10, 5, 4, 3, 2, 1 minutes; optional sound, dismissal, no duplicate windows; reschedule on extension.

API, entity/migration, UI, authorization and test linkage: only as identified by evidence above; other dimensions need verification. Physical status: not independently verified. Priority/owner: determine from work packages in 08 and 09.

## UI-07 — Admin timer settings

Previous: Verify. Current: **IMPLEMENTED — TESTING PENDING**.

Evidence: `Backend/Services/TimerSettingsService.cs; Frontend/AdminDashboard/src/features/settings/pages/TimerSettingsPage.tsx; Client/Agent/Agent/TimerSettingsSync.cs`.

Remaining: Settings API, Admin UI and sync source exist; frontend suite ran with one unrelated navigation failure, and physical hotkey/overlay acceptance remains pending.

Previous report evidence: Database-controlled thresholds, repeat interval, sound/volume, display duration, position, opacity, shortcut and extension permission.

API, entity/migration, UI, authorization and test linkage: only as identified by evidence above; other dimensions need verification. Physical status: not independently verified. Priority/owner: determine from work packages in 08 and 09.

## UI-08 — Reservation restriction popup

Previous: Verify. Current: **IMPLEMENTED — TESTING PENDING**.

Evidence: `Client/LockScreen/ExtendSessionWindow.xaml; Client/LockScreen/ViewModels/CustomerExtensionViewModel.cs`.

Remaining: Source exists; actual popup and alternate station workflow need physical test.

Previous report evidence: RC8 evidence needed. Hide unavailable actions, display maximum duration and eligible shorter options; no next-customer personal data.

API, entity/migration, UI, authorization and test linkage: only as identified by evidence above; other dimensions need verification. Physical status: not independently verified. Priority/owner: determine from work packages in 08 and 09.

## UI-09 — Visual and performance QA

Previous: Pending. Current: **BLOCKED — EXTERNAL DEPENDENCY**.

Evidence: `Documentation/Project/GCMS_MASTER_IMPLEMENTATION_TRACKER.md`.

Remaining: Dedicated workstations, displays and games required for physical and performance evidence.

Previous report evidence: Actual screenshots, 1080p/1440p/4K, DPI, multi-monitor, CPU/GPU/memory and real game fullscreen modes.

API, entity/migration, UI, authorization and test linkage: only as identified by evidence above; other dimensions need verification. Physical status: not independently verified. Priority/owner: determine from work packages in 08 and 09.

## FNB-01 — Catalogue and counter food sales

Previous: Done. Current: **IMPLEMENTED — TESTING PENDING**.

Evidence: `Backend/Controllers/BusinessModulesController.cs:172; Backend/Controllers/BusinessModulesController.cs:231`.

Remaining: Counter category, product and order API source exists; live payment, stock and receipt behavior not independently exercised.

Previous report evidence: Existing APIs and stock movements. Extend, do not create duplicate systems.

API, entity/migration, UI, authorization and test linkage: only as identified by evidence above; other dimensions need verification. Physical status: not independently verified. Priority/owner: determine from work packages in 08 and 09.

## FNB-02 — Product controls

Previous: Partial. Current: **PARTIALLY IMPLEMENTED**.

Evidence: `Backend/Controllers/BusinessModulesController.cs:185; Backend/Models/BusinessModuleEntities.cs`.

Remaining: Catalogue and prices exist; variants, add-ons, discounts, costs and preparation time need feature-by-feature review.

Previous report evidence: Verify categories, descriptions, prices, cost, variants/add-ons, preparation time, discounts, archive and availability.

API, entity/migration, UI, authorization and test linkage: only as identified by evidence above; other dimensions need verification. Physical status: not independently verified. Priority/owner: determine from work packages in 08 and 09.

## FNB-03 — Food photographs

Previous: Missing. Current: **IMPLEMENTED — TESTING PENDING**.

Evidence: `Backend/Controllers/FoodController.cs:66; Backend/Services/FoodImageProcessor.cs; Frontend/AdminDashboard/src/features/food/ProductPhotos.tsx`.

Remaining: Image upload and processing source exists; full security and workflow testing pending.

Previous report evidence: Admin upload/preview/crop/resize/replace/remove; JPEG/PNG/WebP, validate content/dimensions/size, thumbnails and persistent versioned storage.

API, entity/migration, UI, authorization and test linkage: only as identified by evidence above; other dimensions need verification. Physical status: not independently verified. Priority/owner: determine from work packages in 08 and 09.

## FNB-04 — Gamer menu

Previous: Missing. Current: **PARTIALLY IMPLEMENTED**.

Evidence: `Client/LockScreen/FoodMenuView.xaml; Client/LockScreen/ViewModels/CustomerFoodViewModel.cs`.

Remaining: Menu source exists; variants/add-ons and connected behavior need verification.

Previous report evidence: WPF photo cards, categories, search, details, quantities, variants/add-ons, live prices/availability and cached fallback images.

API, entity/migration, UI, authorization and test linkage: only as identified by evidence above; other dimensions need verification. Physical status: not independently verified. Priority/owner: determine from work packages in 08 and 09.

## FNB-05 — Cart and checkout

Previous: Missing. Current: **IMPLEMENTED — TESTING PENDING**.

Evidence: `Backend/Controllers/CustomerPortalController.cs:155; Backend/Services/FoodOrderService.cs`.

Remaining: Order and checkout source exists; current race and payment tests not run.

Previous report evidence: Order notes, totals, wallet/session-linked payment, server price validation, idempotency and customer/station/session association.

API, entity/migration, UI, authorization and test linkage: only as identified by evidence above; other dimensions need verification. Physical status: not independently verified. Priority/owner: determine from work packages in 08 and 09.

## FNB-06 — Live orders and POS

Previous: Partial. Current: **PARTIALLY IMPLEMENTED**.

Evidence: `Backend/Services/FoodOrderService.cs:83; Backend/Services/FoodOrderService.cs:273; Frontend/AdminDashboard/src/features/food/pages/Kitchen.tsx`.

Remaining: Gaming PC orders, stock and cancellation source exist. Physical receipt, status delivery, error handling and all counter interactions need tests.

Previous report evidence: Existing food sales; live gamer orders, status, counter integration, notifications, refunds and order history pending.

API, entity/migration, UI, authorization and test linkage: only as identified by evidence above; other dimensions need verification. Physical status: not independently verified. Priority/owner: determine from work packages in 08 and 09.

## FNB-07 — Kitchen Dashboard

Previous: Missing. Current: **PARTIALLY IMPLEMENTED**.

Evidence: `Backend/Models/FoodEntities.cs:49; Frontend/AdminDashboard/src/features/food/pages/Kitchen.tsx`.

Remaining: NEW, PREPARING, READY, DELIVERED, CANCELLED exist; distinct ACCEPTED state absent from inspected status model.

Previous report evidence: Pending → Accepted → Preparing → Ready → Served; cancellation; station, items, notes and elapsed time; limited staff access.

API, entity/migration, UI, authorization and test linkage: only as identified by evidence above; other dimensions need verification. Physical status: not independently verified. Priority/owner: determine from work packages in 08 and 09.

## FNB-08 — Inventory operations

Previous: Partial. Current: **PARTIALLY IMPLEMENTED**.

Evidence: `Backend/Controllers/BusinessModulesController.cs:224; Backend/Services/FoodOrderService.cs:104`.

Remaining: Stock movements and decrements exist; supplier/purchase, recipes, waste and low-stock scope has not been demonstrated.

Previous report evidence: Verify opening stock, receipts, suppliers, adjustments, ingredients/recipes, waste, low stock and reports.

API, entity/migration, UI, authorization and test linkage: only as identified by evidence above; other dimensions need verification. Physical status: not independently verified. Priority/owner: determine from work packages in 08 and 09.

## FNB-09 — Transactional stock/order integration

Previous: Missing. Current: **IMPLEMENTED — TESTING PENDING**.

Evidence: `Backend/Services/FoodOrderService.cs; Backend/Tests/IntegrationTests/CustomerSessionPostgreSqlTests.cs`.

Remaining: Transaction code exists; no current concurrent stock/refund test was executed.

Previous report evidence: Reserve/consume per defined state; concurrent oversell protection, restore eligible cancellations exactly once and safe refunds.

API, entity/migration, UI, authorization and test linkage: only as identified by evidence above; other dimensions need verification. Physical status: not independently verified. Priority/owner: determine from work packages in 08 and 09.

## FNB-10 — Realtime menu / order sync

Previous: Missing. Current: **PARTIALLY IMPLEMENTED**.

Evidence: `Client/LockScreen/ViewModels/CustomerFoodViewModel.cs; Frontend/AdminDashboard/src/features/food/pages/Kitchen.tsx`.

Remaining: Player and kitchen views exist; tracker describes polling, not a fully verified push and reconnect contract. Measure actual update propagation.

Previous report evidence: Authenticated SignalR events + API refresh after reconnect; correct gamer notification, image invalidation and stock updates.

API, entity/migration, UI, authorization and test linkage: only as identified by evidence above; other dimensions need verification. Physical status: not independently verified. Priority/owner: determine from work packages in 08 and 09.

## BIL-01 — Invoice and PDF receipts

Previous: Done. Current: **IMPLEMENTED — TESTING PENDING**.

Evidence: `Backend/Controllers/BillingController.cs:113; Backend/Controllers/BillingController.cs:125; Backend/Services/ReceiptService.cs`.

Remaining: Receipt and PDF routes exist. Production printer and reconciliation are not demonstrated.

Previous report evidence: Existing invoice APIs and PDF receipts reported. Preserve existing numbering and historical records.

API, entity/migration, UI, authorization and test linkage: only as identified by evidence above; other dimensions need verification. Physical status: not independently verified. Priority/owner: determine from work packages in 08 and 09.

## BIL-02 — Combined bill

Previous: Partial. Current: **PARTIALLY IMPLEMENTED**.

Evidence: `Backend/Services/CustomerSessionService.cs:160; Backend/Services/CustomerSessionService.cs:186; Backend/Services/FinalInvoiceComposer.cs:71`.

Remaining: Current bill has food; final invoice composer creates session and extension lines only. Food-inclusive final document and reconciliation are missing.

Previous report evidence: Gaming and food sales exist separately; integrate package, extension, food, tax, discounts and membership charges.

API, entity/migration, UI, authorization and test linkage: only as identified by evidence above; other dimensions need verification. Physical status: not independently verified. Priority/owner: determine from work packages in 08 and 09.

## BIL-03 — Current bill / finalization

Previous: Pending. Current: **PARTIALLY IMPLEMENTED**.

Evidence: `Backend/Services/CustomerSessionService.cs:160; Backend/Services/CustomerSessionService.cs:186`.

Remaining: Current bill source includes food; final invoice reconciliation and no double charge not established.

Previous report evidence: Gamer and Admin bill, amounts paid/due, immutable line snapshots and pending food rules. No double wallet deduction.

API, entity/migration, UI, authorization and test linkage: only as identified by evidence above; other dimensions need verification. Physical status: not independently verified. Priority/owner: determine from work packages in 08 and 09.

## BIL-04 — Corrections and reconciliation

Previous: Verify. Current: **PARTIALLY IMPLEMENTED**.

Evidence: `Backend/Services/InvoiceBalance.cs:15; Backend/Controllers/BillingController.cs:99`.

Remaining: Paid/due and refund paths exist; comprehensive credit notes, tax, split-payment and prepaid reconciliation require evidence.

Previous report evidence: Refunds, credits, split payments, cash/UPI/card recording and receipt reprints. Confirm tax/rounding rules and legal requirements.

API, entity/migration, UI, authorization and test linkage: only as identified by evidence above; other dimensions need verification. Physical status: not independently verified. Priority/owner: determine from work packages in 08 and 09.

## BIL-05 — Mobile invoice delivery

Previous: Missing. Current: **NEEDS VERIFICATION**.

Evidence: `Backend/Services/SmsProviders.cs:64; Backend/Services/ReceiptService.cs`.

Remaining: SMS OTP adapter is not proof of invoice delivery. Secure invoice links, delivery tracking and WhatsApp need end-to-end source and provider verification.

Previous report evidence: Secure expiring/authenticated links; SMS/authorized WhatsApp, retry, delivery status, resend; actual provider required.

API, entity/migration, UI, authorization and test linkage: only as identified by evidence above; other dimensions need verification. Physical status: not independently verified. Priority/owner: determine from work packages in 08 and 09.

## BIZ-01 — Memberships

Previous: Missing. Current: **EXCLUDED FROM BUILD**.

Evidence: `Backend/GamingCafe.Api.csproj:25; Backend/GamingCafe.Api.csproj:28`.

Remaining: Membership controller, service, model and migration excluded by default unless experimental flag is enabled.

Previous report evidence: Draft excluded from build. Complete VIP, monthly/prepaid hours, food discounts, loyalty, expiry and transactional redemption.

API, entity/migration, UI, authorization and test linkage: only as identified by evidence above; other dimensions need verification. Physical status: not independently verified. Priority/owner: determine from work packages in 08 and 09.

## BIZ-02 — Staff roles

Previous: Partial. Current: **PARTIALLY IMPLEMENTED**.

Evidence: `Backend/Controllers/AuthControllers.cs:530; Backend/Controllers/FoodController.cs:20`.

Remaining: Role endpoints and broad staff/administrator checks exist. Role-by-action least privilege, particularly kitchen-only access, needs review.

Previous report evidence: Existing role APIs; verify manager/cashier/floor/kitchen/inventory/accountant permissions and backend enforcement.

API, entity/migration, UI, authorization and test linkage: only as identified by evidence above; other dimensions need verification. Physical status: not independently verified. Priority/owner: determine from work packages in 08 and 09.

## BIZ-03 — Cash drawer and expenses

Previous: Done. Current: **PARTIALLY IMPLEMENTED**.

Evidence: `Backend/Controllers/BusinessModulesController.cs:34; Backend/Controllers/BusinessModulesController.cs:91; Backend/Services/ReportingAndAnalyticsService.cs:128`.

Remaining: Cash and expense APIs exist; analytics hard-codes wallet inflow to zero, so reconciliation is not reliable.

Previous report evidence: Existing APIs; verify shift opening/closing, reconciliation, refunds, discrepancy reports and audit trails.

API, entity/migration, UI, authorization and test linkage: only as identified by evidence above; other dimensions need verification. Physical status: not independently verified. Priority/owner: determine from work packages in 08 and 09.

## BIZ-04 — Offers and reports

Previous: Partial. Current: **IMPLEMENTED — BUG FOUND**.

Evidence: `Backend/Services/ReportingAndAnalyticsService.cs:128; Backend/Services/ReportingAndAnalyticsService.cs:136; Backend/Controllers/ReportsController.cs:61`.

Remaining: Analytics hard-codes wallet top-up and cash-wallet amounts to zero and returns zero customer wallet balances; known financial-reporting inconsistency.

Previous report evidence: Existing APIs. Verify real revenue, utilization, visits, booking metrics, stock, expenses, date filters, CSV/PDF and payment breakdown.

API, entity/migration, UI, authorization and test linkage: only as identified by evidence above; other dimensions need verification. Physical status: not independently verified. Priority/owner: determine from work packages in 08 and 09.

## BIZ-05 — Admin UI completeness

Previous: Verify. Current: **NEEDS VERIFICATION**.

Evidence: `Frontend/AdminDashboard/src/App.tsx:166; Documentation/Project/Audit/03_ADMIN_BUTTON_AUDIT.md`.

Remaining: Static UI inventory is not a functional audit. Test each action, role, API and stored result.

Previous report evidence: Existing theme retained; trace every route, button, form, error state and permission. Add missing modules without replacing palette.

API, entity/migration, UI, authorization and test linkage: only as identified by evidence above; other dimensions need verification. Physical status: not independently verified. Priority/owner: determine from work packages in 08 and 09.

## OPS-01 — Standalone cloud deployment

Previous: Missing. Current: **NEEDS VERIFICATION**.

Evidence: `Backend/Program.cs; Documentation/Project/ReleaseNotes/1.0.2-rc10.md`.

Remaining: Search did not find a Dockerfile or UseForwardedHeaders in inspected project paths; full cloud architecture review pending.

Previous report evidence: Backend deployment package/Dockerfile, Windows dependency audit, React build, reverse proxy and SignalR WebSocket forwarding.

API, entity/migration, UI, authorization and test linkage: only as identified by evidence above; other dimensions need verification. Physical status: not independently verified. Priority/owner: determine from work packages in 08 and 09.

## OPS-02 — Cloud DNS/TLS and networking

Previous: Blocked. Current: **BLOCKED — EXTERNAL DEPENDENCY**.

Evidence: `Backend/Program.cs:125; Client/Agent/Security/ServerTlsDiagnostics.cs:86`.

Remaining: Cloud domain, host, proxy and trusted certificate require infrastructure and external connectivity.

Previous report evidence: Domain/hosting approval; publicly trusted certificate, renewal, trusted proxies, private PostgreSQL; Agent outbound 443.

API, entity/migration, UI, authorization and test linkage: only as identified by evidence above; other dimensions need verification. Physical status: not independently verified. Priority/owner: determine from work packages in 08 and 09.

## OPS-03 — Data storage

Previous: Pending. Current: **PARTIALLY IMPLEMENTED**.

Evidence: `Backend/Data/FoodModelBuilderExtensions.cs; Backend/Controllers/FoodController.cs:62`.

Remaining: Food images persist in DB source. Cloud storage, invoice link storage, backup and access controls are not accepted.

Previous report evidence: Protected persistent food images, secure invoice links, private database access, secret injection and migrations.

API, entity/migration, UI, authorization and test linkage: only as identified by evidence above; other dimensions need verification. Physical status: not independently verified. Priority/owner: determine from work packages in 08 and 09.

## OPS-04 — Offline/reconnect

Previous: Verify. Current: **PARTIALLY IMPLEMENTED**.

Evidence: `Client/LockScreen/Services/LockScreenStateMachine.cs:321; Client/Agent/LockScreen/SessionRecoveryStore.cs:6`.

Remaining: Monotonic expiry and fail-locked recovery source exist; outage, restart and reconciliation require physical tests.

Previous report evidence: Bounded authorized time, fail-safe expiry, reconciliation after reconnect/reboot, no unverified offline extensions or wallet recharge.

API, entity/migration, UI, authorization and test linkage: only as identified by evidence above; other dimensions need verification. Physical status: not independently verified. Priority/owner: determine from work packages in 08 and 09.

## OPS-05 — Backup/restore

Previous: Partial. Current: **PARTIALLY IMPLEMENTED**.

Evidence: `Scripts/Deployment/Scripts/Backup-Database.ps1; Scripts/Deployment/Scripts/Restore-Database.ps1`.

Remaining: Scripts exist. Encrypted off-machine backup, scheduled retention, independent restore and RPO/RTO are unverified.

Previous report evidence: Backup-Database.ps1 reported. Verify encrypted backup scheduling, retention, isolated restore and documented recovery targets.

API, entity/migration, UI, authorization and test linkage: only as identified by evidence above; other dimensions need verification. Physical status: not independently verified. Priority/owner: determine from work packages in 08 and 09.

## OPS-06 — Monitoring and CI/CD

Previous: Pending. Current: **PARTIALLY IMPLEMENTED**.

Evidence: `.github/workflows/ci.yml; Backend/Program.cs`.

Remaining: A CI workflow and health code exist; alerting, production deployment, rollback and monitoring operations are not independently accepted.

Previous report evidence: Health/readiness, structured sanitized logs, alerts, deployment rollback and reproducible builds; verify existing CI before changing.

API, entity/migration, UI, authorization and test linkage: only as identified by evidence above; other dimensions need verification. Physical status: not independently verified. Priority/owner: determine from work packages in 08 and 09.

## SEC-01 — Application security

Previous: Verify. Current: **IMPLEMENTED — BUG FOUND**.

Evidence: `Backend/Services/CustomerAuthService.cs:104; Backend/Controllers/CustomerPortalController.cs:15; Backend/Program.cs:247`.

Remaining: Registration enumerates existing username/mobile; test SMS is explicitly refused outside Development. Full MFA, RBAC, TLS, IPC and secret review remains open.

Previous report evidence: Admin MFA, RBAC, customer/device isolation, token refresh/revoke, CSRF/CORS, rate limits, IPC, uploads, payment webhooks and invoice links.

API, entity/migration, UI, authorization and test linkage: only as identified by evidence above; other dimensions need verification. Physical status: not independently verified. Priority/owner: determine from work packages in 08 and 09.

## SEC-02 — Signing and update supply chain

Previous: Blocked. Current: **BLOCKED — EXTERNAL DEPENDENCY**.

Evidence: `Release/GCMS-1.0.2-rc9/RELEASE_STATUS.md; Client/Agent/Commands/CommandExecutor.cs:363`.

Remaining: RC9 Setup is NotSigned; signing certificate and verified signed update workflow required.

Previous report evidence: Approved signing certificate; verify signed manifests, package hash/publisher, anti-replay/downgrade and rollback.

API, entity/migration, UI, authorization and test linkage: only as identified by evidence above; other dimensions need verification. Physical status: not independently verified. Priority/owner: determine from work packages in 08 and 09.

## QA-01 — Final RC8 regression and package

Previous: Pending. Current: **PARTIALLY IMPLEMENTED**.

Evidence: `Documentation/Project/ReleaseNotes/1.0.2-rc8.md:45; Release/GCMS-1.0.2-rc8/SOURCE-MANIFEST.json`.

Remaining: RC8 package exists and release notes report full integration 249/249; result is historical, not independently rerun.

Previous report evidence: Full integration not reported; package, version, hash, source fingerprint and no-secret scan still needed.

API, entity/migration, UI, authorization and test linkage: only as identified by evidence above; other dimensions need verification. Physical status: not independently verified. Priority/owner: determine from work packages in 08 and 09.

## QA-02 — Physical and cloud acceptance

Previous: Blocked. Current: **BLOCKED — EXTERNAL DEPENDENCY**.

Evidence: `Release/GCMS-1.0.2-rc9/RELEASE_STATUS.md`.

Remaining: Physical two-PC and cloud acceptance evidence not available.

Previous report evidence: Authorized dedicated PC2, graphical screenshots, gaming performance, network failure, kiosk recovery and cross-network cloud tests.

API, entity/migration, UI, authorization and test linkage: only as identified by evidence above; other dimensions need verification. Physical status: not independently verified. Priority/owner: determine from work packages in 08 and 09.

