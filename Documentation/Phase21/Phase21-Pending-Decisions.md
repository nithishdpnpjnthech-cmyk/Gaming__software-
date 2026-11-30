# GCMS PHASE 21 — PENDING DECISIONS & ARCHITECTURAL TRADE-OFFS

**Project:** Gaming Cafe Management System (GCMS)  
**Workspace:** `C:\Users\Roope\OneDrive\Desktop\Gaming_cafe`  
**Reference Document:** Gaming Cafe Management System Revised Full-Scope Master Document v1.1  
**Audit Date:** November 30, 2026  
**Audience:** Project Lead (Eugene), Database Architect (Karthik), Customer Stakeholders  

---

## 1. Overview

While the technical foundation of Phase 21 is implemented, secure, and passing 100% of automated tests, several business and operational policies cannot be decided by engineering alone. Under Section 18.3 and Section 27.1 of the Master Document, these items are explicitly flagged as **DECISION REQUIRED** and require project-lead and customer sign-off before production release.

---

## 2. Inventory of Pending Decisions

### Decision 1: Goods and Services Tax (GST) Configuration
* **Context:** The Master Document (Section 23.2) mandates configurable taxes. Currently, the pricing engine applies an 18.00% Indian GST calculation (`pkgTotal * 0.18m / 1.18m` tax-inclusive).
* **Options:**
  * **Option A (Current):** 18% GST tax-inclusive pricing (advertised price includes tax).
  * **Option B:** Tax-exclusive pricing (GST added on top of base rate at checkout).
  * **Option C:** Dynamic tax rate configured in `system_settings` table (e.g., configurable tax % or tax exemption for small operators).
* **Recommendation:** Move GST percentage from hardcoded constant to `system_settings` key `billing.tax.gst_percentage` (default `18.00`), with a boolean flag `billing.tax.is_inclusive` (default `true`).

---

### Decision 2: Peak Hours Window and Weekend Schedule
* **Context:** The pricing engine currently defines peak hours as 18:00 to 23:00 IST Monday through Friday, and weekend rates all day Saturday and Sunday.
* **Options:**
  * **Option A (Current):** Weekdays 18:00–23:00 IST peak rate; full Saturday/Sunday weekend rate.
  * **Option B:** Café-specific custom peak windows (e.g., 17:00–22:00, or Friday evening included in weekend).
  * **Option C:** Tier-based peak hours defined strictly per `session_rates` row in the database.
* **Recommendation:** Option C is already supported in the database schema (`session_rates.peak_start_hour` and `peak_end_hour`). Customer must review and approve the seeded defaults (Standard: ₹60/hr base, ₹80/hr weekend, ₹90/hr peak).

---

### Decision 3: Customer Management vs. Walk-In Guest Mode
* **Context:** Master Document Section 23.1 permits "approved guest mode". In the current Phase 21 schema, customer name and phone are stored inline in `gaming_sessions`.
* **Options:**
  * **Option A:** Retain inline customer details (fastest for walk-in café operations without account signup friction).
  * **Option B:** Introduce a normalized `customers` table with unique phone number indexing, where `gaming_sessions.customer_id` is nullable (allowing both registered member tracking and walk-in guest mode).
* **Recommendation:** Option B. Adopt the proposed `customers` table from the Phase 21 Schema Reconciliation report. Walk-in guests will leave `customer_id` NULL and populate `guest_customer_name`, while regular players can be selected from a customer dropdown.

---

### Decision 4: Financial Ledger Structure (Invoices + Payments vs Unified Transactions)
* **Context:** Master Document Section 23.2 & 24 specifies separate `invoices` and `payments` tables. Phase 21 currently stores billing summary fields directly on `gaming_sessions` and records all money movements in an immutable `session_transactions` ledger.
* **Options:**
  * **Option A (Current):** Retain `gaming_sessions` billing fields + `session_transactions` ledger. All transactions carry idempotency keys, sign conventions, and database-level immutability triggers.
  * **Option B:** Migrate to normalized `session_invoices` (subtotal, tax, discounts, invoice number) and `session_payments` (amount, method, reference, idempotency key).
* **Recommendation:** If formal fiscal GST invoicing with sequential invoice numbers (e.g. `INV-2026-0001`) is legally required by the café accountant, Option B should be approved. If internal ledger auditing suffices, Option A is already implemented, tested, and performing robustly.

---

### Decision 5: Kiosk Session Expiry vs. Active Fullscreen Games
* **Context:** When a paid session reaches 0 seconds remaining while a player is in the middle of a fullscreen competitive game (e.g. PUBG, Valorant, CS2), immediate aggressive locking can disrupt gameplay if the player intended to extend.
* **Options:**
  * **Option A (Aggressive):** Immediate fullscreen topmost kiosk lock window grabbing focus and minimizing game.
  * **Option B (Graceful Overlay):** Audio alert + non-intrusive warning banners at 15m and 5m remaining, followed by a 60-second grace countdown dialog ("Session Expired — Extend or Station will Lock") before hard lock.
  * **Option C:** Audio/visual prompt offering quick 15-minute extension on screen.
* **Recommendation:** Option B. It provides a professional customer experience without triggering anti-cheat false positives or causing game process crashes.

---

### Decision 6: Kiosk Behavior on Sustained Network Disconnection
* **Context:** If the café LAN router fails or the backend server reboots, the Client Agent loses communication.
* **Options:**
  * **Option A (Fail-Closed):** Immediately lock all gaming PCs until connection is re-established.
  * **Option B (Fail-Open / Local Grace):** Allow active paid sessions to continue running until their local `planned_end_time` expires. Disallow new session creation until connectivity is restored.
* **Recommendation:** Option B (Fail-Open Grace Period). Locking active paying customers due to a momentary server blip results in immediate customer dissatisfaction and operational chaos.

---

### Decision 7: Master Emergency Break-Glass PIN & Local Override
* **Context:** Master Document Section 21.4 mandates an offline emergency break-glass procedure so staff can manually unlock a station if the backend server is completely down.
* **Options:**
  * **Option A (Fixed PIN):** Master emergency PIN (e.g., `Ctrl + Alt + F12` followed by a secure 6-digit PIN) verified against a salted SHA-256 hash stored in DPAPI.
  * **Option B (Daily Rolling PIN):** Daily TOTP or hash generated on Admin PC for emergency recovery.
* **Recommendation:** Option A for simplicity during Phase 21, with an administrative audit log recorded locally and synchronized to the backend upon reconnection.

---

## 3. Action Items for Project Lead Approval

| Item # | Decision Topic | Recommended Choice | Approval Status |
| :---: | :--- | :--- | :---: |
| 1 | GST Tax Model | Configurable tax in `system_settings` (default 18% inclusive) | PENDING REVIEW |
| 2 | Peak & Weekend Schedule | Approved default rates (₹60/hr base, ₹80 weekend, ₹90 peak) | PENDING REVIEW |
| 3 | Customer Model | Normalized `customers` table with nullable guest mode | PENDING REVIEW |
| 4 | Ledger Model | Confirm whether explicit `invoices` table is legally required | PENDING REVIEW |
| 5 | Fullscreen Expiry | Graceful 60s countdown dialog before hard kiosk lock | PENDING REVIEW |
| 6 | Network Outage Kiosk Policy | Local grace period for paid time; lock only upon expiration | PENDING REVIEW |
| 7 | Emergency Break-Glass | Salted DPAPI PIN override (`Ctrl + Alt + F12`) | PENDING REVIEW |
