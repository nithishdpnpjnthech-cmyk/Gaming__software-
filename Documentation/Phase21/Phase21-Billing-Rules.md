# GCMS Phase 21 — Comprehensive Billing Rules, Tax Calculation & Worked INR Examples

## 1. Core Billing Principles & Cafe Timezone

All financial operations in the Gaming Cafe Management System (GCMS) are governed by strict mathematical precision and clear commercial rules designed for retail gaming cafes.

### 1.1 Authoritative Timezone Definition
- **Database & SignalR Protocol**: All internal timestamps are stored and transmitted strictly in **Coordinated Universal Time (UTC)** via PostgreSQL `TIMESTAMPTZ` and .NET `DateTimeOffset.UtcNow`.
- **Operational Billing Clock**: All business rules (Day of week, Weekend classification, Peak Hours, Midnight transitions) are evaluated relative to the cafe's registered physical timezone:
  $$\text{Cafe Timezone} = \mathbf{Asia/Kolkata} \quad (\text{Indian Standard Time, IST} = \text{UTC} + 05:30)$$

### 1.2 Rate Profiles (`session_rates`)
A typical rate tier (e.g., `Standard Gaming`) is defined by:
- **Base Hourly Rate ($R_{\text{base}}$)**: ₹60.00 / hour (Monday through Friday, off-peak).
- **Weekend Hourly Rate ($R_{\text{weekend}}$)**: ₹80.00 / hour (Saturday 00:00:00 to Sunday 23:59:59 IST).
- **Peak Hourly Rate ($R_{\text{peak}}$)**: ₹90.00 / hour (Daily between 18:00:00 IST and 23:00:00 IST).
- **Priority Hierarchy**:
  $$\text{Effective Hourly Rate}(t) = \begin{cases} 
  R_{\text{peak}} & \text{if } \text{Hour}(t) \in [\text{PeakStart}, \text{PeakEnd}) \\
  R_{\text{weekend}} & \text{else if } \text{DayOfWeek}(t) \in \{\text{Saturday}, \text{Sunday}\} \\
  R_{\text{base}} & \text{otherwise (Weekday Off-Peak)}
  \end{cases}$$

---

## 2. Granular Billing Models

### 2.1 Per-Minute Prorated Billing vs. Block Billing
GCMS supports two operator-configurable billing modes:
1. **Per-Minute Prorated (Default)**:
   $$\text{Minute Rate}(t) = \frac{\text{Effective Hourly Rate}(t)}{60.0}$$
   Every minute of active gameplay is billed at the exact prevailing rate for that specific minute.
2. **Block Billing (Tiered Granularity)**:
   Sessions are billed in chunks of 15, 30, or 60 minutes. Any usage within a block rounds up to the block boundary (e.g., 68 minutes on a 30-minute block rounds to 90 minutes).
3. **Grace Period**:
   A 5-minute grace period is provided upon expiry before the station locks, allowing gamers to safely complete an online match or save game progress without being abruptly penalized.

---

## 3. Boundary Crossing Calculations

### 3.1 Sessions Crossing Peak-Hour Boundaries
When a customer plays across a tariff boundary (e.g., from off-peak 17:30 IST to peak 19:30 IST), the total fee is computed as a piecewise integral over each tariff segment.

#### Mathematical Formulation:
$$\text{Total Fee} = \int_{T_{\text{start}}}^{T_{\text{end}}} \text{Minute Rate}(t) \, dt = \sum_{i=1}^{k} \left( \text{Duration}_{i} \times \frac{R_i}{60} \right)$$

#### Worked INR Example 1: Peak Boundary Crossing
- **Session Window**: Friday 17:30 IST to 19:30 IST (120 minutes total).
- **Tariff Schedule**:
  - Off-Peak (Base): ₹60.00 / hr (₹1.00 / min) before 18:00 IST.
  - Peak: ₹90.00 / hr (₹1.50 / min) starting at 18:00 IST.
- **Segment Breakdown**:
  - **Segment 1** (17:30 to 18:00 IST = 30 mins):
    $$\text{Segment 1 Fee} = 30 \times \frac{₹60.00}{60} = 30 \times ₹1.00 = \mathbf{₹30.00}$$
  - **Segment 2** (18:00 to 19:30 IST = 90 mins):
    $$\text{Segment 2 Fee} = 90 \times \frac{₹90.00}{60} = 90 \times ₹1.50 = \mathbf{₹135.00}$$
- **Total Base Fee**:
  $$\text{Base Fee} = ₹30.00 + ₹135.00 = \mathbf{₹165.00}$$

---

### 3.2 Sessions Crossing Midnight into Weekend
When a session starts on Friday night and extends past midnight into Saturday, the rate automatically transitions from Weekday to Weekend pricing.

#### Worked INR Example 2: Midnight Weekend Crossing
- **Session Window**: Friday 23:00 IST to Saturday 02:00 IST (180 minutes total).
- **Tariff Schedule**:
  - Friday 23:00 to 24:00 (Weekday Off-Peak, assuming peak ended at 23:00): ₹60.00 / hr.
  - Saturday 00:00 to 02:00 (Weekend Standard): ₹80.00 / hr.
- **Segment Breakdown**:
  - **Segment 1** (Friday 23:00 to 24:00 = 60 mins):
    $$\text{Segment 1 Fee} = 60 \times \frac{₹60.00}{60} = \mathbf{₹60.00}$$
  - **Segment 2** (Saturday 00:00 to 02:00 = 120 mins):
    $$\text{Segment 2 Fee} = 120 \times \frac{₹80.00}{60} = 120 \times ₹1.3333 = \mathbf{₹160.00}$$
