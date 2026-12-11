# GCMS Task 11 — API coordination

**PENDING EXTERNAL APPROVAL.** The inventory describes behavior implemented on `Dev-amr`. Manjunath is the Jira assignee for M05 and M06. Both issues are To Do with zero visible comments and links. Confirmation is blocked on a recorded response to the decisions below. [M05](https://keerthanpjntech.atlassian.net/browse/GCMS-1114) · [M06](https://keerthanpjntech.atlassian.net/browse/GCMS-1115)

Paths below are relative to `/api`. A, O and S mean ADMIN, SUPER_ADMIN and STAFF. JWT is required throughout. Missing or invalid authentication returns 401, and an authenticated caller outside the listed roles receives 403. JSON fields use camelCase. IDs are UUIDs, timestamps are ISO 8601, money is decimal, quantities and paging are integers, and status, reason, names and codes are strings. A question mark means optional or nullable. ASP.NET model binding failures return 400 validation details. Controller business errors generally return `{message}`. An omitted error code in the table means the controller has no corresponding explicit business-error branch.

| Module | Endpoint | HTTP method | Request | Response | Permission | Persistence | Contract status |
|---|---|---|---|---|---|---|---|
| Customer | /customers | GET | search? (≤100), offset=0, limit=25 (1–100), isActive?, sortBy? (≤32), sortDir? (≤8) | 200 Customer[], X-Total-Count; 400 invalid filters | O/A/S | Customer read | Verified |
| Customer | /customers | POST | name required (≤100), phone? (≤20), email? (≤100), isActive=true | 201 Customer; 400 validation, 409 conflict | O/A | Customer and audit | Verified |
| Customer | /customers/{id} | PUT | Same save payload | 200 Customer; 400, 404, 409 | O/A | Customer and audit | Verified |
| Customer | /customers/{id}/sessions | GET | offset=0, limit=25 (1–100) | 200 [{id,status,startedAt?,totalAmount}], X-Total-Count; 400, 404 | O/A/S | Session read | Existing integration coverage |
| Wallet | /customers/{customerId}/wallet | GET | — | 200 Wallet; 404 customer | O/A/S | Customer/wallet read | Verified |
| Wallet | /customers/{customerId}/wallet | POST | currency? defaults INR | 200 Wallet; 400, 404, 409 | O/A | Wallet provisioning | Implemented; separate browser proof pending |
| Wallet | /customers/{customerId}/wallet/transactions | GET | offset=0, limit=50, type? | 200 {totalCount,offset,limit,items: Transaction[]}; 400, 404 | O/A/S | Ledger read | Verified |
| Wallet | /customers/{customerId}/wallet/top-ups | POST | amount, idempotencyKey, reference?, reason? | 200 {wallet,transaction,idempotentReplay}; 400, 404, 409 | O/A | Atomic balance and cash-credit ledger | Verified |
| Wallet | /billing/invoices/{invoiceId}/wallet-debits | POST | amount, idempotencyKey, allowPartial=false, reference? | 200 Settlement; 400, 404, 409 | O/A/S | Atomic wallet, ledger, invoice and session payment | Verified for session billing |
| Wallet | /billing/invoices/{invoiceId}/wallet-refunds | POST | amount, idempotencyKey, reason, reference? | 200 Settlement; 400, 404, 409 | O/A | Atomic refund ledger and session settlement | Verified for session billing |
| Booking | /bookings | GET | status?, fromUtc?, toUtc?, deviceId?, customerId? | 200 Booking[] | O/A/S | Reads up to 200 | Verified |
| Booking | /bookings/availability | GET | startTimeUtc required, durationMinutes=60 (1–1440), deviceId?, excludeBookingId? | 200 Availability; 400 duration/date, 404 approved station | O/A/S | Read bookings and sessions | Verified in part |
| Booking | /bookings | POST | customerId, deviceId, startTimeUtc, durationMinutes (1–1440), notes? | 200 Booking; 400, 404, 409 | O/A/S | Booking + audit under station lock | Verified |
| Booking | /bookings/{id} | PUT | Same booking payload | 200 Booking; 400, 404, 409 | O/A/S | Update + audit under station locks | Verified |
| Booking | /bookings/{id}/confirm | POST | — | 200 Booking; 404, 409 | O/A/S | Status + audit under station lock | Verified |
| Booking | /bookings/{id}/cancel | POST | reason? | 200 Booking; 404, 409 | O/A/S | Status + audit | Verified |
| Booking | /bookings/{id}/convert-session | POST | — | 200 {booking,session}; 400 invalid hourly duration, 404 missing booking, 409 invalid state or session conflict | O/A/S | Session, session invoice, booking link and audit commit together in PostgreSQL. Repeated conversion returns 409. | Verified over PostgreSQL |
| POS | /pos/categories | GET | — | 200 Category[] | O/A/S | Catalog read | Implemented |
| POS | /pos/categories | POST | name | 200 Category; 400, 409 | O/A | Category + audit | Authorization verified |
| POS | /pos/products | GET | — | 200 Product[] | O/A/S | Catalog/quantity read | Verified |
| POS | /pos/products | POST | categoryId, name, sellingPrice, stockQuantity, isAvailable | 200 Product; 400, 404 | O/A | Product, initial stock movement when applicable, audit | Implemented |
| POS | /pos/products/{id} | PUT | name?, sellingPrice?, isAvailable?, restockDelta?, reason? | 200 Product; 400, 404, 409 | O/A | Catalog/stock movement under lock | Verified for restock |
| POS | /pos/orders/quote | POST | items: [{productId,quantity}] | 200 {items:[{productId,productName,quantity,unitPrice,lineTotal}],totalAmount}; 400, 404, 409 | O/A/S | Read current prices/stock | Verified |
| POS | /pos/orders | POST | items, paymentMethod, customerId?, sessionId?, requestId?, expectedTotal? | 200 Order; 400, 404, 409 | O/A/S | Order, lines, stock and audit; matching request ID replays | Verified |
| POS | /pos/orders | GET | limit=50 | 200 Order[] | O/A/S | Reads persisted orders | Verified |
| POS | /pos/orders/{id}/cancel | POST | reason | 200 Order; 400, 404, 409 | O/A | One reversal per order, stock restoration and audit | Verified |
| Inventory | /pos/stock-movements | GET | productId? | 200 Movement[] | O/A/S | Ledger read | Verified |
| Session billing | /billing/invoices | GET | offset=0, limit=50, sessionId?, status?, customerId?, search?, fromUtc?, toUtc? | 200 Invoice[], X-Total-Count; 400 | O/A/S | Session invoice read | Existing contract |
| Session billing | /billing/invoices/{id} | GET | — | 200 Invoice; 404 | O/A/S | Session invoice read | Existing contract |
| Session billing | /billing/invoices/payments | GET | invoice list filters plus invoiceId?, paymentMethod? | 200 Payment[], X-Total-Count; 400 | O/A/S | Session payment read | Existing contract |
| Session billing | /billing/invoices/{id}/cash-confirmations | POST | amount, idempotencyKey, allowPartial=false, reason?, reference? | 200 PaymentResult; 400, 404, 409 | O/A/S | Payment and invoice settlement | Existing contract |
| Session billing | /billing/invoices/{id}/payment-failures | POST | amount, idempotencyKey, reason | 200 PaymentResult; 400, 404, 409 | O/A/S | Failed payment record | Existing contract |
| Session billing | /billing/invoices/{id}/cash-refunds | POST | amount, idempotencyKey, reason?, reference?; same DTO also accepts allowPartial | 200 PaymentResult; 400, 404, 409 | O/A | Refund and invoice state | Existing contract |
| Session billing | /billing/invoices/{id}/void | POST | reason | 200 Invoice; 400, 404, 409 | O/A | Invoice void state | Existing contract |
| Session final invoice | /billing/sessions/{sessionId}/final-invoice | GET | — | 200 FinalInvoice; 404 | O/A/S | Finalized snapshot read | M02 verified |
| Session final invoice | /billing/sessions/{sessionId}/final-invoice | POST | — | 201 created or 200 replay; 404, 409 {message,reasons} | O/A/S | Persist final snapshot and lines | M02 verified |
| Settings | /settings | GET | — | 200 dictionary of setting keys and serialized values | O/A/S | Settings read | Implemented |
| Settings | /settings/billing/validation | GET | — | 200 tax configuration status | O/A | Validates persisted configuration | Implemented |
| Settings | /settings/{key} | PUT | JSON string containing the setting value | 200 {key,value}; 400 invalid value | O | Setting upsert and audit | Role checks covered |
| Membership, loyalty | Pending | — | Plan, subscription, earning and redemption contracts pending | — | Pending | No corresponding ledger or plan tables | BLOCKED |
| Standalone POS invoice/payment linkage | Pending | — | Pending M06 decision | — | Pending | POS order and session invoice persist through separate workflows | BLOCKED |

## Response shapes and source evidence

- Customer fields are defined by [CustomerDto](client/GamingCafeClientShared/DTOs/SharedDtos.cs) and the [customer controller](backend/GamingCafeApi/Controllers/customerController.cs). Save trims and validates through CustomerService. Customer list paging is server owned.
- Wallet returns `provisioned,walletId,customerId,customerCode,customerName,customerIsActive,currency,balance,status,createdAtUtc,updatedAtUtc`. A Transaction returns `id,walletId,customerId,transactionType,amount,balanceBefore,balanceAfter,currency,paymentMethod,referenceCode,reason,idempotencyKey,invoiceId,sessionId,sessionPaymentId,relatedWalletTransactionId,recordedByUserId,recordedByUsername,createdAtUtc`. Settlement extends the mutation envelope with `sessionPaymentId,invoiceTotalAmount,invoicePaidAmount,invoiceRemainingBalance,invoiceStatus`. Amounts and replay payloads are validated in the service. Wallet writes use serializable transactions. [Wallet service](backend/GamingCafeApi/Services/NotificationsAndWalletServices.cs) · [Wallet client](frontend/GamingCafeAdmin/src/services/wallet-api.ts)
- Booking returns `id,customerId,customer,deviceId,device,startTimeUtc,durationMinutes,endTimeUtc,status,convertedSessionId,convertedSession,notes,createdByUserId,createdByUser,createdAtUtc,updatedAtUtc`. Availability returns `startTimeUtc,endTimeUtc,durationMinutes,stations`. Station entries have `deviceId,deviceCode,displayName,isMaintenance,available,unavailableReason,conflicts`. A conflict has `source,referenceId,deviceId,status,startTimeUtc,endTimeUtc,customerName`. Overlap rejection returns `{message,conflicts}`. [Booking service and DTOs](backend/GamingCafeApi/Services/BookingsGamesTournamentsServices.cs)
- POS product, category, order and movement responses are the serialized entity shapes. Order lines include `productNameSnapshot,unitPriceSnapshot,quantity,lineTotal`. Order fields include `id,orderNumber,customerId,sessionId,totalAmount,paymentMethod,paymentStatus,createdAtUtc,cancelledAtUtc,cancellationReason,items` and related entity fields. Stock conflicts return `{code:"INSUFFICIENT_STOCK",message,productId,requestedQuantity,availableQuantity}`. Prices and stock are validated against current catalog state. [POS entities](backend/GamingCafeApi/Models/BusinessModuleEntities.cs) · [POS service](backend/GamingCafeApi/Services/FinanceAndOperationsServices.cs) · [Routes and DTOs](backend/GamingCafeApi/Controllers/BusinessModulesController.cs) · [Frontend client](frontend/GamingCafeAdmin/AdminDashboard/src/services/modulesApi.ts)
- The concrete Invoice, Payment and PaymentResult projections are in [BillingController](backend/GamingCafeApi/Controllers/BillingController.cs). The final invoice projection includes `id,sessionId,finalInvoiceNumber,status,alreadyFinalized,currency,billingPolicy,taxMethod,subtotal,discountAmount,taxAmount,totalAmount,lineCount,sessionCompletedAtUtc,finalizedAtUtc,finalizedByUserId,finalizationSource,lines`. Line fields include tax snapshots and source invoice IDs. [FinalInvoicesController](backend/GamingCafeApi/Controllers/FinalInvoicesController.cs)
- Settings validate billing keys and known ranges, including heartbeat timeout 10–3600 seconds, heartbeat interval 1–60 seconds, pending devices 1–1000 and token expiry 5–1440 minutes. [Settings controller](backend/GamingCafeApi/Controllers/DeviceControllers.cs#L638)
- Booking and POS tables originate in the business-modules migration. Wallet and session final invoice persistence use the dedicated wallet and final invoice migrations. [Migrations](backend/GamingCafeApi/Data/Migrations)

## Examples exercised over HTTP

- POS quote request `{"items":[{"productId":"<fixture UUID>","quantity":2}]}`. Response includes `"totalAmount":25.00` and a line for Tea at `"unitPrice":12.50,"lineTotal":25.00`.
- POS checkout uses the same items and sends `"paymentMethod":"CASH","expectedTotal":25.00,"requestId":"<fixture UUID>"`. A fresh API host returned the same saved order ID and line total. Insufficient stock returned 409 with `"code":"INSUFFICIENT_STOCK","availableQuantity":2`.
- Booking create takes `{"customerId":"<fixture UUID>","deviceId":"<fixture UUID>","startTimeUtc":"<ISO UTC time>","durationMinutes":60,"notes":"Slot race 1"}`. The successful response contained the booking ID. The concurrent overlapping request returned 409 with populated `conflicts`. [HTTP and database assertions](Tests/IntegrationTests/Tasks11To14PostgreSqlTests.cs)

## Decisions for Manjunath

1. Should a standalone POS wallet payment use the existing wallet ledger? If so, identify the order reference, payment identifier, atomic debit boundary and reversal contract. Existing wallet debit requires a session invoice ID.
2. Which membership plan/subscription fields, eligibility, lifecycle and migration rules are approved? Which roles can assign and cancel?
3. Which events earn points and at what rates? What rules apply to redemption, expiration, caps and reversal?
4. Which payment state permits POS invoice issuance, and what identifier joins the order, payment and invoice? Who owns invoice numbering, tax, discounts and voids?
5. Is 409 plus re-fetching the saved booking and `convertedSessionId` the approved client recovery contract after an ambiguous conversion response?

Follow-up verification used the selected PostgreSQL integration command recorded in the [completion report](GCMS_TASKS_11_TO_14_FINAL_COMPLETION_REPORT.md). Conversion uses ordinary Staff login and covers pending-state and repeat 409 responses, excessive-duration 400, success 200, and direct reads of the booking, session and session invoice.

Keep the existing customer, booking and POS APIs as the technical baseline. Confirm owner decisions and sample error payloads first, then add any approved persistence and client integration, then rerun role, retry and refresh acceptance. Current task changes refresh the Session Manager query after booking actions. Pending decisions remain tracked in [Task 12](GCMS_MODULE_COORDINATION_TASK_12.md).

## Final closure verification

The current Jira read still shows M05 and M06 assigned to Manjunath, To Do, with zero visible comments or links. API contract confirmation remains pending. The expanded isolated PostgreSQL run verified booking conversion and independently exercised accepted command outcomes, duplicate handling, and the rejection of terminal transitions from legacy receipt state. [Final sign-off evidence](GCMS_TASKS_11_TO_14_FINAL_SIGNOFF_REPORT.md)

## External dependency follow-up

Manjunath's API confirmation is still pending. M05 and M06 remain To Do, with zero visible comments and links. Current frontend behavior now distinguishes unavailable wallet and billing reads from successful empty results. The checklist records the request/response, state, authorization, persistence and retry decisions required for acceptance. [External dependency and sign-off checklist](GCMS_TASKS_11_TO_14_EXTERNAL_DEPENDENCY_CHECKLIST.md)
