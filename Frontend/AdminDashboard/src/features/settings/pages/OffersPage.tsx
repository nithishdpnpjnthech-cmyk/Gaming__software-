import { useState, type FormEvent } from "react";
import { useQuery, useQueryClient } from "@tanstack/react-query";
import { DataTable, PageHeading } from "../../../../../shared-ui/src/ui";
import { offersApi } from "../../../services/modulesApi";
import { toLocalDateTimeInput } from "../../../services/localDateTime";
import { readApiError } from "../../../../../src/services/api-error";

export function OffersPage() {
  const cache = useQueryClient();
  const offers = useQuery({ queryKey: ["offers"], queryFn: offersApi.list });
  const [name, setName] = useState("");
  const [code, setCode] = useState("");
  const [discountType, setDiscountType] = useState<"PERCENTAGE" | "FIXED">("PERCENTAGE");
  const [discountValue, setDiscountValue] = useState("10");
  const [validFrom, setValidFrom] = useState(() => toLocalDateTimeInput(new Date()));
  const [validTo, setValidTo] = useState(() => toLocalDateTimeInput(new Date(Date.now() + 30 * 86400000)));
  const [busy, setBusy] = useState(false);
  const [message, setMessage] = useState("");

  async function create(e: FormEvent) {
    e.preventDefault();
    setBusy(true); setMessage("");
    try {
      await offersApi.create({
        name, code, discountType, discountValue: Number(discountValue),
        validFromUtc: new Date(validFrom).toISOString(),
        validToUtc: new Date(validTo).toISOString(),
      });
      setName(""); setCode("");
      await cache.invalidateQueries({ queryKey: ["offers"] });
      setMessage("Offer created.");
    } catch (err) { setMessage(readApiError(err).message || "Could not create offer."); }
    finally { setBusy(false); }
  }

  async function toggle(id: string, next: boolean) {
    setBusy(true); setMessage("");
    try {
      await offersApi.toggle(id, next);
      await cache.invalidateQueries({ queryKey: ["offers"] });
      setMessage(next ? "Offer enabled." : "Offer disabled.");
    } catch (err) { setMessage(readApiError(err).message || "Could not update offer status."); }
    finally { setBusy(false); }
  }

  return (
    <div className="stack">
      <PageHeading title="Offers & discounts" description="Configure percentage or fixed-amount offers validated on the backend." />
      {message && <p role="status">{message}</p>}
      {offers.isError && <p role="alert">Could not load offers from the server.</p>}

      <form className="panel row" onSubmit={create}>
        <input required placeholder="Offer name" value={name} onChange={e => setName(e.target.value)} />
        <input required placeholder="Code (e.g. WEEKEND15)" value={code} onChange={e => setCode(e.target.value.toUpperCase())} />
        <select value={discountType} onChange={e => setDiscountType(e.target.value as "PERCENTAGE" | "FIXED")}>
          <option value="PERCENTAGE">Percentage (%)</option>
          <option value="FIXED">Fixed amount</option>
        </select>
        <input type="number" step="0.01" min="0.01" required value={discountValue} onChange={e => setDiscountValue(e.target.value)} />
        <input type="datetime-local" required value={validFrom} onChange={e => setValidFrom(e.target.value)} />
        <input type="datetime-local" required value={validTo} onChange={e => setValidTo(e.target.value)} />
        <button className="primary" disabled={busy}>Create offer</button>
      </form>

      <DataTable
        rows={offers.data ?? []}
        columns={[
          { label: "Code", value: r => r.code },
          { label: "Name", value: r => r.name },
          { label: "Discount", value: r => r.discountType === "PERCENTAGE" ? `${r.discountValue}%` : r.discountValue.toFixed(2) },
          { label: "Valid", value: r => `${new Date(r.validFromUtc).toLocaleDateString()} – ${new Date(r.validToUtc).toLocaleDateString()}` },
          { label: "Status", value: r => r.isActive ? "Active" : "Disabled" },
        ]}
        actions={r => <button className="secondary" disabled={busy} onClick={() => void toggle(r.id, !r.isActive)}>{r.isActive ? "Disable" : "Enable"}</button>}
      />
    </div>
  );
}
