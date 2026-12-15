# GCMS master implementation tracker (single-cafe product, no SaaS)

**Started:** 13 December 2026, from the RC4 baseline (`Release\GCMS-1.0.2-rc4`; Client 1.0.2.4; Setup SHA-256 `CF6C5F66...DFD8`).
**Maintained:** by every implementation pass.

**Scope.** Requirements come from the "Complete professional esports gaming cafe management product" prompt (sections 1–78). Each row was traced in source from the interface to the database. A file or button existing is not counted as a working feature.

**Statuses:** IMPLEMENTED · FIXED · AUTOMATED TEST PASSED · MANUAL TEST PASSED · PENDING MANUAL TEST · PARTIAL · NOT IMPLEMENTED · FAILED · BLOCKED.

"Real run" means real processes on PC1. No PC2 test and no external-provider test has been performed.

## 0. Repository safety (13 Dec 2026)

| Check | Result |
|---|---|
| Repository root | `C:/Users/Roope/OneDrive/Desktop/Gamingcafe1/Gaming__software-` (branch `Dev-roo`, HEAD `f70c54d`) |
| Merge conflicts | none (`git diff --name-only --diff-filter=U` empty) |
| Stashes | 6 existing stashes, left untouched |
| Working tree | 74 modified and 63 untracked files: developer and RC1–RC4 work, preserved and not committed |
| Releases | rc1, rc2, rc3, rc4 and older rc4/rc5 folders preserved; none overwritten |

## 1. Existing functionality inventory (what the code really contains)

**Backend:** ASP.NET Core .NET 10 modular monolith, EF Core + PostgreSQL, 26 migrations.
- **Controllers:** auth, devices, approvals, commands, credentials, logs, status, sessions, pricing, billing and final invoices, wallet, customers, settings, stations, layouts, notifications, reports, roles, permissions, users, branches, certificates, arena actions, and business modules (cash drawer, expenses, offers, POS categories/products/orders/stock movements/receipts with PDF, bookings, games, tournaments).
- **Tables:** sessions, rates, packages, quotes, invoices, payments, final invoices, extension requests, transfers, customers, customer wallets plus ledger, cash drawer shifts and movements, expenses, offers, POS catalogue, orders and stock movements, station bookings, games, game devices, tournaments, notifications, outbox, audit, security events.

**Admin dashboard (React/Vite, red-and-black theme):** routes for overview, floor, sessions, billing, food, members, bookings, games, tournaments, staff, reports, cash drawer, expenses, offers, settings, notifications, customers, users, roles, audit, security, devices, commands and display. Only `floor/GroupBooking.tsx` and `floor/Floor.tsx` still use the browser-local demo store.

**Agent / Lock Screen (WPF):** Windows service Agent (SignalR, heartbeats, commands, session ordering, single instance, maintenance and recovery, dev instance, endpoint migration). Lock Screen with overlay, maintenance, recovery centre, quick HUD, session notification window and timer.

**Compiled out:** memberships and the WalletAccounts ledger (`EXPERIMENTAL_MEMBERSHIP`, `Compile Remove` in `Backend/GamingCafe.Api.csproj`). They are not part of the product.

## 2. Requirement status by milestone

### Milestone 0: RC4 stabilisation

| Req | Item | Status | Evidence / gap |
|---|---|---|---|
| 5–8 | RC4 certificate verification code (20 hex digits), fetch without trust, `Set-AgentEndpoint -FetchFromServer -PairingCode` | IMPLEMENTED; AUTOMATED TEST PASSED; PENDING MANUAL TEST | `CertificatePairingTests` (5), `SetAgentEndpoint.Tests.ps1` (15); live fetch against the local Backend. The code is computed from the approved certificate, never hard-coded. |
| 7 | Certificate substitution between approval and use | IMPLEMENTED (by design) | Trust is the exact approved leaf (self-signed, CA=false, so it can sign nothing else). Normal chain validation then accepts only that certificate. No trust-all path exists. |
| 7 | LAN trust scoped narrowly | PARTIAL | Installed in LocalMachine\Root (machine-wide), but the certificate is a non-CA leaf naming only the server, so it can only vouch for itself. Per-application pinning is not implemented. |
| 8 | Graphical endpoint migration in Client Setup | PARTIAL | Setup migrates a registered PC when rerun (`-MigrateEndpoint`); no dedicated "repair / move server" screen. |
| 9 | PC1 network: ROOPESH also resolves to the WSL IP; firewall; Public network; PC2 connectivity | BLOCKED (administrator approval, PC2) | Detection, advice, `-ConfigureFirewall` with rollback are implemented (RC3). Applying them needs the owner. 7 Windows-created any-address `gamingcafe.api.exe` rules found; disabling them needs the owner's decision. |
| 16 | Setup prerequisites (version, edition, architecture, administrator, disk, runtime, pending restart, existing install, rollback) | IMPLEMENTED; AUTOMATED TEST PASSED (17); PENDING MANUAL TEST | Screen not seen running (needs elevation / PC2). |
| 17 | Repair verifies SHA-256; build revision 1.0.2.N; upgrade from rc1–rc4 | IMPLEMENTED; AUTOMATED TEST PASSED (93 checks) | Physical upgrade pending. |
| 18 | Agent reliability (service recovery, single instance, heartbeats, reconnect, `--help`) | IMPLEMENTED; AUTOMATED TEST PASSED; real run (dev Agent online, 0 rejected heartbeats) | Windows reboot and physical PC2 pending. |
| 19 | Remote commands end to end with states | IMPLEMENTED; AUTOMATED TEST PASSED | Session operations correctly go through the Sessions API. Physical restart and shutdown pending. UPDATE_CLIENT BLOCKED (no code-signing certificate). |
| 54 | Kiosk: CMD/PowerShell for the customer | IMPLEMENTED (RC3, `Set-GcmsCustomerShellRestrictions.ps1`); PENDING MANUAL TEST | Explorer-enforced. |
| 54 | Separate restrictions for locked / active / maintenance / recovery | NOT IMPLEMENTED | Locked state = overlay; policies are static. Design decision needed. |
| 54 | Assigned Access, Shell Launcher, Keyboard Filter, AppLocker rules | NOT IMPLEMENTED | Edition-dependent (Enterprise/Education); Home PCs cannot enforce AppLocker. |
| 55 | Maintenance and recovery | IMPLEMENTED; AUTOMATED TEST PASSED; PENDING MANUAL TEST | |

