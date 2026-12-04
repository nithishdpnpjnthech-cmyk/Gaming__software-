import { useState, type FormEvent } from "react";
import { useQuery, useQueryClient } from "@tanstack/react-query";
import { DataTable, PageHeading, StatCard, money } from "../../../../shared-ui/src/ui";
import { cashDrawerApi } from "../../services/modulesApi";
import { readApiError } from "../../../../src/services/api-error";

export function CashDrawer() {
  const cache = useQueryClient();
  const current = useQuery({ queryKey: ["cash-drawer-current"], queryFn: cashDrawerApi.current });
  const shifts = useQuery({ queryKey: ["cash-drawer-shifts"], queryFn: cashDrawerApi.shifts });
  const [openingBalance, setOpeningBalance] = useState("500");
  const [openNotes, setOpenNotes] = useState("");
  const [moveType, setMoveType] = useState<"ADDITION" | "WITHDRAWAL">("ADDITION");
  const [moveAmount, setMoveAmount] = useState("");
  const [moveReason, setMoveReason] = useState("");
  const [closingCash, setClosingCash] = useState("");
  const [closeNotes, setCloseNotes] = useState("");
  const [busy, setBusy] = useState(false);
  const [message, setMessage] = useState("");

  async function refresh() {
    await Promise.all([
      cache.invalidateQueries({ queryKey: ["cash-drawer-current"] }),
      cache.invalidateQueries({ queryKey: ["cash-drawer-shifts"] }),
    ]);
  }

  async function handleOpen(e: FormEvent) {
    e.preventDefault();
    setBusy(true); setMessage("");
    try {
      await cashDrawerApi.open(Number(openingBalance), openNotes || undefined);
      setOpenNotes("");
      await refresh();
      setMessage("Cash drawer shift opened.");
    } catch (err) { setMessage(readApiError(err).message || "Could not open cash drawer shift."); }
    finally { setBusy(false); }
  }

  async function handleMove(e: FormEvent) {
    e.preventDefault();
    if (!current.data) return;
    setBusy(true); setMessage("");
    try {
      await cashDrawerApi.move(current.data.id, moveType, Number(moveAmount), moveReason);
      setMoveAmount(""); setMoveReason("");
      await refresh();
      setMessage("Cash drawer movement recorded.");
    } catch (err) { setMessage(readApiError(err).message || "Could not record movement."); }
    finally { setBusy(false); }
  }

  async function handleClose(e: FormEvent) {
    e.preventDefault();
    if (!current.data) return;
    setBusy(true); setMessage("");
    try {
      await cashDrawerApi.close(current.data.id, Number(closingCash), closeNotes || undefined);
      setClosingCash(""); setCloseNotes("");
      await refresh();
      setMessage("Cash drawer shift closed and reconciled.");
    } catch (err) { setMessage(readApiError(err).message || "Could not close cash drawer shift."); }
    finally { setBusy(false); }
  }

  const openShift = current.data;

  return (
    <div className="stack">
      <PageHeading title="Cash drawer" description="Server-backed cashier shift opening, cash movements, and closing reconciliation." />
      {message && <p role="status">{message}</p>}
      {(current.isError || shifts.isError) && <p role="alert">Could not load cash drawer records from the server.</p>}

      {openShift ? (
        <div className="stack">
          <div className="grid">
            <StatCard label="Shift status" value={openShift.status} />
            <StatCard label="Opening balance" value={money(openShift.openingBalance)} />
            <StatCard label="Expected cash" value={money(openShift.expectedClosingCash)} />
            <StatCard label="Opened by" value={openShift.openedByUser?.username ?? "Staff"} />
          </div>

          <form className="panel row" onSubmit={handleMove}>
            <select aria-label="Movement type" value={moveType} onChange={e => setMoveType(e.target.value as "ADDITION" | "WITHDRAWAL")}>
              <option value="ADDITION">Cash addition</option>
              <option value="WITHDRAWAL">Cash withdrawal</option>
            </select>
            <input type="number" step="0.01" min="0.01" required placeholder="Amount" value={moveAmount} onChange={e => setMoveAmount(e.target.value)} />
            <input required placeholder="Reason" value={moveReason} onChange={e => setMoveReason(e.target.value)} />
            <button className="secondary" disabled={busy}>Record movement</button>
          </form>

          <form className="panel row" onSubmit={handleClose}>
            <input type="number" step="0.01" min="0" required placeholder="Actual counted cash" value={closingCash} onChange={e => setClosingCash(e.target.value)} />
            <input placeholder="Closing notes (optional)" value={closeNotes} onChange={e => setCloseNotes(e.target.value)} />
            <button className="primary" disabled={busy}>Close shift</button>
          </form>
        </div>
      ) : (
        <form className="panel row" onSubmit={handleOpen}>
          <input type="number" step="0.01" min="0" required placeholder="Opening float" value={openingBalance} onChange={e => setOpeningBalance(e.target.value)} />
          <input placeholder="Shift notes (optional)" value={openNotes} onChange={e => setOpenNotes(e.target.value)} />
          <button className="primary" disabled={busy}>Open shift</button>
        </form>
      )}

      <DataTable
        rows={shifts.data ?? []}
        columns={[
          { label: "Opened", value: r => new Date(r.openedAtUtc).toLocaleString() },
          { label: "Status", value: r => r.status },
          { label: "Opening", value: r => money(r.openingBalance) },
          { label: "Expected", value: r => money(r.expectedClosingCash) },
          { label: "Actual", value: r => r.actualClosingCash == null ? "-" : money(r.actualClosingCash) },
          { label: "Discrepancy", value: r => r.discrepancy == null ? "-" : money(r.discrepancy) },
        ]}
      />
    </div>
  );
}