- **Total Base Fee**:
  $$\text{Base Fee} = ₹60.00 + ₹160.00 = \mathbf{₹220.00}$$

---

## 4. Package Billing & Extensions

### 4.1 Prepaid Package Rules
- A prepaid pass (e.g., `3 Hours Pro Pass` for ₹150.00) grants a fixed block of minutes (180 mins) regardless of whether gameplay falls inside or outside peak hours.
- Packages are immune to peak-hour surcharges during their allocated duration.
- Once a package expires, any extension is billed at the prevailing hourly rate.

#### Worked INR Example 3: Package Purchase with Subsequent Extension
- **Step 1: Initial Booking**:
  - Customer purchases `3 Hours Pro Pass` (180 mins) for ₹150.00 flat.
  - Initial Transaction: `+₹150.00` (`INITIAL_PAYMENT`).
  - Allocated Minutes = 180.
- **Step 2: Extension Request**:
  - At minute 170 (Saturday 19:00 IST, peak rush hour), customer requests a 60-minute extension.
  - Prevailing rate at 19:00 Saturday = Peak Rate = ₹90.00 / hr.
  - Calculated Extension Fee = $60 \times \frac{₹90.00}{60} = \mathbf{₹90.00}$.
- **Step 3: Settlement**:
  - Customer pays ₹90.00 via UPI.
  - Transaction Recorded: `+₹90.00` (`EXTENSION_PAYMENT`).
  - Updated Session Allocated Duration = $180 + 60 = \mathbf{240 \text{ minutes}}$.
  - Total Session Revenue = $₹150.00 + ₹90.00 = \mathbf{₹240.00}$.

---

## 5. Discounts, Taxes & Financial Ledgers

### 5.1 Promotional Discounts
Discounts can be applied as:
- **Flat Amount**: e.g., ₹20.00 introductory coupon.
- **Percentage**: e.g., 10% student discount.
- **Guard Rail**: $\text{Discount} \le \text{Base Amount}$ (monetary floor at ₹0.00).

### 5.2 Goods and Services Tax (GST) in India
Gaming cafes in India are categorized under IT & Recreational Services (GST @ 18%):
- **CGST**: 9.0%
- **SGST**: 9.0%
- **Pricing Mode**: Retail gaming cafes universally utilize **Tax-Inclusive Pricing** to avoid awkward coin denominations (e.g. ₹60.00 net price instead of ₹70.80).

#### Tax Extraction Formula (Tax-Inclusive):
$$\text{Base Fee (Net of Tax)} = \frac{\text{Gross Total}}{1 + \text{GST Rate}} = \frac{\text{Gross Total}}{1.18}$$
$$\text{CGST} = \text{SGST} = \frac{\text{Gross Total} - \text{Base Fee}}{2}$$

#### Worked INR Example 4: Tax-Inclusive Breakdown
For a ₹120.00 gross session payment:
$$\text{Net Service Revenue} = \frac{₹120.00}{1.18} = \mathbf{₹101.69}$$
$$\text{Total GST (18\%)} = ₹120.00 - ₹101.69 = \mathbf{₹18.31}$$
$$\text{CGST (9\%)} = \mathbf{₹9.15}, \quad \text{SGST (9\%)} = \mathbf{₹9.16} \quad (\text{₹0.01 balanced to total})$$

---

## 6. Early Termination & Refund Calculations

When a session is terminated early by the administrator (e.g., customer emergency or dispute), the system calculates an eligible refund based on unused time:

$$\text{Refund Amount} = \max\left(0, \text{Total Paid} - \text{Earned Playtime Fee} - \text{Minimum Fee}\right)$$

### 6.1 Refund Rules
1. **Minimum Session Fee**: ₹30.00 (protects cafe against rapid 5-minute seat turnover).
2. **Package Refund Policy**: Prepaid packages are non-refundable after 30 minutes of active play. If terminated within the first 15 minutes, customer is charged the standard single-hour base rate (₹60.00), and the remainder is refunded.
3. **Ledger Convention**: Refunds are recorded as a new transaction with a negative sign (`amount < 0.00`, `transaction_type = 'REFUND'`).

#### Worked INR Example 5: Early Termination & Prorated Refund
- **Initial Purchase**: 2 Hours (120 mins) Hourly Session at ₹60.00/hr = **₹120.00 paid upfront**.
- **Playtime Consumed**: Customer plays for 45 minutes and must leave for an emergency.
- **Earned Fee**:
  $$\text{Earned Fee} = 45 \text{ mins} \times \frac{₹60.00}{60} = \mathbf{₹45.00}$$
- **Refund Calculation**:
  $$\text{Refund Amount} = ₹120.00 - ₹45.00 = \mathbf{₹75.00}$$
- **Ledger Entries in `session_transactions`**:
  1. `TX-01` (`INITIAL_PAYMENT`): `+₹120.00` (Status: `PAID`, Method: `UPI`)
  2. `TX-02` (`REFUND`): `-₹75.00` (Status: `PAID`, Method: `CASH`, Ref: `Early departure at 45m`)
  - **Net Session Revenue**: $+₹120.00 - ₹75.00 = \mathbf{+₹45.00}$.

---

## 7. Decimal Precision & Rounding Rules

1. **Storage Precision**: All database monetary fields use `NUMERIC(10, 2)`.
2. **Intermediate Calculation**: Intermediate rate calculations use double-precision floating-point or `decimal` in C# with 4 fractional digits.
3. **Final Rounding**:
   - For Digital Payments (UPI / Card): Rounded to nearest 2 decimal places using **Banker's Rounding (MidpointRounding.ToEven)**.
   - For Cash Payments: Rounded to nearest whole integer (₹1.00) using **MidpointRounding.AwayFromZero** to eliminate fractional paisa.
