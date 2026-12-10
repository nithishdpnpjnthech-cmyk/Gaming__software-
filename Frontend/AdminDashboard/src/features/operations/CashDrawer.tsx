import { useRef, useState, type FormEvent } from "react";
import { useQuery, useQueryClient } from "@tanstack/react-query";
import { DataTable, PageHeading, StatCard, money } from "../../../../shared-ui/src/ui";
import { useAuth } from "../../../../shared-ui/src/store";
import { cashDrawerApi } from "../../services/modulesApi";
import { readApiError } from "../../../../src/services/api-error";

export function CashDrawer() {
  const cache = useQueryClient();
  const role = useAuth(s => s.user?.role);
  const canAdjust = role === "Owner" || role === "Manager";
  const inFlight = useRef(false);
  const current = useQuery({ queryKey: ["cash-drawer-current"], queryFn: cashDrawerApi.current });
  const shifts = useQuery({ queryKey: ["cash-drawer-shifts"], queryFn: cashDrawerApi.shifts });
  const reconciliation = useQuery({
    queryKey: ["cash-drawer-reconciliation"],
    queryFn: () => typeof cashDrawerApi.reconciliation === "function" ? cashDrawerApi.reconciliation() : Promise.resolve(null),
  });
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
      cache.invalidateQueries({ queryKey: ["cash-drawer-reconciliation"] }),
    ]);
  }

  async function handleOpen(e: FormEvent) {
    e.preventDefault();
    if (inFlight.current) return;
    inFlight.current = true;
    setBusy(true); setMessage("");
    try {
      await cashDrawerApi.open(Number(openingBalance), openNotes || undefined);
      setOpenNotes("");
      await refresh();
      setMessage("Cash drawer shift opened.");
    } catch (err) { setMessage(readApiError(err).message || "Could not open cash drawer shift."); }
    finally { inFlight.current = false; setBusy(false); }
  }

  async function handleMove(e: FormEvent) {
    e.preventDefault();
    if (!current.data || !canAdjust || inFlight.current) return;
    inFlight.current = true;
    setBusy(true); setMessage("");
    try {
      await cashDrawerApi.move(current.data.id, moveType, Number(moveAmount), moveReason);
      setMoveAmount(""); setMoveReason("");
      await refresh();
      setMessage("Cash drawer movement recorded.");
    } catch (err) { setMessage(readApiError(err).message || "Could not record movement."); }
    finally { inFlight.current = false; setBusy(false); }
  }

  async function handleClose(e: FormEvent) {
    e.preventDefault();
    if (!current.data || inFlight.current) return;
    const counted = Number(closingCash);
    if (!window.confirm(`Close current cash drawer shift with counted cash ${money(counted)}?`)) return;
    inFlight.current = true;
    setBusy(true); setMessage("");
    try {
      await cashDrawerApi.close(current.data.id, counted, closeNotes || undefined);
      setClosingCash(""); setCloseNotes("");
      await refresh();
      setMessage("Cash drawer shift closed and reconciled.");
    } catch (err) { setMessage(readApiError(err).message || "Could not close cash drawer shift."); }
    finally { inFlight.current = false; setBusy(false); }
  }

  const openShift = current.data;
  const recon = reconciliation.data;
  const activeRecon = recon?.activeShift;

  return (
    <div className="stack">
      <PageHeading title="Cash drawer" description="Server-backed cashier shift opening, cash movements, and daily cash reconciliation." />
      {message && <p role="status">{message}</p>}
      {(current.isError || shifts.isError) && <p role="alert">Could not load cash drawer records from the server.</p>}

      {recon && (
        <div className="grid">
          <StatCard label="Today cash received" value={money(recon.totalCashReceived)} />
          <StatCard label="Today cash refunds" value={money(recon.totalCashRefunded)} />
          <StatCard label="Today expected net cash" value={money(recon.expectedNetCash)} />
          <StatCard label="Shifts today" value={`${recon.closedShiftsCount} closed / ${recon.openShiftsCount} open`} />
        </div>
      )}

      {openShift ? (
        <div className="stack">
          <div className="grid">
            <StatCard label="Shift status" value={openShift.status} />
            <StatCard label="Opening balance" value={money(activeRecon?.openingBalance ?? openShift.openingBalance)} />
            <StatCard label="Shift cash received" value={money(activeRecon?.cashReceived ?? 0)} />
            <StatCard label="Shift cash refunds" value={money(activeRecon?.cashRefunded ?? 0)} />
            <StatCard label="Expected cash" value={money(activeRecon?.expectedClosingCash ?? openShift.expectedClosingCash)} />
            <StatCard label="Opened by" value={openShift.openedByUser?.username ?? "Staff"} />
          </div>

          {canAdjust ? (
            <form className="panel row" onSubmit={handleMove}>
              <select aria-label="Movement type" value={moveType} onChange={e => setMoveType(e.target.value as "ADDITION" | "WITHDRAWAL")}>
                <option value="ADDITION">Cash addition</option>
                <option value="WITHDRAWAL">Cash withdrawal</option>
              </select>
              <input type="number" step="0.01" min="0.01" required placeholder="Amount" value={moveAmount} onChange={e => setMoveAmount(e.target.value)} />
              <input required placeholder="Reason" value={moveReason} onChange={e => setMoveReason(e.target.value)} />
              <button className="secondary" disabled={busy}>Record movement</button>
            </form>
          ) : (
            <p className="text-xs text-slate-400">Cash adjustments (additions/withdrawals) require Manager or Owner authorization.</p>
          )}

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
