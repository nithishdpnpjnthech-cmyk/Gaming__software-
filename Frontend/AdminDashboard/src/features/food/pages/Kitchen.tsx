import { useState } from "react";
import { useQuery, useQueryClient } from "@tanstack/react-query";
import { PageHeading, money } from "../../../../../shared-ui/src/ui";
import { apiClient } from "../../../../../src/services/api";
import { readApiError } from "../../../../../src/services/api-error";

export interface KitchenOrder {
  id: string;
  orderNumber: string;
  status: "NEW" | "PREPARING" | "READY" | "DELIVERED" | "CANCELLED";
  total: number;
  placedAtUtc: string;
  lines: { name: string; quantity: number; lineTotal: number }[];
  note?: string | null;
  stationName?: string | null;
  customerName?: string | null;
  cancellationReason?: string | null;
}

export const kitchenApi = {
  orders: (open: boolean) => apiClient.get<KitchenOrder[]>(`/food/orders?open=${open}`).then((r) => r.data),
  status: (id: string, status: string) => apiClient.post(`/food/orders/${id}/status`, { status }).then((r) => r.data),
  cancel: (id: string, reason: string) => apiClient.post(`/food/orders/${id}/cancel`, { reason }).then((r) => r.data),
};

const columns: { status: KitchenOrder["status"]; title: string; next?: { status: string; label: string } }[] = [
  { status: "NEW", title: "New", next: { status: "PREPARING", label: "Start preparing" } },
  { status: "PREPARING", title: "Preparing", next: { status: "READY", label: "Mark ready" } },
  { status: "READY", title: "Ready to serve", next: { status: "DELIVERED", label: "Delivered to seat" } },
];

export function minutesAgo(isoUtc: string, now = Date.now()) {
  return Math.max(0, Math.floor((now - Date.parse(isoUtc)) / 60000));
}

/** Kitchen display: food ordered from gaming PCs, refreshed every 5 seconds. */
export function Kitchen() {
  const cache = useQueryClient();
  const open = useQuery({ queryKey: ["kitchen", "open"], queryFn: () => kitchenApi.orders(true), refetchInterval: 5000 });
  const [showClosed, setShowClosed] = useState(false);
  const closed = useQuery({ queryKey: ["kitchen", "closed"], queryFn: () => kitchenApi.orders(false), enabled: showClosed });
  const [message, setMessage] = useState("");
  const [busy, setBusy] = useState("");
  const orders = Array.isArray(open.data) ? open.data : [];

  async function run(id: string, action: () => Promise<unknown>) {
    setBusy(id); setMessage("");
    try { await action(); }
    catch (err) { setMessage(readApiError(err).message || "The order could not be updated."); }
    finally {
      setBusy("");
      await cache.invalidateQueries({ queryKey: ["kitchen"] });
    }
  }

  function cancel(order: KitchenOrder) {
    const reason = window.prompt(`Cancel ${order.orderNumber}? The player is refunded. Reason:`);
    if (!reason?.trim()) return;
    void run(order.id, () => kitchenApi.cancel(order.id, reason.trim()));
  }

  return (
    <div className="stack">
      <PageHeading title="Kitchen display" description="Food ordered from the gaming PCs. Paid from the player's wallet." />
      {open.isError && <p role="alert">Could not load orders from the server.</p>}
      {message && <p role="alert">{message}</p>}
      <div style={{ display: "grid", gridTemplateColumns: "repeat(auto-fit, minmax(260px, 1fr))", gap: 16 }}>
        {columns.map((column) => {
          const list = orders.filter((o) => o.status === column.status);
          return (
            <section key={column.status} className="stack" aria-label={column.title}>
              <h3>{column.title} ({list.length})</h3>
              {list.map((order) => (
                <article key={order.id} className="panel stack">
                  <strong>{order.stationName ?? "Station"} · {order.customerName ?? "Player"}</strong>
                  <span className="muted">{order.orderNumber} · {minutesAgo(order.placedAtUtc)} min ago · {money(order.total)}</span>
                  <ul>{order.lines.map((l) => <li key={l.name}>{l.quantity} × {l.name}</li>)}</ul>
                  {order.note && <p>Note: {order.note}</p>}
                  <div className="row">
                    {column.next && <button type="button" disabled={busy === order.id} onClick={() => run(order.id, () => kitchenApi.status(order.id, column.next!.status))}>{column.next.label}</button>}
                    <button type="button" disabled={busy === order.id} onClick={() => cancel(order)}>Cancel order</button>
                  </div>
                </article>
              ))}
              {list.length === 0 && <p className="muted">No orders.</p>}
            </section>
          );
        })}
      </div>
      <button type="button" onClick={() => setShowClosed((v) => !v)}>{showClosed ? "Hide closed orders" : "Show delivered and cancelled"}</button>
      {showClosed && (
        <section className="panel stack" aria-label="Closed orders">
          {(Array.isArray(closed.data) ? closed.data : []).map((order) => (
            <div key={order.id}>
              {order.orderNumber} · {order.stationName} · {order.status === "CANCELLED" ? `Cancelled: ${order.cancellationReason ?? ""}` : "Delivered"} · {money(order.total)}
            </div>
          ))}
        </section>
      )}
    </div>
  );
}