### Milestone 1: configuration, cloud and enrollment

| Req | Item | Status | Evidence / gap |
|---|---|---|---|
| 13 | Actual `Backend/.env` and `Frontend/.env`; Local, LAN and Production profiles | IMPLEMENTED; AUTOMATED TEST PASSED | `Configure-GCMS.ps1`; every documented key is read. |
| 13 | Cloud staging / cloud production profiles; public URL, trusted proxies, OTP/SMS/payment/storage settings | NOT IMPLEMENTED | Variables would be unused until those features exist; adding them now would break the "every key consumed" rule. |
| 10–11 | Cloud Admin server (same-origin, reverse proxy, forwarded headers, WebSocket, port 443, public certificate) | NOT IMPLEMENTED | No `UseForwardedHeaders`, Dockerfile or proxy configuration. The Agent already uses normal certificate validation, so public certificates work. |
| 12 | Separate device enrollment codes (short-lived, single-use, bound, revocable, audited) | IMPLEMENTED; AUTOMATED TEST PASSED; PENDING MANUAL TEST (PC2) | `DeviceEnrollmentService`; Admin > Device approval > Enrollment codes (create / list / revoke; code shown once); Client Setup field. A valid code approves the PC through the normal approval path, attributed to the issuing admin, and sets the station name. Codes: 60-bit, HMAC-stored, at most 24 h, single use by default, concurrency-safe, throttled after 5 failures in 15 minutes, audited. Not the certificate code. |
| 14 | Start/Stop Local and LAN, Test-GCMSConfiguration, VS Code | IMPLEMENTED; real run | |
| 15 | Certificate Manager (generate, import, renew, export, change endpoint, rollback, key access, code display) | IMPLEMENTED; read-only parts real run; PENDING MANUAL TEST (disposable machine script ready) | Cloud TLS mode not implemented. |

### Milestone 2: premium WPF and customer authentication

| Req | Item | Status | Gap |
|---|---|---|---|
| 21–23 | Esports design system (Electric Arena tokens, fonts), cinematic Lock Screen | NOT IMPLEMENTED | The current Lock Screen uses its own styles; no new design system yet. Font licences must be confirmed (Rajdhani, Inter and JetBrains Mono are SIL OFL; they must be bundled with licence files). |
| 24 | Customer self-registration on the gaming PC | IMPLEMENTED; AUTOMATED TEST PASSED; PENDING MANUAL TEST (PC2) | `CustomerAuthService` + `customer_accounts`. The account is created only after OTP verification, then appears in Admin > Customers. Lock Screen panel (Electric Arena). |
| 25 | Customer login and OTP | IMPLEMENTED; AUTOMATED TEST PASSED; real SMS BLOCKED (provider account) | Password then OTP. BCrypt; OTP stored as HMAC only, 5-minute expiry, 5 attempts, 30 s resend cooldown, 3 sends, atomic single use; per-mobile and per-station limits; generic failures; 15-minute lockout; recovery with decoy challenges. Sessions are opaque, bound to the station, SHA-256 stored, 8 h, revoked at logout, new sign-in or end of the gaming session. Relayed only through the Agent (Device role). SMS providers: None (default), Http (generic gateway), Test (refused outside Development). |
| 26 | Admin customer management | PARTIAL | Profile CRUD, session history and wallet exist. Food history, memberships, reservations, invoices, totals, export and deactivation are not connected. |

