# Frontend readiness

The Vite package serves the staff dashboard at `http://localhost:5173/` in Development (all operational pages are inside it; `/operations.html` only redirects). Vite proxies the API and hub to port 5268. Use the Kestrel HTTPS origin and port 5022 in deployment.

The staff overview reads PC and active-session counts from the dashboard endpoint. Its financial chart and totals read persisted signed INR session payments, including refunds and adjustments, and represent session payments only. The live overview omits local booking, order, stock and activity statistics. The operations inventory displays the backend's online flag, last seen, display name, device code and ID. It offers search, manual refresh and a visible refresh error.

Use `npm.cmd --prefix frontend/GamingCafeAdmin run build`. Remaining gaps include browser-local food, inventory, bookings, memberships, tournament, game, expense and cash drawer workflows. The live staff overview is scoped to one backend and the recent 30-day payment window. Full end-to-end form and responsive acceptance remains open.
