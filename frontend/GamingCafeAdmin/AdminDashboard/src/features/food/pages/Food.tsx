import { useState, type FormEvent } from "react";
import { useQuery, useQueryClient } from "@tanstack/react-query";
import { DataTable, PageHeading, money } from "../../../../../shared-ui/src/ui";
import { posApi } from "../../../services/modulesApi";
import { readApiError } from "../../../../../src/services/api-error";

export function Food() {
  const cache = useQueryClient();
  const categories = useQuery({ queryKey: ["pos-categories"], queryFn: posApi.categories });
  const products = useQuery({ queryKey: ["pos-products"], queryFn: posApi.products });
  const orders = useQuery({ queryKey: ["pos-orders"], queryFn: posApi.orders });
  const movements = useQuery({ queryKey: ["pos-movements"], queryFn: () => posApi.movements() });

  const [catName, setCatName] = useState("");
  const [prodCatId, setProdCatId] = useState("");
  const [prodName, setProdName] = useState("");
  const [prodPrice, setProdPrice] = useState("");
  const [prodStock, setProdStock] = useState("10");
  const [cart, setCart] = useState<Record<string, number>>({});
  const [payMethod, setPayMethod] = useState("CASH");
  const [busy, setBusy] = useState(false);
  const [message, setMessage] = useState("");

  async function refresh() {
    await Promise.all([
      cache.invalidateQueries({ queryKey: ["pos-categories"] }),
      cache.invalidateQueries({ queryKey: ["pos-products"] }),
      cache.invalidateQueries({ queryKey: ["pos-orders"] }),
      cache.invalidateQueries({ queryKey: ["pos-movements"] }),
    ]);
  }

  async function addCategory(e: FormEvent) {
    e.preventDefault();
    setBusy(true); setMessage("");
    try {
      const created = await posApi.createCategory(catName.trim());
      setCatName(""); setProdCatId(created.id);
      await refresh();
      setMessage("POS category created.");
    } catch (err) { setMessage(readApiError(err).message || "Could not create category."); }
    finally { setBusy(false); }
  }

  async function addProduct(e: FormEvent) {
    e.preventDefault();
    setBusy(true); setMessage("");
    try {
      await posApi.createProduct({
        categoryId: prodCatId, name: prodName, sellingPrice: Number(prodPrice), stockQuantity: Number(prodStock), isAvailable: true,
      });
      setProdName(""); setProdPrice("");
      await refresh();
      setMessage("Product added.");
    } catch (err) { setMessage(readApiError(err).message || "Could not add product."); }
    finally { setBusy(false); }
  }

  async function restock(id: string, name: string, price: number, isAvailable: boolean) {
    const raw = window.prompt(`Restock quantity to add for ${name}:`, "10");
    const delta = Number(raw);
    if (!Number.isInteger(delta) || delta === 0) return;
    setBusy(true); setMessage("");
    try {
      await posApi.updateProduct(id, { name, sellingPrice: price, isAvailable, restockDelta: delta, reason: "Manual restock" });
      await refresh();
      setMessage("Inventory updated.");
    } catch (err) { setMessage(readApiError(err).message || "Could not update stock."); }
    finally { setBusy(false); }
  }

  async function submitOrder() {
    const items = Object.entries(cart).filter(([, q]) => q > 0).map(([productId, quantity]) => ({ productId, quantity }));
    if (items.length === 0) return;
    setBusy(true); setMessage("");
    try {
      const order = await posApi.createOrder({ items, paymentMethod: payMethod });
      setCart({});
      await refresh();
      setMessage(`Order ${order.orderNumber} recorded (${money(order.totalAmount)}).`);
    } catch (err) { setMessage(readApiError(err).message || "Could not complete POS order."); }
    finally { setBusy(false); }
  }

  async function cancelOrder(id: string) {
    const reason = window.prompt("Cancellation reason:");
    if (!reason?.trim()) return;
    setBusy(true); setMessage("");
    try {
      await posApi.cancelOrder(id, reason.trim());
      await refresh();
      setMessage("Order cancelled and stock restored.");
    } catch (err) { setMessage(readApiError(err).message || "Could not cancel order."); }
    finally { setBusy(false); }
  }

  return (
    <div className="stack">
      <PageHeading title="Food & POS" description="Transactional product catalog, inventory stock movements, POS orders, and receipts." />
      {message && <p role="status">{message}</p>}
      {(products.isError || orders.isError) && <p role="alert">Could not load POS data from the server.</p>}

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

      <section className="panel stack">
        <h3>Products & Cart</h3>
        <DataTable
          rows={products.data ?? []}
          columns={[
            { label: "Category", value: r => r.category?.name ?? "-" },
            { label: "Product", value: r => r.name },
            { label: "Price", value: r => money(r.sellingPrice) },
            { label: "Stock", value: r => String(r.stockQuantity) },
          ]}
          actions={r => (
            <span className="row">
              <input type="number" min="0" max={r.stockQuantity} value={cart[r.id] ?? 0} onChange={e => setCart(c => ({ ...c, [r.id]: Number(e.target.value) || 0 }))} style={{ width: 64 }} />
              <button className="secondary" disabled={busy} onClick={() => void restock(r.id, r.name, r.sellingPrice, r.isAvailable)}>Restock</button>
            </span>
          )}
        />
        <div className="row">
          <select value={payMethod} onChange={e => setPayMethod(e.target.value)}>
            <option value="CASH">Cash</option>
            <option value="UPI">UPI</option>
            <option value="CARD">Card</option>
          </select>
          <button className="primary" disabled={busy || Object.values(cart).every(q => q <= 0)} onClick={() => void submitOrder()}>Create POS order</button>
        </div>
      </section>

      <section className="panel stack">
        <h3>Orders & Receipts</h3>
        <DataTable
          rows={orders.data ?? []}
          columns={[
            { label: "Order #", value: r => r.orderNumber },
            { label: "Items", value: r => r.items.map(i => `${i.productNameSnapshot} ×${i.quantity}`).join(", ") },
            { label: "Total", value: r => money(r.totalAmount) },
            { label: "Method", value: r => r.paymentMethod },
            { label: "Status", value: r => r.paymentStatus === "CANCELLED" ? `CANCELLED (${r.cancellationReason ?? ""})` : r.paymentStatus },
          ]}
          actions={r => r.paymentStatus === "PAID" ? <button className="secondary" disabled={busy} onClick={() => void cancelOrder(r.id)}>Cancel</button> : null}
        />
      </section>

      <section className="panel stack">
        <h3>Stock movement history</h3>
        <DataTable
          rows={movements.data ?? []}
          columns={[
            { label: "Time", value: r => new Date(r.occurredAtUtc).toLocaleString() },
            { label: "Product", value: r => r.product?.name ?? "-" },
            { label: "Type", value: r => r.movementType },
            { label: "Delta", value: r => String(r.quantityDelta) },
            { label: "Reason", value: r => r.reason },
          ]}
        />
      </section>
    </div>
  );
}
