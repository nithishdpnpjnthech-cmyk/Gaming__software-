# Food & Beverage Section: Research and Redesign Proposal

Status: research only. No code has been changed.
Scope: GCMS Admin Dashboard (staff side), Lock Screen food menu (customer side), Backend food ordering.

## 1. Summary

- The food feature is **already built end to end in the Dev-jag repository**: menu, wallet payment, kitchen workflow, cancel with refund, photos, stock movements. The weak part is the **staff user interface**, which looks like a plain admin table.
- The screen that looked "too simple" (tabs Menu / Order queue / Inventory) is **not this repository's page**. It comes from `Gaming-fresh/frontend/GamingCafeAdmin`, a prototype that runs on **local demo data** ("Unconnected modules use local demo data"). It does not talk to the backend.
- Recommendation: redesign the real pages in the Dev-jag repository (`Food.tsx`, `Kitchen.tsx`), reusing the existing API. No backend change is needed for the first phase.

## 2. Where the code lives

| Area | Location | Connected to backend |
|---|---|---|
| Staff Food & POS page | `frontend/AdminDashboard/src/features/food/pages/Food.tsx` (route `/food`) | Yes (`posApi`) |
| Kitchen display | `.../food/pages/Kitchen.tsx` (route `/kitchen`) | Yes (`kitchenApi`, refresh every 5 s) |
| Product photos | `.../food/ProductPhotos.tsx` | Yes |
| Food API | `backend/Controllers/FoodController.cs` (`api/food`) | n/a |
| Food rules | `backend/Services/FoodOrderService.cs` | n/a |
| Customer PC menu | `client/LockScreen/FoodMenuView.xaml.cs`, `ViewModels/CustomerFoodViewModel.cs` | Yes, via Agent relay |
| Prototype (tabs page) | `Gaming-fresh/frontend/GamingCafeAdmin/.../Food.tsx` | **No, local demo data** |

## 3. What works today

1. Staff add categories and products with price and stock, restock, upload a photo.
2. A customer with a running session orders from the gaming PC. The order, the stock deduction and the wallet debit are saved in one serializable transaction. A retry with the same key returns the same order.
3. Kitchen statuses move forward only: NEW, PREPARING, READY, DELIVERED. The Kitchen page already shows four columns, minutes since the order, the price, and a cancel button with a reason.
4. Cancel returns the stock and refunds the wallet exactly once. A delivered order cannot be cancelled.
5. The customer sees status changes on the lock screen ("Your order is ready").
6. Guards: at most 20 lines and 10 of each item; a changed price, removed item or sold-out item is rejected with a clear message; a low wallet gives HTTP 402.
7. Counter orders on the dashboard support Cash, Wallet and others, with receipt view and PDF.

## 4. Gaps found

| # | Gap | Where | Impact |
|---|---|---|---|
| 1 | Menu is a plain table: no photos, no category filter, no sold-out or low-stock badge | Food.tsx | Looks basic, slow to scan |
| 2 | Counter order is a table plus a cart select, not a tap-to-add menu | Food.tsx | Slow at a busy counter |
| 3 | Kitchen has no sound or visual alert for a new order; it only polls every 5 seconds | Kitchen.tsx | A new order can be missed |
| 4 | Kitchen cards do not show the order note or the item lines prominently | Kitchen.tsx | Staff may miss the customer's note |
| 5 | Cancelling returns stock even when the food was already prepared; waste is not recorded | FoodOrderService | Stock can be overstated |
| 6 | Customer pays from the wallet only; no cash at seat | FoodOrderService | A customer with no balance cannot order |
| 7 | No summary strip (today's food sales, open orders, low stock count) | Food.tsx | Owner has no quick view |
| 8 | Inventory is a table with a Restock button; no low-stock list | Food.tsx | Reordering is manual |
| 9 | Menu photos are fetched one by one on the PC | CustomerFoodViewModel | Menu can fill slowly |
| 10 | Live end-to-end test was not completed (network change) | n/a | Customer-to-kitchen flow unverified live |

## 5. Market reference

Public sources are thin for gaming-cafe food ordering, so treat this as a direction, not a feature checklist.

- A HandyCafe guide on selling food at the seat describes orders that poll every few seconds, a pending-count badge, desktop and audio notifications, and staff acknowledging each preparation stage.
- General kitchen display systems show orders on a kitchen screen with an audible chime and route them to preparation stations.
- F&B point-of-sale products commonly include low-stock alerts and automatic stock deduction on every sale. GCMS already deducts stock; low-stock alerts are the missing part.
- I found no source confirming that ggLeap, Smartlaunch or Antamedia let customers order food from the gaming PC client. GCMS already does this, so it is a strength to show in the demo.

Sources: [HandyCafe food guide](https://handycafe.com/blog/sell-food-and-drinks-in-a-gaming-cafe), [ggLeap listing](https://sourceforge.net/software/product/ggLeap), [Aluvii POS](https://aluvii.com/modules/point-of-sale).

## 6. Proposed redesign (phase 1, frontend only)

Work in the Dev-jag repository. Reuse the existing API. Keep the current routes and page names.

1. **Menu:** product card grid with photo, price, stock badge (In stock, Low stock, Sold out), category chips, search. Edit and Restock as actions on the card.
2. **Counter order:** left side menu cards (tap to add), right side cart with quantity controls, payment method and customer, then Create order. Reuse the existing `submitOrder`.
3. **Kitchen display:** keep the four columns; add a new-order chime and a highlighted "new" card, show item lines and the note, show elapsed time with colour (over 10 minutes turns amber).
4. **Summary strip:** open orders, today's food sales, low stock count (from existing queries).
5. **Inventory:** low-stock list first, with a quick restock field; the stock movement history stays.

Out of scope for phase 1: cash at seat, waste tracking on cancel, photo batch loading. These need backend or client changes and are listed for phase 2.

## 7. Risks and decisions

- Keep all existing `aria-label`s and test ids, because `Kitchen.test.tsx` and `App.navigation.test.tsx` depend on them.
- Do not touch the `Gaming-fresh` repository; it is a separate checkout on `main`.
- All changes stay uncommitted on `Dev-jag` until you say otherwise.
- The new-order sound must be off by default or behind a toggle, and must not autoplay before the first user click (browser rule).

## 8. Test plan after implementation

1. Typecheck and run the dashboard unit tests (`Kitchen.test.tsx`, navigation test).
2. Start the backend and dashboard, add a category and product with a photo, check the card grid.
3. Create a counter order, confirm stock drops and the receipt opens.
4. With a customer session (needs a connected client), order from the lock screen and watch the Kitchen board: NEW, PREPARING, READY, DELIVERED.
5. Cancel an order and confirm the stock and wallet are returned once.

## 9. Open questions for you

1. Confirm phase 1 is frontend only in the Dev-jag repository.
2. Should the kitchen chime be on by default for the owner, or opt-in?
3. Should phase 2 (cash at seat, waste on cancel) be planned now or later?
