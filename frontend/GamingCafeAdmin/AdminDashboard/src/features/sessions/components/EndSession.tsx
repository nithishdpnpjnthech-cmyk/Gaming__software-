import { useState } from "react";
import { create } from "zustand";
import { useQueryClient } from "@tanstack/react-query";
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
  const [busy, setBusy] = useState(false);
  const [error, setError] = useState("");
  async function confirm() {
    if (busy) return;
    setBusy(true); setError("");
    let completed = 0;
    try {
      for (const id of ids) { await apiClient.post(`/sessions/${id}/end`); completed++; }
      close();
    } catch {
      setError(`Could not end all selected sessions. ${completed} of ${ids.length} ended; refresh before retrying.`);
    } finally {
      setBusy(false);
      void cache.invalidateQueries({ queryKey: ["cafe"] });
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