### Milestone 3: pricing, wallet and payments

| Req | Item | Status | Gap |
|---|---|---|---|
| 27 | Dynamic gaming pricing (rates, packages, snapshots, quotes) | PARTIAL | Rates, packages, signed quotes and snapshots exist. Zone, VIP, premium-station, peak/off-peak, complimentary time and per-minute pricing are not confirmed. |
| 28 | Customer package selection on the gaming PC | IMPLEMENTED; AUTOMATED TEST PASSED; PENDING MANUAL TEST | Package cards (price from the pricing engine incl. tax, wallet balance). Packages that do not fit before the next reservation, or cost more than the balance, are disabled with the reason; the next customer is never named. |
| 29 | Customer wallet (ledger, top-up, debit, refund, idempotency) | PARTIAL | `CustomerWalletService` with ledger and idempotent top-ups, debits and refunds exists (staff-side). Not available to customers on the gaming PC; promotional credits and adjustments are not separate. |
| 30 | Payment gateway (UPI/card online, webhooks, reconciliation) | NOT IMPLEMENTED; BLOCKED (provider account and sandbox keys needed) | Cash, UPI, card and split are staff-recorded only. |
| 31 | Automatic session start after customer authentication and payment | IMPLEMENTED (wallet payment); AUTOMATED TEST PASSED; PENDING MANUAL TEST | `CustomerSessionService`: existing session start (reservation lock, invoice, UNLOCK command) + wallet ledger debit (serializable, idempotent). A retry with the same key returns the same session (charged once). If the debit fails the session is cancelled at once (nothing charged). Online payment depends on 30 (BLOCKED). **Failed-unlock recovery IMPLEMENTED; AUTOMATED TEST PASSED (rc8):** see section 4c. |

### Milestone 4: reservations

| Req | Item | Status | Evidence |
|---|---|---|---|
| 39 | Booking calendar UI (day/week/month, timeline, group, check-in, no-show, deposits, reminders) | PARTIAL | API: create, confirm, cancel, convert to session; Admin bookings page. Check-in, no-show, deposits, rescheduling, reminders and group bookings (still a local demo on the floor) are missing. |
| 40 | **Database-enforced reservation conflict protection** | **IMPLEMENTED; AUTOMATED TEST PASSED (13 Dec 2026)** | See section 3. |
| 41 | Reservation-aware extensions (latest permitted end, maximum extension, no charge when rejected) | **IMPLEMENTED; AUTOMATED TEST PASSED**: staff extensions, extension-request approval, resume after pause, customer requests from the PC, and **wallet-paid customer self-service extensions (rc8)** | Section 4c. |
| 41 | Admin extend dialog showing the limit | IMPLEMENTED; AUTOMATED TEST PASSED | `Sessions.tsx` ExtendForm caps the minutes at the permitted maximum, shows the reason and latest end, and disables submit when 0 (`ExtendForm.test.tsx`, 2). |
| 42 | Reservation restriction popup in WPF | IMPLEMENTED; AUTOMATED TEST PASSED; PENDING MANUAL TEST (rc8) | `ExtendSessionWindow` + `CustomerExtensionViewModel`: latest end incl. buffer, maximum minutes, the longest possible choice, disabled choices with the reason, free stations by name only. Screenshot `Screenshots/rc8-extensions/`. |
| 43 | Station transfer respecting future bookings | IMPLEMENTED (staff transfer); AUTOMATED TEST PASSED | The remaining paid time must fit on the target before another customer's booking (plus buffer), under the target's lock; otherwise the transfer is refused and nothing moves. Customer-initiated transfer is NOT IMPLEMENTED. |
| 44 | Admin booking settings | PARTIAL | `booking.preparation_buffer_minutes` (default 5) and `booking.pending_hold_minutes` (default 15) are read from system_settings. No settings page yet; the other policies are not implemented. |

### Milestone 5: Player Hub and timer

| Req | Item | Status | Gap |
|---|---|---|---|
| 33 | Floating timer HUD | IMPLEMENTED; AUTOMATED TEST PASSED (placement, shortcut); PENDING MANUAL TEST | Auto-shows when gaming starts; compact / expanded / minimized; drag (clamped to the screen, reset per session); global shortcut (RegisterHotKey, Admin-configurable, default Ctrl+Shift+G); Admin corner and opacity. Never takes focus from the game. |
| 34 | Warning popups (15, 10, 5, 4, 3, 2, 1 minutes) | IMPLEMENTED; AUTOMATED TEST PASSED; PENDING MANUAL TEST | `SessionWarningScheduler`: each threshold once, re-armed after an extension, no stale burst after a restart, only the most urgent on a jump. Popup with ADD TIME (opens the reservation-aware extension window). |
| 35 | Admin timer settings page | IMPLEMENTED; AUTOMATED TEST PASSED | `api/settings/timer` (GET staff, PUT owner/manager, validated, audited, pushed to stations as `TimerSettingsChanged`), device `api/device/settings/timer`; Agent `TimerSettingsSync` saves the last copy and replays it to a restarted Lock Screen; Admin page "Gamer PC timer" in the existing theme. |
| 36 | Player Hub | IMPLEMENTED (games, session, wallet & bill, notifications, support, account); PENDING MANUAL TEST | Uses most of the screen; cover-art game tiles; `GET api/customer-portal/bill` (gaming and extra time, paid, due, wallet). Food ordering is Phase C. |
| 37 | Game library and approved launch | PARTIAL | Approved catalogue, artwork and `games/{id}/launch` exist. Customer library UI is missing. |

