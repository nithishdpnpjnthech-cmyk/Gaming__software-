import { useRef, useState, type FormEvent } from "react";
import { useQuery, useQueryClient } from "@tanstack/react-query";
import { isAxiosError } from "axios";
import { DataTable, PageHeading, QueryState, money } from "../../../../../shared-ui/src/ui";
import { useAuth } from "../../../../../shared-ui/src/store";
import { posApi, type PosOrderInput, type PosProductDto } from "../../../services/modulesApi";
import { readApiError } from "../../../../../src/services/api-error";
import type { Cafe } from "../../../types";

const isAvailable = (product: PosProductDto) => product.isAvailable && product.category?.isActive !== false;

function loadPendingOrder(key: string): PosOrderInput | null {
  try {
    const stored = sessionStorage.getItem(key);
    return stored ? JSON.parse(stored) as PosOrderInput : null;
  } catch {
    return null;
  }
}

function storePendingOrder(key: string, order: PosOrderInput | null) {
  try {
    if (order) sessionStorage.setItem(key, JSON.stringify(order));
    else sessionStorage.removeItem(key);
  } catch {
    // The mounted screen can still retry with its in-memory request.
  }
}

export function Food({ data }: { data?: Cafe }) {
  const cache = useQueryClient();
  const operator = useAuth(state => state.user);
  const canManage = operator?.role === "Owner" || operator?.role === "Manager";
  const pendingKey = `gcms-pos-pending:${operator?.name ?? ""}`;
  const categories = useQuery({ queryKey: ["pos-categories"], queryFn: posApi.categories });
  const products = useQuery({ queryKey: ["pos-products"], queryFn: posApi.products });
  const orders = useQuery({ queryKey: ["pos-orders"], queryFn: posApi.orders });
  const movements = useQuery({ queryKey: ["pos-movements"], queryFn: () => posApi.movements() });
  const orderNumbers = new Map((orders.data ?? []).map(order => [order.id, order.orderNumber]));

  const [catName, setCatName] = useState("");
  const [prodCatId, setProdCatId] = useState("");
  const [prodName, setProdName] = useState("");
  const [prodPrice, setProdPrice] = useState("");
  const [prodStock, setProdStock] = useState("10");
  const [pending, setPending] = useState(() => loadPendingOrder(pendingKey));
  const [cart, setCart] = useState<Record<string, number>>(() =>
    Object.fromEntries((pending?.items ?? []).map(item => [item.productId, item.quantity])));
  const [payMethod, setPayMethod] = useState(pending?.paymentMethod ?? "CASH");
  const [customerId, setCustomerId] = useState(pending?.customerId ?? "");
  const [busy, setBusy] = useState(false);
  const [message, setMessage] = useState("");
  const [error, setError] = useState("");
  const submitting = useRef(false);
  const items = Object.entries(cart).filter(([, quantity]) => quantity !== 0)
    .map(([productId, quantity]) => ({ productId, quantity }));
  const invalidItem = items.find(item => {
    const product = products.data?.find(row => row.id === item.productId);
    return !product || !isAvailable(product) || !Number.isInteger(item.quantity)
      || item.quantity < 1 || item.quantity > product.stockQuantity;
  });
  const quote = useQuery({
    queryKey: ["pos-quote", items],
    queryFn: ({ signal }) => posApi.quote(items, signal),
    enabled: items.length > 0 && !invalidItem && !products.isError && !pending,
    retry: false,
  });

  async function refresh() {
    await Promise.all([
      cache.invalidateQueries({ queryKey: ["pos-categories"] }),
      cache.invalidateQueries({ queryKey: ["pos-products"] }),
      cache.invalidateQueries({ queryKey: ["pos-orders"] }),
      cache.invalidateQueries({ queryKey: ["pos-movements"] }),
      cache.invalidateQueries({ queryKey: ["pos-quote"] }),
    ]);
  }

  async function addCategory(e: FormEvent) {
    e.preventDefault();
    setBusy(true); setMessage(""); setError("");
    try {
      const created = await posApi.createCategory(catName.trim());
      setCatName(""); setProdCatId(created.id);
      await refresh();
      setMessage("POS category created.");
    } catch (err) { setError(readApiError(err).message); }
    finally { setBusy(false); }
  }

  async function addProduct(e: FormEvent) {
    e.preventDefault();
    setBusy(true); setMessage(""); setError("");
    try {
      await posApi.createProduct({
        categoryId: prodCatId, name: prodName, sellingPrice: Number(prodPrice), stockQuantity: Number(prodStock), isAvailable: true,
      });
      setProdName(""); setProdPrice("");
      await refresh();
      setMessage("Product added.");
    } catch (err) { setError(readApiError(err).message); }
    finally { setBusy(false); }
  }

  async function restock(id: string, name: string) {
    if (busy || submitting.current) return;
    const raw = window.prompt(`Restock quantity to add for ${name}:`, "10");
    if (raw == null) return;
    const delta = Number(raw);
    if (!Number.isInteger(delta) || delta < 1 || delta > 2_147_483_647) {
      setMessage("");
      setError("Enter a positive whole restock quantity within the inventory limit.");
      return;
    }
    setBusy(true); setMessage(""); setError("");
    try {
      await posApi.updateProduct(id, { restockDelta: delta, reason: "Manual restock" });
      await refresh();
      setMessage("Inventory updated.");
    } catch (err) { setError(readApiError(err).message); }
    finally { setBusy(false); }
  }

  async function submitOrder() {
    if (submitting.current || busy) return;
    let request = pending;
    if (!request) {
      if (!quote.data || quote.isError || quote.isFetching || invalidItem || products.isError) return;
      request = {
        items, paymentMethod: payMethod, customerId: customerId || undefined,
        requestId: crypto.randomUUID(), expectedTotal: quote.data.totalAmount,
      };
    }
    submitting.current = true;
    storePendingOrder(pendingKey, request);
    setPending(request);
    setBusy(true); setMessage(""); setError("");
    try {
      const order = await posApi.createOrder(request);
      if (order?.id?.toLowerCase() !== request.requestId.toLowerCase() || !order?.orderNumber
        || !Number.isFinite(order.totalAmount) || order.totalAmount !== request.expectedTotal
        || (order.paymentStatus !== "PAID" && order.paymentStatus !== "CANCELLED")) {
        throw new Error("The server did not confirm the POS order.");
      }
      setCart({});
      storePendingOrder(pendingKey, null);
      setPending(null);
      await refresh();
      setMessage(`Order ${order.orderNumber} · ${order.paymentStatus} · ${money(order.totalAmount)}`);
    } catch (err) {
      const status = isAxiosError(err) ? err.response?.status : undefined;
      if (status && [400, 404, 409, 422].includes(status)) {
        storePendingOrder(pendingKey, null);
        setPending(null);
        await refresh();
        setError(readApiError(err).message);
      } else {
        setError(`${readApiError(err).message} Retry to confirm this order.`);
      }
    } finally {
      submitting.current = false;
      setBusy(false);
    }
  }

  async function cancelOrder(id: string) {
    const reason = window.prompt("Cancellation reason:");
    if (!reason?.trim()) return;
    setBusy(true); setMessage(""); setError("");
    try {
      const order = await posApi.cancelOrder(id, reason.trim());
      await refresh();
      if (order?.id !== id || order.paymentStatus !== "CANCELLED") {
        setError("Order cancellation could not be confirmed. Review refreshed order history before retrying.");
        return;
      }
      setMessage("Order cancelled and stock restored.");
    } catch (err) { setError(readApiError(err).message); }
    finally { setBusy(false); }
  }

  return (
    <div className="stack">
      <PageHeading title="Food & POS" description="Take orders, check stock, and view recorded sales." />
      <p className="muted">Standalone POS invoices and linked payments are unavailable pending approval.</p>
      {message && <p role="status">{message}</p>}
      {error && <p role="alert">{error}</p>}
      {[categories, products, orders, movements].map((query, index) => {
        const label = ["Categories", "Products", "Orders", "Stock movements"][index];
        return query.isPending || query.isError ? (
          <QueryState key={label} error={query.isError}
            errorDetail={query.isError ? `${label} · ${readApiError(query.error).message}` : undefined}
            retry={() => void query.refetch()} />
        ) : null;
      })}

      {canManage && <>
      <form className="panel row" onSubmit={addCategory}>
        <input required placeholder="New POS category" value={catName} onChange={e => setCatName(e.target.value)} />
        <button className="secondary" disabled={busy}>Add category</button>
      </form>

      <form className="panel row" onSubmit={addProduct}>
        <select required aria-label="Product category" value={prodCatId} onChange={e => setProdCatId(e.target.value)}>
          <option value="">Category</option>
          {(categories.data ?? []).map(c => <option key={c.id} value={c.id}>{c.name}</option>)}
        </select>
        <input required placeholder="Product name" value={prodName} onChange={e => setProdName(e.target.value)} />
        <input type="number" step="0.01" min="0" required placeholder="Price" value={prodPrice} onChange={e => setProdPrice(e.target.value)} />
        <input type="number" min="0" required placeholder="Stock" value={prodStock} onChange={e => setProdStock(e.target.value)} />
        <button className="primary" disabled={busy || !prodCatId}>Add product</button>
      </form>
      </>}

      <section className="panel stack">
        <h3>Products & Cart</h3>
        <DataTable
          rows={products.isError ? [] : products.data ?? []}
          columns={[
            { label: "Category", value: r => r.category?.name ?? "-" },
            { label: "Product", value: r => r.name },
            { label: "Price", value: r => money(r.sellingPrice) },
            { label: "Stock", value: r => String(r.stockQuantity) },
            { label: "Availability", value: r => !isAvailable(r) ? "Unavailable" : r.stockQuantity > 0 ? "Available" : "Out of stock" },
          ]}
          actions={r => (
            <span className="row">
              <input aria-label={`Quantity for ${r.name}`} type="number" min="0" max={r.stockQuantity} step="1"
                disabled={!!pending || busy || ((!isAvailable(r) || r.stockQuantity === 0) && !cart[r.id])}
                value={cart[r.id] ?? 0} onChange={e => setCart(c => ({ ...c, [r.id]: Number(e.target.value) }))} style={{ width: 64 }} />
              {canManage && <button className="secondary" disabled={busy || !!pending} onClick={() => void restock(r.id, r.name)}>Restock</button>}
            </span>
          )}
        />
        {products.isSuccess && products.data.length === 0 && <p>No POS products have been added.</p>}
        {items.length > 0 && <div className="stack">
          <h4>Cart</h4>
          {items.map(item => {
            const line = quote.data?.items.find(row => row.productId === item.productId);
            const name = products.data?.find(row => row.id === item.productId)?.name ?? line?.productName ?? "Product";
            return <div className="row" key={item.productId}>
              <span>{name} × {item.quantity}{line && !quote.isError ? ` · ${money(line.lineTotal)}` : ""}</span>
              <button aria-label={`Remove ${name}`} className="secondary" disabled={busy || !!pending}
                onClick={() => setCart(current => ({ ...current, [item.productId]: 0 }))}>Remove</button>
            </div>;
          })}
          {invalidItem && !pending && <p role="alert">Choose a whole quantity within the available stock or remove the unavailable item.</p>}
          {quote.isFetching && <p role="status">Checking prices and stock…</p>}
          {quote.isError && !pending && <div role="alert">
            {readApiError(quote.error).message} <button className="secondary" onClick={() => void refresh()}>Refresh stock and prices</button>
          </div>}
          {pending ? <p role="status">Awaiting confirmation for {money(pending.expectedTotal)}.</p>
            : quote.isSuccess && !invalidItem && <strong>Order total {money(quote.data.totalAmount)}</strong>}
        </div>}
        <div className="row">
          <select aria-label="Customer" disabled={busy || !!pending} value={customerId} onChange={e => setCustomerId(e.target.value)}>
            <option value="">Walk-in customer</option>
            {data?.members.filter(member => !member.banned).map(member => <option key={member.id} value={member.id}>{member.name}</option>)}
          </select>
          <label>Payment received via <select aria-label="Payment method" disabled={busy || !!pending} value={payMethod} onChange={e => setPayMethod(e.target.value)}>
            <option value="CASH">Cash</option>
            <option value="UPI">UPI</option>
            <option value="CARD">Card</option>
          </select></label>
          <button className="primary" disabled={busy || (!pending && (!items.length || !quote.isSuccess || quote.isFetching || !!invalidItem || products.isError))}
            onClick={() => void submitOrder()}>{pending && !busy ? "Retry POS order" : "Create POS order"}</button>
        </div>
      </section>

      <section className="panel stack">
        <h3>Order history</h3>
        {orders.isSuccess && orders.data.length === 0 && <p>No POS orders recorded.</p>}
        <DataTable
          rows={orders.isError ? [] : orders.data ?? []}
          columns={[
            { label: "Order #", value: r => r.orderNumber },
            { label: "Date", value: r => new Date(r.createdAtUtc).toLocaleString() },
            { label: "Customer", value: r => r.customer?.name ?? (r.customerId ? data?.members.find(member => member.id === r.customerId)?.name ?? "Unavailable" : "Walk-in") },
            { label: "Items", value: r => r.items.map(i => `${i.productNameSnapshot} × ${i.quantity} at ${money(i.unitPriceSnapshot)} = ${money(i.lineTotal)}`).join(", ") },
            { label: "Total", value: r => money(r.totalAmount) },
            { label: "Method", value: r => r.paymentMethod },
            { label: "Status", value: r => r.paymentStatus === "CANCELLED" ? `CANCELLED (${r.cancellationReason ?? ""})` : r.paymentStatus },
          ]}
          actions={canManage ? r => r.paymentStatus === "PAID" ? <button className="secondary" disabled={busy || !!pending} onClick={() => void cancelOrder(r.id)}>Cancel</button> : null : undefined}
        />
      </section>

      <section className="panel stack">
        <h3>Stock movement history</h3>
        <DataTable
          rows={movements.isError ? [] : movements.data ?? []}
          columns={[
            { label: "Time", value: r => new Date(r.occurredAtUtc).toLocaleString() },
            { label: "Product", value: r => r.product?.name ?? "-" },
            { label: "Type", value: r => r.movementType },
            { label: "Delta", value: r => String(r.quantityDelta) },
            { label: "Order reference", value: r => r.referenceId && (r.movementType === "SALE" || r.movementType === "REVERSAL")
              ? orderNumbers.get(r.referenceId) ?? r.referenceId : "—" },
            { label: "Reason", value: r => r.movementType === "REVERSAL" ? `Order cancellation · ${r.reason}` : r.reason },
          ]}
        />
      </section>
    </div>
  );
}
