import { ReceiptShare } from "../../../../../shared-ui/src/ReceiptShare";
import { BrandLogo } from "../../../../../shared-ui/src/BrandLogo";
import { useState } from "react";
import {
  ChartCard,
  DataTable,
  EmptyState,
  FormField,
  Modal,
  PageHeading,
  Tabs,
  money,
} from "../../../../../shared-ui/src/ui";
import { useCafeUpdate } from "../../../services/cafe";
import type { Cafe, Invoice } from "../../../types";
const methods = ["Cash", "UPI", "Card", "Wallet"];
const round = (n: number) => Math.round(n * 100) / 100;
export function Billing({ data }: { data: Cafe }) {
  const [cart, setCart] = useState<Invoice["lines"]>([]);
  const [name, setName] = useState("Guest");
  const [member, setMember] = useState("");
  const [coupon, setCoupon] = useState("");
  const [method, setMethod] = useState("Cash");
  const [second, setSecond] = useState("UPI");
  const [split, setSplit] = useState(false);
  const [first, setFirst] = useState(0);
  const [receipt, setReceipt] = useState<Invoice | null>(null);
  const { save, busy } = useCafeUpdate();
  const subtotal = cart.reduce((sum, l) => sum + l.amount, 0);
  const valid =
    !!coupon &&
    coupon.trim().toUpperCase() === data.settings.coupon.toUpperCase();
  const discount = valid ? round((subtotal * data.settings.discount) / 100) : 0;
  const tax = round(((subtotal - discount) * data.settings.tax) / 100);
  const total = round(subtotal - discount + tax);
  function checkout() {
    const payments = split
      ? [
          { method, amount: first },
          { method: second, amount: round(total - first) },
        ]
      : [{ method, amount: total }];
    const wallet = round(
      payments
        .filter((p) => p.method === "Wallet")
        .reduce((sum, p) => sum + p.amount, 0),
    );
    const selected = data.members.find((m) => m.id === member);
    const invoice = {
      id: "INV-" + crypto.randomUUID().slice(0, 8).toUpperCase(),
      name: selected?.name ?? (name.trim() || "Guest"),
      lines: cart,
      subtotal,
      tax,
      discount,
      total,
      payments,
      time: Date.now(),
    };
    save(
      (d) => {
        if (!cart.length || total <= 0)
          throw new Error("Add an item to the sale.");
        if (split && (!Number.isFinite(first) || first <= 0 || first >= total))
          throw new Error("Enter a first payment smaller than the total.");
        if (wallet) {
          const account = d.members.find((m) => m.id === member && !m.banned);
          if (!account || account.wallet < wallet)
            throw new Error("Select a member with sufficient wallet balance.");
          account.wallet = round(account.wallet - wallet);
        }
        d.invoices.unshift(invoice);
      },
      "Payment recorded",
      () => {
        setReceipt(invoice);
        setCart([]);
        setCoupon("");
        setFirst(0);
      },
    );
  }
  return (
    <>
      <PageHeading
        title="Billing & POS"
        description="Sell play packages, apply discounts, and issue receipts."
      />
      <Tabs
        items={[
          {
            label: "Checkout",
            content: (
              <div className="two">
                <ChartCard title="Rate plans">
                  <div className="grid">
                    {data.plans.map((plan) => (
                      <button
                        className="panel station"
                        key={plan.id}
                        onClick={() =>
                          setCart([
                            ...cart,
                            { label: plan.name, amount: plan.price },
                          ])
                        }
                      >
                        <strong>{plan.name}</strong>
                        <small>{plan.minutes} minutes</small>
                        <span className="accent">{money(plan.price)}</span>
                      </button>
                    ))}
                  </div>
                  <h3>Session charges</h3>
                  <select
                    aria-label="Add session charge"
                    value=""
                    onChange={(e) => {
                      const s = data.sessions.find(
                        (r) => r.id === e.target.value,
                      );
                      if (s)
                        setCart([...cart, { label: s.id, amount: s.amount }]);
                    }}
                  >
                    <option value="">Add completed postpaid session</option>
                    {data.sessions
                      .filter(
                        (s) =>
                          s.state === "Ended" &&
                          s.mode === "Postpaid" &&
                          !cart.some((l) => l.label === s.id) &&
                          !data.invoices.some((i) =>
                            i.lines.some((l) => l.label === s.id),
                          ),
                      )
                      .map((s) => (
                        <option key={s.id} value={s.id}>
                          {s.id} · {money(s.amount)}
                        </option>
                      ))}
                  </select>
                </ChartCard>
                <ChartCard title="Current sale">
                  {cart.length ? (
                    cart.map((line, index) => (
                      <div className="row spread" key={index}>
                        <span>{line.label}</span>
                        <span>
                          {money(line.amount)}{" "}
                          <button
                            className="secondary"
                            aria-label={"Remove " + line.label}
                            onClick={() =>
                              setCart(cart.filter((_, i) => i !== index))
                            }
                          >
                            Remove
                          </button>
                        </span>
                      </div>
                    ))
                  ) : (
                    <EmptyState
                      title="Cart is empty"
                      detail="Select a plan or session charge."
                    />
                  )}
                  <FormField label="Customer type">
                    <select
                      value={member}
                      onChange={(e) => setMember(e.target.value)}
                    >
                      <option value="">Guest</option>
                      {data.members
                        .filter((m) => !m.banned)
                        .map((m) => (
                          <option key={m.id} value={m.id}>
                            {m.name} · {m.id}
                          </option>
                        ))}
                    </select>
                  </FormField>
                  {!member && (
                    <FormField label="Customer name">
                      <input
                        value={name}
                        onChange={(e) => setName(e.target.value)}
                      />
                    </FormField>
                  )}
                  <FormField
                    label="Coupon"
                    error={
                      coupon && !valid ? "Coupon is unavailable." : undefined
                    }
                  >
                    <input
                      value={coupon}
                      onChange={(e) => setCoupon(e.target.value)}
                      placeholder={data.settings.coupon}
                    />
                  </FormField>
                  <div className="row spread">
                    <span>Discount</span>
                    {money(discount)}
                  </div>
                  <div className="row spread">
                    <span>Tax ({data.settings.tax}%)</span>
                    {money(tax)}
                  </div>
                  <div className="row spread">
                    <strong>Total</strong>
                    <strong>{money(total)}</strong>
                  </div>
                  <FormField label="Payment method">
                    <select
                      value={method}
                      onChange={(e) => setMethod(e.target.value)}
                    >
                      {methods.map((m) => (
                        <option key={m}>{m}</option>
                      ))}
                    </select>
                  </FormField>
                  <label className="row">
                    <input
                      type="checkbox"
                      checked={split}
                      onChange={(e) => setSplit(e.target.checked)}
                    />
                    Split bill
                  </label>
                  {split && (
                    <div className="two">
                      <FormField label="First payment">
                        <input
                          type="number"
                          min=".01"
                          step=".01"
                          value={first}
                          onChange={(e) =>
                            setFirst(e.target.valueAsNumber || 0)
                          }
                        />
                      </FormField>
                      <FormField label="Second method">
                        <select
                          value={second}
                          onChange={(e) => setSecond(e.target.value)}
                        >
                          {methods.map((m) => (
                            <option key={m}>{m}</option>
                          ))}
                        </select>
                      </FormField>
                    </div>
                  )}
                  <button
                    className="primary"
                    disabled={!cart.length || busy}
                    onClick={checkout}
                  >
                    Record payment
                  </button>
                </ChartCard>
              </div>
            ),
          },
          {
            label: "Receipts",
            content: (
              <DataTable
                rows={data.invoices}
                columns={[
                  { label: "Receipt", value: (r) => r.id },
                  { label: "Customer", value: (r) => r.name },
                  {
                    label: "Total",
                    value: (r) => r.total,
                    render: (r) => money(r.total),
                  },
                  {
                    label: "Paid at",
                    value: (r) => r.time,
                    render: (r) => new Date(r.time).toLocaleString("en-IN"),
                  },
                ]}
                actions={(r) => (
                  <button className="secondary" onClick={() => setReceipt(r)}>
                    View receipt
                  </button>
                )}
              />
            ),
          },
        ]}
      />
      <Modal
        title="Sales receipt"
        open={!!receipt}
        onOpen={(open) => {
          if (!open) setReceipt(null);
        }}
      >
        {receipt && (
          <>
            <div className="print-area thermal-receipt stack">
              <BrandLogo showText />
              <h2>{data.settings.business}</h2>
              <p>
                {receipt.id} · {new Date(receipt.time).toLocaleString("en-IN")}
              </p>
              <p>Customer {receipt.name}</p>
              {receipt.lines.map((l, i) => (
                <div className="row spread" key={i}>
                  <span>{l.label}</span>
                  {money(l.amount)}
                </div>
              ))}
              <div className="row spread">
                <span>Subtotal</span>
                {money(receipt.subtotal)}
              </div>
              <div className="row spread">
                <span>Discount</span>
                {money(receipt.discount)}
              </div>
              <div className="row spread">
                <span>Tax</span>
                {money(receipt.tax)}
              </div>
              <div className="row spread">
                <strong>Total</strong>
                <strong>{money(receipt.total)}</strong>
              </div>
              {receipt.payments.map((p, i) => (
                <div className="row spread" key={i}>
                  <span>{p.method}</span>
                  {money(p.amount)}
                </div>
              ))}
            </div>
            <div className="row">
              <button className="primary" onClick={() => window.print()}>
                Print receipt
              </button>
              <ReceiptShare id={receipt.id} />
            </div>
          </>
        )}
      </Modal>
    </>
  );
}