### Milestones 6–8: food, kitchen, inventory and billing

| Req | Item | Status | Gap |
|---|---|---|---|
| 45 | Food photos (upload, validation, thumbnails, storage) | IMPLEMENTED; AUTOMATED TEST PASSED | Admin Food page: choose, 4:3 crop with zoom and position, replace, remove. Server: JPEG/PNG/WebP by content, 8 MB and 40 MP limits, camera orientation, re-encoded JPEG (no metadata or appended content), 800 px image and 320 px thumbnail in `food_product_images`. |
| 46–47 | Gaming PC food menu and orders | IMPLEMENTED; AUTOMATED TEST PASSED; PENDING MANUAL TEST | Player Hub "Food & drinks": photos, categories, search, cart, note, wallet checkout, order status. Order, stock and wallet debit commit together (serializable); a retry never orders twice; changed price or sold out is refused. Menu and prices refresh every 15 s while open (no server push). |
| 48 | Admin orders / POS | IMPLEMENTED for gaming PC orders; AUTOMATED TEST PASSED | New orders raise a dashboard notification. The counter cancel refuses wallet orders so money is only returned by the kitchen cancel. |
| 49 | Kitchen display | IMPLEMENTED; AUTOMATED TEST PASSED; PENDING MANUAL TEST | Admin "Kitchen display" (`/kitchen`): New, Preparing, Ready, Delivered; cancel returns stock and wallet money once. Refreshes every 5 s. The player is told of changes on the PC. |
| 50 | Inventory | PARTIAL | Gaming PC orders deduct stock and cancellation returns it; concurrent sales can no longer overwrite the stock count. Suppliers, purchases, recipes, wastage and low-stock alerts are missing. |
| 51 | Unified billing and invoices | PARTIAL | The player's current bill combines gaming, extra time and food ordered to the seat. A combined final invoice / PDF is not implemented (Phase D). |
| 52 | Invoice to the customer's phone (SMS/WhatsApp) | NOT IMPLEMENTED; BLOCKED (provider) | |
| 53 | Session completion privacy cleanup | PARTIAL | Lock and recovery exist. No customer login exists yet, so there is no customer data on the PC to clear. |

### Milestones 9–10: business operations and hardening

| Req | Item | Status |
|---|---|---|
| 56 | Memberships and prepaid hours | NOT IMPLEMENTED in the product (experimental code compiled out) |
| 57 | Staff roles and cash shifts | PARTIAL: RBAC roles and cash drawer shifts exist. Manager, cashier, kitchen, inventory and accountant roles, and attendance, are missing. |
| 58 | Analytics | PARTIAL: dashboard and reports from live data. Membership, wallet and food revenue separation, utilisation and peak hours are not confirmed. |
| 59 | Offline policy | PARTIAL: Agent keeps a bounded local deadline (monotonic). Documented behaviour for long outages is missing. |
| 60 | Signed Agent updates | IMPLEMENTED (verifier); BLOCKED (no code-signing certificate) |
| 61 | Diagnostics | PARTIAL: `Test-GCMSConfiguration.ps1` and Agent CLI checks. OTP, payment and notification providers don't exist yet. |
| 62 | Performance measurements | NOT IMPLEMENTED (no measurements on gaming hardware) |
| 63 | Security: Admin MFA | NOT IMPLEMENTED; the remaining items depend on the features above |
| 64 | Encrypted backups and restore test | PARTIAL: backup and restore scripts with checksums exist. Encryption at rest and a documented RPO/RTO are missing. |
| 65 | Cloud deployment artefacts (Docker, CI/CD, proxy, monitoring) | NOT IMPLEMENTED |
| 70–72 | Screenshots, physical and cloud acceptance | PENDING (hardware, administrator approval, cloud account) |

## 3. Completed in this pass: reservation conflict protection (requirements 40, 41)

**Confirmed defects before this pass:**
- Booking creation was check-then-insert in application code, so two concurrent requests could both pass.
- Bookings were compared only with bookings, never with running sessions.
- Session start, extension and resume never looked at bookings.
- PENDING bookings blocked the station forever.
- Nothing in the database prevented overlaps.

