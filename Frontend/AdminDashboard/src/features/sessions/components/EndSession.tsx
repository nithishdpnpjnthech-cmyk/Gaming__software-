import { useRef, useState } from "react";
import { create } from "zustand";
import { useQueryClient } from "@tanstack/react-query";
import { readApiError } from "../../../../../src/services/api-error";
import { verifySessionAction } from "../../../../../src/services/session-actions";
import { apiClient } from "../../../../../src/services/api";
import { Modal } from "../../../../../shared-ui/src/ui";
import { ReceiptDialog, type Receipt } from "../../../../../shared-ui/src/ReceiptDialog";
import type { Cafe } from "../../../types";

interface CheckoutState {
  ids: string[];
  receipts: Receipt[];
  open: (ids: string[]) => void;
  close: () => void;
  show: (receipts: Receipt[]) => void;
}
export const useSessionCheckout = create<CheckoutState>((set) => ({
  ids: [], receipts: [], open: (ids) => set({ ids, receipts: [] }),
  close: () => set({ ids: [], receipts: [] }), show: (receipts) => set({ ids: [], receipts }),
}));

function Checkout({ ids, close }: { ids: string[]; close: () => void }) {
  const cache = useQueryClient();
  const show = useSessionCheckout(s => s.show);
  const [busy, setBusy] = useState(false);
  const submitting = useRef(false);
  const ended = useRef(new Set<string>());
  const [error, setError] = useState("");
  async function confirm() {
    if (submitting.current) return;
    submitting.current = true;
    setBusy(true); setError("");
    try {
      const pending = ids.filter(id => !ended.current.has(id));
      await Promise.all(pending.map(id => verifySessionAction(id, "end")));
      for (const id of pending) {
        if (pending.length > 1) await verifySessionAction(id, "end");
        await apiClient.post(`/sessions/${id}/end`);
        ended.current.add(id);
      }
      const receiptResults = await Promise.all(
        Array.from(ended.current).map(async (id): Promise<Receipt | null> => {
          try {
            const { data } = await apiClient.get<{
              receiptNumber: string;
              customerName: string;
              stationCode?: string | null;
              issuedAtUtc: string;
              subtotal: number;
              discountAmount: number;
              taxAmount: number;
              totalAmount: number;
              lines: { label: string; quantity: number; lineTotal: number }[];
              payments: { method: string; amount: number }[];
            }>(`/sessions/${id}/receipt`);
            return {
              id: data.receiptNumber,
              name: data.customerName,
              station: data.stationCode ?? undefined,
              time: Date.parse(data.issuedAtUtc) || Date.now(),
              subtotal: data.subtotal,
              discount: data.discountAmount,
              tax: data.taxAmount,
              total: data.totalAmount,
              lines: data.lines.map(l => ({ label: l.quantity > 1 ? `${l.label} x${l.quantity}` : l.label, amount: l.lineTotal })),
              payments: data.payments.map(p => ({ method: p.method, amount: p.amount })),
            };
          } catch {
            return null;
          }
        })
      );
      const loaded = receiptResults.filter((r): r is Receipt => r !== null);
      if (loaded.length > 0) show(loaded);
      else close();
    } catch (error) {
      setError(`${readApiError(error).message} ${ended.current.size} of ${ids.length} ended.`);
    } finally {
      submitting.current = false;
      setBusy(false);
      void cache.invalidateQueries({ queryKey: ["cafe"] });
      void cache.invalidateQueries({ queryKey: ["session-manager"] });
    }
  }
  return <Modal title="End session" open onOpen={open => { if (!open && !busy) close(); }}>
    <div className="stack">
      <p>The server will end {ids.length} session{ids.length === 1 ? "" : "s"} and lock the associated station. Review invoices and record payments on the Billing page.</p>
      {error && <p role="alert">{error}</p>}
      <div className="row"><button className="primary" disabled={busy} onClick={() => void confirm()}>{busy ? "Ending…" : "Confirm and end"}</button><button className="secondary" disabled={busy} onClick={close}>Cancel</button></div>
    </div>
  </Modal>;
}
export function SessionCheckout({ data }: { data: Cafe }) {
  const { ids, receipts, close } = useSessionCheckout();
  if (receipts.length) return <ReceiptDialog business={data.settings.business} receipts={receipts} close={close} />;
  return ids.length ? <Checkout key={ids.join()} ids={ids} close={close} /> : null;
}
