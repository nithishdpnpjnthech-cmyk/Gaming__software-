# Food Order Flow: Menu, Payment, Kitchen, Delivery

Status: research only (code read, not yet run live). Companion to `Food-Section-Research.md`.
Question answered: what does the customer see when ordering, how is it paid, how does the order reach the kitchen, and how does the customer know it is delivered.

## 1. The flow in one picture

| # | Step | Who | Screen | What happens | Where in code |
|---|---|---|---|---|---|
| 1 | Menu | Customer | Player Hub, Food & drinks | Menu loads with categories, photos, price, sold-out flag, wallet balance | `CustomerFoodViewModel.LoadMenuAsync`, `FoodOrderService.GetMenuAsync` |
| 2 | Cart | Customer | Same | Tap + / −, max 10 of an item, max 20 lines, optional note (200 chars) | `Add`, `Remove`, `Note` |
| 3 | Checkout | Customer | Same | Total shown, "Order" pays from the wallet. A request key stops double orders | `CheckoutAsync`, `FoodOrderService.PlaceAsync` |
| 4 | Payment | Server | none | One serializable transaction: POS order (PAID, WALLET), stock down, wallet debit, food order NEW, audit log | `PlaceAsync` |
| 5 | Confirmation | Customer | Same | "Order placed. We will bring it to your seat." The order card shows RECEIVED | `CheckoutAsync` |
| 6 | To kitchen | Server | Kitchen display | New row in `food_orders`; kitchen page lists open orders oldest first | `FoodController GET orders`, `Kitchen.tsx` |
| 7 | Preparing, Ready | Kitchen staff | Kitchen display | Staff presses the next-step button; status only moves forward | `SetStatusAsync` |
| 8 | Customer told | Customer | Lock screen | Every 15 s the PC refreshes open orders; a change raises "being prepared" or "is ready" | `RefreshFoodPeriodically`, `LoadOrdersAsync` |
| 9 | Delivery | Staff | Kitchen display | Staff carries the food to the seat and presses Delivered; the customer sees "delivered. Enjoy!" | `SetStatusAsync` |
| 10 | Cancel | Staff | Kitchen display | Reason required; stock returns, wallet refunded once; customer sees "money is back in your wallet" | `CancelAsync` |

## 2. What the customer sees and when

1. **Not signed in:** "Sign in before your session to order from your seat, or order at the counter."
2. **Signed in, no running session:** menu is visible, ordering is off: "Food can be ordered to your seat once your gaming session is running."
3. **Session running:** ordering is on. Wallet balance shows at the top. Sold-out items cannot be added.
4. **After ordering:** the order appears under the menu with a status chip: RECEIVED, PREPARING, READY, DELIVERED, or CANCELLED · REFUNDED, plus the short number (last 6 characters), items and total.
5. **Session ends:** the cart, orders and notices are cleared for the next player.

Errors the customer can meet, all with a clear message: price changed, item no longer on menu, sold out or "only N left", wallet too low (402), counter busy, request key missing.

## 3. Payment

- **Method:** wallet only. The order is saved as a POS order with payment method WALLET and status PAID at once.
- **Atomic:** order, stock movement, wallet debit and audit entry succeed together or not at all. Retrying the same cart reuses the same key, so the customer is never charged twice.
- **Price check:** the PC sends the total it showed. If the server total differs, the order is refused and the menu reloads.
- **Not on the session invoice:** food is already paid from the wallet, so it does not add to the session bill at checkout. The dashboard shows it under POS orders (receipt and PDF are available).
- **Refund:** only staff cancel; the wallet refund and the stock return happen once, keyed by the order.

## 4. How the order reaches the kitchen

- The PC never talks to the server directly. The request goes PC lock screen, then the local Agent (`CustomerPortalRelay`), then the backend `api/customer-portal/food-orders`, tied to the station and the signed-in customer.
- The backend writes the order and queues an admin notification (`FOOD_ORDER_PLACED`) and also pushes a live message `FoodOrderChanged` to the admin group.
- **Finding:** the Kitchen page does **not** listen to that live message. It reloads the list every **5 seconds**. So an order shows up within 5 seconds, with no sound or highlight.
- The Kitchen page has four columns (New, Preparing, Ready) plus a toggle for delivered and cancelled orders. Each card shows the number, minutes ago, price, and a cancel button.

## 5. How the customer gets the food

- Delivery is a **manual staff step**: someone carries the food to the station named on the card, then marks Delivered. The system does not track a runner.
- The customer learns progress by **polling every 15 seconds** (only while an open order exists), so a status change can take up to 15 seconds to appear, plus up to 5 seconds on the kitchen side.
- The customer is not told an estimated time, and there is no "pick up at counter" option.

## 6. Gaps specific to this flow

| # | Gap | Effect | Fix size |
|---|---|---|---|
| 1 | Kitchen ignores the live `FoodOrderChanged` message and has no chime | Up to 5 s delay, easy to miss | Small, frontend |
| 2 | Kitchen card does not show the customer note prominently | Special requests missed | Small, frontend |
| 3 | No estimated time shown to the customer | Customer keeps asking staff | Medium |
| 4 | Customer refresh is 15 s polling | Slow "ready" notice | Medium (push through the Agent) |
| 5 | Wallet only; low balance blocks the order | Lost sale | Medium, backend and client |
| 6 | Cancel returns stock even if food was made | Stock overstated | Small, backend |
| 7 | Food is not on the session bill (already paid) | Owner may expect it on the invoice | Decision, not a bug |
| 8 | Nothing stops ordering when no kitchen staff is on shift | Orders wait unseen | Decision |

## 7. What the demo should show (and how)

1. Dashboard Food page: show the menu and a photo, then switch to the Kitchen display on a second tab.
2. On the customer PC: sign in, start a session, open Food & drinks, add two items, add a note, press Order. Point at the wallet balance dropping and the RECEIVED chip.
3. On the Kitchen tab: the order appears within 5 seconds. Press Preparing, then Ready.
4. Back on the PC: within about 15 seconds the chip changes and a message appears.
5. Press Delivered on the kitchen tab, show "delivered. Enjoy!" on the PC.
6. Optional: cancel a second order and show the refund message and the wallet going back up.

Demo prerequisites: server running with the demo catalog loaded, a customer with wallet balance, a connected client PC, a running session. The earlier unlock problem on one laptop must be avoided by using the working test PC.

## 8. Decisions needed from you

1. Is wallet-only payment acceptable for the demo, or should cash at the seat be added first?
2. Should food appear on the session invoice, or stay as a separate wallet payment?
3. Should the kitchen get a chime and live updates (recommended, small change) before the demo?
4. Who plays the kitchen role in the demo (a second browser tab is enough)?