**Changes:**
- **Migration `20261213120000_BookingOccupancyProtection`:**
  - `hold_expires_at_utc`;
  - `ck_station_bookings_end_after_start`;
  - `EXCLUDE USING gist (device_id WITH =, tstzrange(start,end,'[)') WITH &&) WHERE status='CONFIRMED'` (btree_gist).
  It refuses to run (changing nothing) if existing data already violates a rule.
- **`Backend/Services/StationOccupancy.cs`:**
  - `StationOccupancyRules` (pure);
  - `StationOccupancyGuard`: one advisory lock per station shared by booking create/confirm, session start, extension and resume. The preparation buffer comes from settings, and PENDING holds are bounded.
- **`Repositories.cs`:** session start, extension save and resume save check under the lock before writing. A rejected extension writes nothing and charges nothing.
- **`BookingsGamesTournamentsServices.cs`:**
  - create and confirm under the lock;
  - a booking can't shorten a paid session or start in the past;
  - confirming an expired hold re-checks availability.
- **`SessionsController`:** `GET /api/sessions/{id}/extension-limits`, giving the latest permitted end, the maximum minutes and a reason, but never who booked.
- **Booking customer's own session:** a booking never blocks a session of the customer who made it (their reserved slot), which is also how a booking is converted into a session.

