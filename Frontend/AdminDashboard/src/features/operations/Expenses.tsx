import { useState, type FormEvent } from "react";
import { useQuery, useQueryClient } from "@tanstack/react-query";
import { DataTable, PageHeading, StatCard, money } from "../../../../shared-ui/src/ui";
import { expensesApi } from "../../services/modulesApi";
import { readApiError } from "../../../../src/services/api-error";
import { endOfDayUtc } from "../../../../src/services/date-range";

export function Expenses() {
  const cache = useQueryClient();
  const [fromDate, setFromDate] = useState("");
  const [toDate, setToDate] = useState("");
  const categories = useQuery({ queryKey: ["expense-categories"], queryFn: expensesApi.categories });
  const expenses = useQuery({
    queryKey: ["expenses", fromDate, toDate],
    queryFn: () => expensesApi.list(fromDate ? new Date(fromDate).toISOString() : undefined, toDate ? new Date(endOfDayUtc(toDate)).toISOString() : undefined),
  });

  const [catName, setCatName] = useState("");
  const [categoryId, setCategoryId] = useState("");
  const [amount, setAmount] = useState("");
  const [description, setDescription] = useState("");
  const [busy, setBusy] = useState(false);
  const [message, setMessage] = useState("");

  async function refresh() {
    await Promise.all([
      cache.invalidateQueries({ queryKey: ["expense-categories"] }),
      cache.invalidateQueries({ queryKey: ["expenses"] }),
    ]);
  }

  async function addCategory(e: FormEvent) {
    e.preventDefault();
    if (!catName.trim()) return;
    setBusy(true); setMessage("");
    try {
      const created = await expensesApi.createCategory(catName.trim());
      setCatName(""); setCategoryId(created.id);
      await refresh();
      setMessage("Expense category created.");
    } catch (err) { setMessage(readApiError(err).message || "Could not create category."); }
    finally { setBusy(false); }
  }

  async function addExpense(e: FormEvent) {
    e.preventDefault();
    setBusy(true); setMessage("");
    try {
      await expensesApi.create({ categoryId, amount: Number(amount), description });
      setAmount(""); setDescription("");
      await refresh();
      setMessage("Expense recorded.");
    } catch (err) { setMessage(readApiError(err).message || "Could not record expense."); }
    finally { setBusy(false); }
  }

  async function reverseExpense(id: string) {
    const reason = window.prompt("Enter reversal reason:");
    if (!reason?.trim()) return;
    setBusy(true); setMessage("");
    try {
      await expensesApi.reverse(id, reason.trim());
      await refresh();
      setMessage("Expense reversed.");
    } catch (err) { setMessage(readApiError(err).message || "Could not reverse expense."); }
    finally { setBusy(false); }
  }

  const rows = expenses.data ?? [];
  const activeTotal = rows.filter(r => r.status === "RECORDED").reduce((s, r) => s + r.amount, 0);

  return (
    <div className="stack">
      <PageHeading title="Expenses" description="PostgreSQL-backed expense categories, operating costs, and authorized reversals." />
      {message && <p role="status">{message}</p>}
      {(categories.isError || expenses.isError) && <p role="alert">Failed to load expenses from the server.</p>}

      <div className="grid">
        <StatCard label="Recorded expenses (filtered)" value={money(activeTotal)} />
        <StatCard label="Entries shown" value={String(rows.length)} />
      </div>

      <form className="panel row" onSubmit={addCategory}>
        <input required placeholder="New category (e.g. Electricity)" value={catName} onChange={e => setCatName(e.target.value)} />
        <button className="secondary" disabled={busy}>Add category</button>
      </form>

      <form className="panel row" onSubmit={addExpense}>
        <select required aria-label="Expense category" value={categoryId} onChange={e => setCategoryId(e.target.value)}>
          <option value="">Select category</option>
          {(categories.data ?? []).map(c => <option key={c.id} value={c.id}>{c.name}</option>)}
        </select>
        <input type="number" step="0.01" min="0.01" required placeholder="Amount" value={amount} onChange={e => setAmount(e.target.value)} />
        <input required placeholder="Description" value={description} onChange={e => setDescription(e.target.value)} />
        <button className="primary" disabled={busy || !categoryId}>Record expense</button>
      </form>

      <div className="panel row">
        <label>From <input type="date" value={fromDate} onChange={e => setFromDate(e.target.value)} /></label>
        <label>To <input type="date" value={toDate} onChange={e => setToDate(e.target.value)} /></label>
      </div>

      <DataTable
        rows={rows}
        columns={[
          { label: "Date", value: r => new Date(r.expenseDateUtc).toLocaleDateString() },
          { label: "Category", value: r => r.category?.name ?? "-" },
          { label: "Description", value: r => r.description },
          { label: "Amount", value: r => money(r.amount) },
          { label: "Staff", value: r => r.staffUser?.username ?? "-" },
          { label: "Status", value: r => r.status === "REVERSED" ? `REVERSED (${r.reversalReason ?? ""})` : r.status },
        ]}
        actions={r => r.status === "RECORDED" ? <button className="secondary" disabled={busy} onClick={() => void reverseExpense(r.id)}>Reverse</button> : null}
      />
    </div>
  );
}
