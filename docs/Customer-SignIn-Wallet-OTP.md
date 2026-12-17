# Customer Sign-in, Registration, OTP and Wallet

How a customer registers, signs in, pays from the wallet and starts a session on a gaming PC, and what the cafe staff must set up for it to work.
Written from the code on branch `Dev-jag` (rc14). Source files are listed in section 12.

---

## 1. Overview

Two kinds of people use the system:

| Who | Where | How they sign in |
|---|---|---|
| **Staff / Admin** | Admin Dashboard (`http://localhost:5173`) | Username + password, role based (`SUPER_ADMIN`, `ADMIN`, ...). |
| **Customer / Player** | Lock Screen on the gaming PC | Username or mobile number + password, then a 6-digit SMS code (OTP). |

A customer account is linked to a **customer record** (name, mobile) and to a **wallet** (prepaid balance in INR).
The gaming PC (Agent + Lock Screen) talks to the server on behalf of the customer; every customer call is tied to the PC's **device identity**, so a customer session cannot be used from another PC.

---

## 2. End-to-end flow (what the customer sees)

```
Lock Screen (PC locked)
  |
  |- New customer:  Create an account -> Send verification code -> enter OTP -> account created, signed in
  |- Returning:     username/mobile + password -> Sign in -> enter OTP -> signed in
  |
  v
"You are signed in. Choose a package"      (1h / 2h / 3h / 5h with price)
  |   (START is disabled with "Your wallet balance is too low" until the wallet has enough money)
  v
START  -> wallet is debited -> session is created in PENDING_UNLOCK
  |
  v
Server sends UNLOCK to the PC's Agent  -> Agent unlocks the Lock Screen and acknowledges
  |
  |- confirmed within 90 s  -> session ACTIVE, timer runs, Player Hub opens
  |- NOT confirmed in 90 s  -> wallet refunded, session CANCELLED, PC locked again
                               ("Your PC could not be unlocked, so the session was cancelled and X was refunded")
  v
Session ends (timer / staff / sign out) -> invoice, PC locks
```

Food and extra time are also paid from the wallet while the session is active (section 8).

---

## 3. Registration

Customer taps **New here? Create an account** on the Lock Screen.

**Fields**

| Field | Rule |
|---|---|
| Full name | required |
| Mobile number | required. 10 digits are treated as the default country code (India `+91`); also accepts `+`, `00` prefixes. 8 to 15 digits in total, must not start with 0. Stored as E.164 (`+919790267360`). |
| Username | required. Lower-case. `^[a-z][a-z0-9._-]{2,31}$`: starts with a letter, 3 to 32 characters, letters/digits/`.`/`_`/`-`. |
| Email | optional, basic format check, max 100 characters. |
| Password | 8 to 128 characters, at least 1 letter and 1 digit, must differ from the username. Confirm password must match. |
| Terms | the "I accept the cafe's terms of use and privacy notice" box must be ticked. Version stored: `2026-12`. |

**Steps**

1. `POST /api/customer-portal/register`: validates the fields, creates an **OTP challenge** (purpose `REGISTER`), sends the SMS. The account is **not** created yet; the validated data (with the password already bcrypt-hashed) is held in the challenge.
2. Customer types the 6-digit code.
3. `POST /api/customer-portal/register/verify`: checks the code, creates the **customer + account + wallet**, marks the mobile as verified, records the accepted terms, and signs the customer in.

If the SMS cannot be sent, the Lock Screen shows **"The verification SMS could not be sent. Please ask at the counter."** (see section 9).

---

## 4. Sign-in

Sign-in is **two steps**: password, then OTP.

1. `POST /api/customer-portal/login` with username-or-mobile + password. If correct, an OTP challenge (purpose `LOGIN`) is created and an SMS is sent.
2. `POST /api/customer-portal/login/verify` with the code. On success the server creates a **portal session** and returns a session token.

**Session token**

- Random token, only its SHA-256 hash is stored.
- Valid for **8 hours** and bound to the PC (device id). It is revoked on sign out, when the gaming session ends, or when the PC session is cancelled.
- The Lock Screen sends it in a request header on every customer call.

**Security behaviour**

- The error for a wrong username and for a wrong password is the same ("Invalid username/mobile or password"), and the time taken is equalised, so accounts cannot be guessed.
- **5 failed password attempts** pause sign-in for **15 minutes**. The attempt is counted before the password is checked, so parallel guesses cannot beat the limit.
- Inactive customers cannot sign in ("This account is not active. Please ask at the counter.").
- Passwords are stored as bcrypt hashes. OTP codes are stored as keyed hashes, never in clear text.
- Customer endpoints have rate limits (`AuthPolicy` for passwords/codes, a looser `StationPortalPolicy` for the rest).