**Tests:**
- `StationOccupancyRulesTests` (6, including the specification's 16:00 / 16:30 / 5-minute example).
- `BookingOccupancyPostgreSqlTests` (8, real PostgreSQL):
  - the database refuses overlapping confirmed bookings even when the application is bypassed;
  - extension 15 minutes is allowed, exactly to the boundary is allowed, 30 minutes is rejected with no invoice, event or amount change;
  - session start in conflict is rejected while the booking customer may start;
  - a booking can't shorten a paid session, and the buffer is enforced;
  - expired versus legacy holds, and a late payment after hold expiry;
  - 8 concurrent bookings, exactly one wins;
  - booking versus extension race (5 rounds), never an overlap.

**Final results:**
- Backend 376/376.
- Integration 199 passed + 25 M03 = 224/224, including `EfModel_MatchesMigratedSchema` and `Migrations_AllApplied_InOrder`.

**Added later in the same pass:**
- Admin extend dialog uses `extension-limits`.
- Staff station transfer checks the target's bookings.
- Customer extension requests beyond the limit are refused at once (`AgentHub` returns the reason).
- 2 more PostgreSQL tests (transfer, customer request).

Final results: integration 201 + 25 M03 (226/226); backend 376; security 29; client 477; frontend 511 (44 files), ESLint and tsc clean, npm audit 0; PowerShell 25/25 (`ReleaseMigrationList` now derives the expected migration count instead of hard-coding it).

**Open in this area:**
- WPF restriction popup (42).
- Booking check-in, no-show, deposits and rescheduling (39).
- Booking settings page (44).

**Production note:** applying the migration needs a role that may `CREATE EXTENSION btree_gist` (the database owner; it is a trusted extension).

## 4. External dependencies and approvals (cannot be completed in source alone)

- **SMS/WhatsApp provider account** (OTP, invoices).
- **Payment gateway account and sandbox keys** (for example Razorpay), plus a webhook URL.
- **Cloud provider, domain, managed PostgreSQL and object storage.** Nothing has been purchased or provisioned.
- **Code-signing certificate** (signed releases and Agent updates).
- **Administrator approval on PC1:** network profile, firewall rule, broad-rule clean-up, hostname fix.
- **PC2 or a disposable Windows machine:** graphical Setup, kiosk, certificate lifecycle, physical acceptance.
- **Licensed fonts and artwork** for the Gamer PC design (SIL OFL fonts are acceptable; artwork must be original or licensed).

## 4b. Milestone 1 (customer authentication and enrollment), completed 13 Dec 2026

- **Migration `20261213140010_CustomerPortalAndDeviceEnrollment`:** customer_accounts, customer_otp_challenges, customer_portal_sessions, device_enrollment_codes (EF-generated, additive; snapshot regenerated).
- **Backend:** `CustomerAuthService`, `DeviceEnrollmentService`, `SmsProviders`, `CustomerPortalController` (`api/customer-portal/*`, Device role only), `DeviceEnrollmentCodesController`, registration with `EnrollmentCode`, `GCMS_SMS_*` settings (API key never in a Production .env).
- **Agent:** `CustomerPortalRelay` (allowlisted operations; the session token stays in Agent memory; sign-out when the gaming session ends); IPC `CUSTOMER_REQUEST` / `CUSTOMER_RESULT` (transient).
- **Lock Screen:** `Styles/ElectricArena.xaml`, `CustomerAccountPanel` and `CustomerAccountViewModel` (sign in, register, OTP, resend, recovery, sign out), `CustomerPortalIpc`. Rendered screenshots of the real control are in `Documentation/Project/Screenshots/rc6-customer-account/`.
- **Admin:** Device approval > Enrollment codes, in the existing theme.
- **Setup:** enrollment code field.
- **Defects found by the new tests and fixed:** a stale tracked session after logout, and a stale attempt counter. Set-based updates bypass the change tracker, so reads are now no-tracking.
- **Tests:** customer/enrollment PostgreSQL 9, backend rules 19, relay 5, view model and IPC 6, Admin 1.

## 4c. Milestone 3b/4 (rc8), completed 14 Dec 2026

**P0: a paid self-service session must be confirmed unlocked, or refunded once and cancelled.**
- Migration `20261213181133_SessionActivationRecovery`: `session_activations` (one per session; PENDING_UNLOCK, ACTIVE, REFUNDED, REVIEW, SUPERSEDED; FKs to the session, customer, device, invoice and unlock command).
- Before charging, the start is refused if the PC's Agent is not connected (nothing charged).
- After the wallet debit a `PENDING_UNLOCK` row is written with a 90 s deadline; the Lock Screen shows "Unlocking your PC..." and polls `POST sessions/activation` (device-scoped, no personal data, because a failed activation signs the customer out).
- `SessionActivationReconciler` (hosted, every 5 s, resumes after a restart, one pass at a time through a PostgreSQL advisory lock):
  - UNLOCK command SUCCEEDED (the Agent acknowledges only after observing the overlay) → ACTIVE;
  - FAILED / EXPIRED / CANCELLED / UNKNOWN, or no acknowledgement by the deadline → wallet refund with the fixed key `activation-refund:{session}` (replays never refund twice) → session cancelled (a durable LOCK is queued, so a late unlock is re-locked) → a still-pending UNLOCK is cancelled → REFUNDED, audit `SESSION_ACTIVATION_FAILED_REFUNDED`, staff notification;
  - refund committed before a crash → recorded as REFUNDED on restart, not refunded again;
  - staff ended the session first → SUPERSEDED (no automatic money movement);
  - refund keeps failing for 10 min after the deadline → REVIEW: the session is ended (station locked) and staff are notified to settle manually.
- A retry of the same purchase returns the same session and its activation state; nothing is charged or started again.

**Self-service extensions and the reservation restriction popup.**
- Migration `20261213190238_CustomerSelfServiceExtensions`: `customer_extension_orders` (unique request key → extension request). It is a separate table so that loading a session never depends on it (the legacy-schema station test showed why).
- `GET api/customer-portal/extension-options`: 15/30/60/120 min plus the longest possible length when a reservation limits it; prices from the session's extension pricing; latest end including the preparation buffer; free stations of the branch by name only.
- `POST api/customer-portal/sessions/extend`: per-customer advisory lock; the request and its key commit together; approval goes through the existing extension path (reservation re-checked under the station lock, extension invoice, timer push) as the self-service actor; then the invoice is debited with the same key. A retry or a concurrent duplicate never extends twice; a refused extension charges nothing and leaves no pending request for staff. If the wallet debit fails after the time was added, staff are notified (`SELF_SERVICE_EXTENSION_UNPAID`) and the customer is told to pay at the counter; retrying the same choice completes the payment only.
- Lock Screen: the "+30m" button opens `ExtendSessionWindow`; a customer who is not signed in is offered the counter request as before.

**Investigation: `ObservedLockAgentTests.CompanionDisconnect_ResetsObservationToUnknown_AndRecoversOnReconnect`.**
- Product behaviour checked: the IPC server accepts one companion at a time and clears the previous connection's observation before it accepts the next, so a late disconnect cannot overwrite a new companion's report; replayed state messages carry no observation, so they cannot replace LOCKED with UNKNOWN; until the companion reports, the server says UNKNOWN (fail-safe).
- Cause: the test slept a fixed 250 ms after the disconnect and 150 ms after the reconnect. The single failure took 648 ms, which matches reaching the last assertion: under full-suite load the server had not yet finished replaying state and read the new LOCKED report within 150 ms.
- Fix: wait for the condition (up to 10 s); the assertions are unchanged.
- Not reproduced with the old timing in 5 full Client suites and 18 targeted runs (CPU load and a capped thread pool), so the cause is established by analysis, not by a reproduction. With the fix: 5 of 5 full Client suites passed.

**Defect found by the M03 schema tests and fixed:** `session_activations.amount` was mapped with a raw column type instead of `HasPrecision(10, 2)` (same database type; money columns must declare precision).

**Tests added:** PostgreSQL 11 (activation: offline refused, confirmed, failed with a late success, lost acknowledgement, concurrent reconcilers, restart, staff superseded, review; extensions: paid once with concurrent duplicates, reservation limit with longest option and alternatives, no running session); Client 8 (activation polling 2, relay 1, extension view model 5) plus relay assertions.

## 4d. Phase A and B (14 Dec 2026, after rc8)

- **Full-screen Electric Arena Lock Screen:** arena backdrop (drawn grid with lime and cyan glows), top bar with clock and connection badges, hero status, welcome card with the three steps, sign-in / packages panel, approved cover art on the lock screen, remaining-time well only while a session exists. All named elements and handlers kept (UI observation tests unchanged and passing).
- **Player Hub:** see requirement 36. **Bill:** `CustomerSessionService.GetBillAsync` + relay `bill`; PostgreSQL test `Bill_ListsGamingTimeAndExtraTime_WithWhatIsPaid`.
- **Timer and warnings:** see requirements 33–35.
- **Screenshots** (rendered from the real WPF windows with sample data; original placeholder cover art): `Documentation/Project/Screenshots/rc9-player-experience/`.
- **Tests added:** Backend 12 (timer settings rules and service), PostgreSQL 1 (bill), Client 14 (warning scheduler 4, placement 5, shortcuts 3, timer sync 2) + bill view model 2, Admin 3.

**Defect found and fixed (present in rc1 to rc8):** the Lock Screen refuses IPC lines over 16 KB, but the Agent sent the approved game catalogue (cover art up to 1.4 MB per game) as one line. Any cover above roughly 12 KB dropped the pipe; the Agent then re-locked the PC and the replayed catalogue dropped it again. Large Agent-to-Lock Screen messages are now sent as `IPC_CHUNK` frames (`IpcChunking`, `IpcChunkAssembler`); the Lock Screen-to-Agent limit is unchanged; an unchanged catalogue is no longer resent every five minutes. Reproduced by test before the fix (`LargeIpcMessageTests`, 3). **Workaround for rc8 and earlier: do not add cover art to games.**

## 4e. Phase C: food ordering (14 Dec 2026)

- **Migration `20261214051748_FoodOrderingAndPhotos`:** `food_product_images`, `food_orders` (additive). `pos_products.stock_quantity` is now a concurrency token (no schema change).
- **New dependency:** SkiaSharp 4.159.0 (MIT), with the Linux native assets for later cloud hosting.
- **Tests added:** PostgreSQL 4 (paid once under concurrent retries and on the bill; refusals change nothing; kitchen steps and single refund; stock race never oversells), image processor 9, food view model 5, Admin kitchen and framing 4.
- **Screenshot:** `Documentation/Project/Screenshots/rc9-player-experience/hub-food-menu.png` (placeholder food art).
- **Test stability:** `EnvironmentStartupTests` failed intermittently deleting its temp folder while the killed API still held the log file; the delete now retries (assertions unchanged). `signalrKeepAlive.test.ts` failed once in a full run at 6.7 s against the 5 s default timeout (message not captured; passed on rerun, test unchanged).

## 4f. Defect fixes for rc11 (14 Dec 2026)

RC10 was never built. Full account: `GCMS_SESSION_PAYMENT_SIGNIN_FIXES.md`.

- **Money:** an interrupted or failed wallet payment could leave an unpaid session; a charge could be left without refund protection; an extension could add time without charging. All FIXED; AUTOMATED TEST PASSED.
- **Request limits:** gaming PCs have their own per-station limit (600/min). FIXED.
- **Customer sign-in:** lockout, code attempts, resend wait and hourly code limits held against simultaneous requests; recovery no longer reveals usernames or burns the code on a typing slip. FIXED.
- **Dates:** input without a zone is read as UTC (`UtcDateInput.cs`). Date filters on bookings and expenses no longer fail. FIXED.
- **Endpoint coverage:** `ApiEndpointSweepTests` calls all 212 endpoints and fails on any server error.
- **Compiler warnings:** removed.
- **Packaging:** this PC's `appsettings.LanTls.json` was published into every package from RC2, and a server installed with `Install-Server.ps1` then refused to start. FIXED (publish exclusion and release check). Found by running the packaged server; do that for every release.
- **Open:** `ConcurrentCashPayments_HttpApi_DistinctAndReplayedKeys` failed once in one full run (20 of 20 requests, `InvalidOperationException`); not reproduced since; cause unknown. The test now prints server exceptions if it recurs.
- **Final results:** build with no errors or warnings; Backend 417, Security 29, Integration 274, Client 522, Frontend 519, PowerShell 25/25.

## 4g. Client Setup blocker, rc12 (14 Dec 2026)

- **"… is a link or junction" on a new maintenance folder** (rc11 and earlier): a `DirectoryInfo` that had checked the path before it existed still reported every attribute bit after the ACL-aware `Create`. Attributes are now read from disk. Reproduced with the packaged rc11 Agent. FIXED; AUTOMATED TEST PASSED (`MaintenanceStorageDirectoryTests`).
- **Also fixed:** repair no longer creates the outbox inside a linked `maintenance` folder; the folder walk never enters links; setup completion has one mandatory health gate; failures show in red; the setup log names the real version.
- **Not run here:** three tests of the unmodified ACL rules need an elevated prompt, and the symbolic-link test needs that or developer mode.
- **Pending:** repair of the second PC with the rc12 Client Setup.

## 4h. Core stability and remote commands, rc13 (15 Dec 2026)

- **Seven remote commands failed with a server error** (Player message, Launch game, Enter and Exit maintenance, Refresh configuration, Close approved app, Update client): the database check constraint listed only the original types. FIXED, migration `20261215090000_RemoteCommandTypes`; AUTOMATED TEST PASSED on PostgreSQL (`RemoteCommandStorageTests`). **Applied to `gamingcafe_gcms` on 15 December 2026 with the owner's approval:** backup `C:\GCMS-DbWork\backups\gamingcafe_gcms_20261214T202542Z.dump`, rehearsed on a restored copy first; 30 updates; row counts unchanged (12,726).
- The server refused the Agent's "received" notice for those commands and logged a false denied security event. FIXED.
- Agent command history grew without limit and slowed every command (3.4 s at 20,000 entries). FIXED.
- Also fixed: restart proof, command conflicts, maintenance rules, Lock Screen launch, focus, layout and message handling, reconnect delay, Agent keep-alive, dashboard extension and lock information. See `Documentation/Project/ReleaseNotes/1.0.2-rc13.md`.
- **Not done:** physical two-PC verification; code signing; Update client (needs a signing certificate); "Request staff" sends nothing; remote maintenance is not restored after an Agent restart and the dashboard can show Maintenance after the PC relocks; a long command delays the next one on the same PC.

## 4i. PC-04 live check, maintenance fix and secure client update, rc14 (15 Dec 2026)
- PC-04 runs RC12; its Maintenance record had no end time and seven "successful" Enter commands in 11 minutes; its Update client failed with HTTP 404 on a hand-typed address. See `Documentation/GCMS_MAINTENANCE_MODE_FIX_REPORT.md`.
- FIXED in code and automated tests: Lock Screen confirmation, maintenance lease (1 min to 4 h, default 30 min), duplicate Enter refused, dashboard button disabled; server package hosting and owner-only upload; dashboard release list instead of typed URL and hash; Agent update pipeline with after-restart verification (version, service, Lock Screen); unattended Setup upgrade; signer pinning from a trusted signed Setup; update progress channel. See `Documentation/GCMS_CLIENT_UPDATE_TEST_REPORT.md`.
- Automated: server 484, security 29, PostgreSQL integration 275, Client 602 (+4 skipped), dashboard 529, PowerShell script tests 25 files. Latency on a simulated PC: `Documentation/GCMS_REMOTE_COMMAND_LATENCY_REPORT.md`.
- Release 1.0.2-rc14 built, **unsigned**. Nothing committed or pushed.
- **NOT done / needs you:** a code-signing certificate (none exists, remote update is impossible without it); install the new Setup on PC-04 by hand once; restart the server; press Exit maintenance for PC-04; every physical test on PC-04 is **awaiting physical confirmation** (`Documentation/GCMS_PC04_LIVE_TEST_REPORT.docx`, `GCMS_CLIENT_ADMIN_REGRESSION_STATUS.xlsx`). The dashboard does not yet draw update stage names in "Commands in progress" (they are recorded and pushed). A Setup started by the Agent service has not been seen to survive the service stopping on a real PC.

## 5. Next planned order (dependencies first)

**Milestone 3 (wallet-paid sessions from the gaming PC): done 13 Dec 2026 (rc7).**
- `GET api/customer-portal/offers`, `POST api/customer-portal/sessions/start`, `CustomerSessionService`, `StationOccupancyGuard.GetMaxNewSessionMinutesAsync`.
- WALLET is accepted only for the self-service actor (the existing rule "a staff start cannot be labelled WALLET" is preserved and its test unchanged).
- Agent relay `offers` / `start_session`; Lock Screen package cards (`Screenshots/rc7-packages`).
- Tests: PostgreSQL 3 (charged once and replay, insufficient balance and reservation, payment failure → cancel and no charge); view model 2; relay assertions.
- `ObservedLockAgentTests.CompanionDisconnect...`: investigated in rc8, see section 4c.

**Milestone 3b/4 (failed-unlock recovery, self-service extensions, restriction popup): done 14 Dec 2026 (rc8).** See section 4c.

**NEXT TASK (resume here):** Phase D, combined gaming + food final invoice and PDF, SMS/WhatsApp provider interfaces (test provider only until an account exists), secure invoice links, delivery retry and tracking.

Then food and kitchen, unified billing and notifications, online wallet recharge (provider needed), memberships, cloud.

1. Admin extend dialog and floor using `extension-limits`; transfer target booking check; booking settings page.
2. Customer identity: customer credentials, password hashing, OTP abstraction with a test provider that is disabled in production, registration and login APIs, rate limits.
3. Device enrollment codes.
4. WPF esports design system, then Lock Screen login and registration.
5. Wallet on the gaming PC, packages, automatic session start with compensation.
6. Food photos, menu sync, gaming PC orders, kitchen, inventory.
7. Unified billing and notification providers.
8. Memberships (reuse the compiled-out experimental model after review), staff roles, analytics.
9. Cloud artefacts.

Each step gets migrations, tests and a new versioned internal candidate.
