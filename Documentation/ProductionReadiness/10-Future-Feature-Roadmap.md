# 10 — Future Feature Roadmap & Evaluation

**Audit Date**: 2026-11-30  
**Scope**: Evaluation of 15 candidate post-MVP features per Master Scope & Production Readiness requirements.

---

| # | Feature | Business Value | Technical Complexity | Dependencies | Security Impact | Priority | Release Placement |
| :- | :--- | :--- | :--- | :--- | :--- | :---: | :--- |
| 1 | **Automated Backups** | **Critical** — Prevents catastrophic loss of financial & customer records | Low | `pg_dump`, Windows Task Scheduler / worker, off-box/cloud target | High — Backups contain PII & financial ledgers; must be encrypted at rest | **P0** | **Current Release (Pre-Prod Requirement)** |
| 2 | **Customer Membership & Loyalty** | **High** — Drives repeat footfall, tiered pricing, retention | Medium | `CustomersController`, Frontend Customer UI, points ledger | Medium — PII protection, prevent points manipulation | **P1** | Future Phase (v1.2) |
| 3 | **Wallet & Prepaid Balance** | **High** — Fast checkout, upfront cashflow, auto-deduction | High | Atomic ledger (`wallet_transactions`), idempotency, concurrency locks | **High** — Direct stored-value financial target; requires strict audit & immutability | **P1** | Future Phase (v1.2) |
| 4 | **Advanced Reporting (GST / Daily Close / Utilization)** | **High** — Essential for cafe owners, cash drawer reconciliation, tax filing | Low–Medium | Working `session_invoices` & `session_payments`, export (CSV/PDF) | Low–Medium — Admin-only RBAC (`reports:read`) | **P1** | **v1.1 / Immediate Post-Pilot** |
| 5 | **PC Hardware Monitoring (Real CPU/GPU Temp/Usage)** | **Medium–High** — Prevents GPU/CPU thermal throttling & hardware failure | Medium | LibreHardwareMonitor / NVML / WMI in `ClientAgent` (verify anti-cheat safety!) | Medium — Avoid kernel ring-0 drivers (WinRing0 triggers Vanguard/EAC!) | **P1** | Future Phase (v1.2) |
| 6 | **Remote Agent Updates** | **High** — Eliminates manual USB/RDP patching across 20–100 PCs | High | Signed update packages, staging ring, rollback mechanism | **Critical** — Unsigned auto-updater = RCE across entire cafe fleet; requires Authenticode/SHA-256 verification | **P1** | Future Phase (v1.2) |
| 7 | **Food & Beverage (F&B) Ordering** | **High** — Major secondary revenue stream (snacks/drinks at seat) | Medium | Order queue, kitchen/counter screen, combined session invoice | Low–Medium — Ties into invoice/payment ledger | **P2** | Future Phase (v1.3) |
| 8 | **Inventory Management** | **Medium** — Tracks F&B stock, COGS, shrinkage | Medium | F&B Ordering module | Low — Staff/Admin RBAC | **P2** | Future Phase (v1.3) |
| 9 | **Game Catalog & Launcher Management** | **Medium–High** — Uniform Steam/Epic/Riot launcher & per-PC game availability | Medium | Agent process launcher, Steam/Epic library scan | Medium — Restrict launchable paths to prevent arbitrary executable launch | **P2** | Future Phase (v1.3) |
| 10 | **Reservations / Seat Booking** | **Medium** — Reduces peak-hour waitlists and pre-allocates VIP rigs | Medium | Customer profiles, calendar/slot locking, grace window | Low — Rate-limit public booking APIs | **P2** | Future Phase (v1.3) |
| 11 | **Advanced Analytics Dashboard** | **Medium** — Peak-hour heatmaps, cohort LTV, game popularity | Medium | Reporting & Game Catalog data | Low | **P3** | Future Phase (v1.4) |
| 12 | **Tournament Management** | **Medium** — Community events, brackets, prize pools | Medium–High | Customer profiles, Reservations | Low | **P3** | Future Phase (v2.0) |
| 13 | **Centralized Monitoring (Prometheus/Grafana/Alerts)** | **Medium** — Proactive alerting for multi-PC or multi-cafe ops | Low–Medium | OpenTelemetry / Health checks / Serilog sink | Low — Secure metrics endpoints on LAN | **P2** | Future Phase (v1.2) |
| 14 | **Multi-Branch Management** | **High (for chains)** / Low (single cafe) | High | Cloud relay/VPN, tenant isolation (`branch_id`), centralized auth | High — Cross-tenant data isolation | **P3** | Future Phase (v2.0) |
| 15 | **Customer Mobile Application** | **Medium** — QR login, mobile wallet top-up, remote booking | High | Public HTTPS API gateway, OAuth/OTP, Push notifications | **High** — Exposes backend beyond LAN to public internet | **P3** | Future Phase (v2.0) |