---

## 5. OTP rules

| Item | Value |
|---|---|
| Code | 6 digits, random |
| Lifetime | **5 minutes** |
| Wrong attempts per code | **5**, then the code is dead |
| Sends per challenge (resend) | **3** |
| Resend cooldown | **30 seconds** |
| New codes per mobile number | **5 per hour** |
| New codes per PC | **20 per hour** |
| Replay | A correct code is consumed atomically, so it works only once |
| SMS text | `Your GCMS verification code is 123456. It expires in 5 minutes. Never share this code.` |

Purposes: `REGISTER`, `LOGIN`, `RECOVERY` (forgot password).
A code is valid only for the PC (device) that asked for it.

Resend: `POST /api/customer-portal/otp/resend`.

---

## 6. Forgot password

1. Lock Screen: **Forgot password?** -> enter username or mobile.
2. `POST /api/customer-portal/recovery`: the answer is always the same, even for an unknown account (a decoy challenge is created and nothing is sent), so the screen never reveals whether an account exists.
3. Customer enters the OTP and the new password (same password rules as registration).
4. `POST /api/customer-portal/recovery/complete`: the password is changed and the customer signs in again with the new one.

---

## 7. Wallet

- One wallet per customer, currency **INR**, status `ACTIVE` (or frozen).
- A customer cannot top up their own wallet. Money is added by **staff at the counter** (cash).
- The wallet balance can never go negative. A package START needs `balance >= package price`.

**Staff top-up (dashboard)**

1. Dashboard -> **Customers** -> open the customer -> **Top up** (cash).
2. Amount must be positive, 2 decimals, at most 99,999,999.99. Each top-up has an **idempotency key**, so a double click or retry cannot add the money twice.
3. API: `POST /api/customers/{customerId}/wallet/top-ups` (roles `SUPER_ADMIN`, `ADMIN`). The wallet is created on the first top-up.

**Other wallet endpoints**

| Endpoint | Use |
|---|---|
| `GET /api/customers/{id}/wallet` | balance and status |
| `GET /api/customers/{id}/wallet/transactions` | statement (top-ups, debits, refunds) |
| `POST /api/billing/invoices/{id}/wallet-debits` | pay an invoice from the wallet |
| `POST /api/billing/invoices/{id}/wallet-refunds` | refund to the wallet (admin only) |

Every wallet movement stores before/after balance, who did it, the session and an idempotency key.

---

## 8. Starting a session and paying

1. The Lock Screen shows the **offers** (`GET /api/customer-portal/offers`) with the price including tax. Example from our test: 1 h = Rs 60 + 18% GST = **Rs 70.80**, 2 h = Rs 129.80, 3 h = Rs 177.00, 5 h = Rs 259.60.
2. A package whose price is above the balance shows **"Your wallet balance is too low. Recharge at the counter."** and START is disabled.
3. **START** -> `POST /api/customer-portal/sessions/start` (with an idempotency key). In one transaction the server prices the package, debits the wallet, creates the session and an **activation record** with status `PENDING_UNLOCK` and a deadline of **90 seconds**.
4. The server sends an **UNLOCK** command to the PC's Agent. The Agent unlocks the Lock Screen and acknowledges only after it sees the screen unlocked.
5. The **SessionActivationReconciler** (background job) decides:

| Result | What happens |
|---|---|
| UNLOCK succeeded | session `ACTIVE`, timer starts |
| UNLOCK failed / expired / unknown, or nothing within 90 s | wallet **refunded once**, session **CANCELLED**, PC locked, customer sees the refund message |
| Staff ended/cancelled the session meanwhile | no automatic money movement |
| Refund keeps failing for 10 minutes | session ended, staff notified to settle manually (status `REVIEW`) |

Because state is in the database, a server restart simply continues the reconciliation.

**During the session**

- **Extend time**: `POST /api/customer-portal/sessions/extend`, paid from the wallet. Offered lengths depend on any following reservation.
- **Food and drinks**: `POST /api/customer-portal/food-orders`, paid from the wallet. Needs an **active session** and the customer **signed in on that PC**. A walk-in session started by staff does not belong to a customer account, so the Food screen shows "Sign in before your session to order from your seat, or order at the counter."
- **Bill**: `GET /api/customer-portal/bill` shows gaming time, extra time and food.

**Staff-started (walk-in) sessions** use the Session Manager in the dashboard (pricing scheme, duration, discount, settlement mode). They do not need an OTP or a wallet.

---

## 9. SMS provider (important for OTP)

The server sends OTP SMS through a provider selected by `Sms:Provider`:

| Provider | Meaning |
|---|---|
| `None` (default) | **No SMS is sent.** Registration and login fail with "The verification SMS could not be sent." This is the default after a fresh install. |
| `Http` | A real SMS gateway over HTTPS. Needs `Sms:Http:Url` (https) and `Sms:Http:ApiKey` (a secret: user-secrets or the service environment, **never** `.env` in production). Optional sender id `Sms:Http:Sender`. The gateway receives `{to, from, message}` as JSON with a bearer key. |
| `Test` | **Development only.** The message is written to a text file instead of being sent. Refused outside the `Development` environment. |

**.env keys** (`Backend\.env`, read by `Configure-GCMS` / `GcmsSettings`)

```
GCMS_SMS_PROVIDER=None|Http|Test
GCMS_SMS_HTTP_URL=https://gateway.example/send      (Http only)
GCMS_SMS_SENDER=GCMSCF                               (Http only, optional)
GCMS_SMS_TEST_OUTBOX=C:\full\path\sms-outbox.txt     (Test only, absolute path)
```
The API key goes in user-secrets: `dotnet user-secrets set "Sms:Http:ApiKey" "<key>"` (Backend project), never in this file or in git.

**Our local test setup (Dec 2026)**: `GCMS_ENVIRONMENT=Development`, `GCMS_SMS_PROVIDER=Test`, outbox `C:\Users\DELL\Project\Gaming__software-\.local\sms-outbox.txt`. To read a code, open that file; the newest line is the latest OTP:

```
2026-12-16T07:32:07Z	+919790267360	Your GCMS verification code is 009256. It expires in 5 minutes. Never share this code.
```
Times are UTC. A backup of the old `.env` is `Backend\.env.bak-sms`.

**For production**: choose an SMS gateway with DLT registration (India), set `Http`, store the key as a secret, remove `Test`. If no provider is set, customers cannot register or sign in, only staff walk-in sessions work.

---

## 10. Staff checklist (before customers can use it)

1. **Server running** and the PC shows **Backend: Connected** on the Lock Screen; device approved in Device Approval.
2. **Billing settings** (Dashboard -> Settings -> tax section): tax percentage, tax method (`EXCLUSIVE` = added on top), **quote validity (minutes)**. Without quote validity the Session Manager shows "Price unavailable".
3. **Pricing**: at least one active hourly rate; packages for self-service (1 h / 2 h / 3 h / 5 h).
4. **SMS provider** configured (section 9).
5. **Customer** registered (Lock Screen) or created at the counter, then **wallet top-up** with cash.
6. For food ordering: product **categories and products** added under Food and beverage.

---

## 11. Troubleshooting

| What the customer / staff sees | Cause | Fix |
|---|---|---|
| "The verification SMS could not be sent. Please ask at the counter." | `Sms:Provider` is `None`, or the gateway rejected the message | Set a provider (section 9). Check the backend log for `OTP SMS was not accepted by provider ...`. |
| "Too many verification codes were requested for this number/PC" | 5 per hour per number, 20 per hour per PC | Wait an hour, or use a walk-in session. |
| "Invalid username/mobile or password" repeatedly | wrong credentials; after 5 failures sign-in is paused 15 minutes | Wait, or use Forgot password. |
| Code rejected | code older than 5 min, 5 wrong tries, or a newer code was requested | Tap resend (30 s cooldown) and use the newest code. |
| "Your wallet balance is too low. Recharge at the counter." | balance below the package price | Staff top-up. |
| "Your PC could not be unlocked, so the session was cancelled and X was refunded" | the UNLOCK command was not confirmed by the Agent within 90 s | Check the Agent log on the PC (`C:\ProgramData\GamingCafe\logs\agent-YYYYMMDD.log`, lines about unlock/companion) and that the Lock Screen companion is running. The money is already back in the wallet. |
| Price unavailable in Session Manager | quote validity or tax not set | Settings -> tax section (section 10). |
| Food screen: "Sign in before your session..." | session was started by staff, not by a signed-in customer | Customer signs in on the PC and starts the session from the Lock Screen. |

---

## 12. Source files

| Topic | File |
|---|---|
| Registration, login, OTP, recovery, limits | `Backend/Services/CustomerAuthService.cs` |
| Customer endpoints | `Backend/Controllers/CustomerPortalController.cs` |
| Self-service start, extend, bill, activation | `Backend/Services/CustomerSessionService.cs` |
| Unlock confirmation, refund, cancel | `Backend/Services/SessionActivationReconciler.cs` |
| Wallet and top-up | `Backend/Services/NotificationsAndWalletServices.cs`, `Backend/Controllers/WalletController.cs` |
| SMS providers | `Backend/Services/SmsProviders.cs`, `Backend/Hosting/GcmsSettings.cs` |
| Tax / quote validity UI | `Frontend/AdminDashboard/src/pages/SettingsPage.tsx` |
