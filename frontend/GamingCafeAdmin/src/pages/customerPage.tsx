import { FormEvent, useEffect, useState } from 'react';
import { Link } from 'react-router-dom';
import { useAuth } from '../contexts/AuthContext';
import { apiClient } from '../services/api';

type Customer = { id: string; customerCode: string; name: string; phone: string | null; email: string | null; isActive: boolean };
type Session = { id: string; status: string; startedAt: string | null; totalAmount: number };
const emptyForm = { name: '', phone: '', email: '', isActive: true };
const pageSize = 25;

export function CustomerPage() {
  const { user } = useAuth();
  const canEdit = user?.roles.some(role => role === 'ADMIN' || role === 'SUPER_ADMIN');
  const [customers, setCustomers] = useState<Customer[]>([]);
  const [query, setQuery] = useState('');
  const [offset, setOffset] = useState(0);
  const [revision, setRevision] = useState(0);
  const [loading, setLoading] = useState(true);
  const [saving, setSaving] = useState(false);
  const [error, setError] = useState('');
  const [feedback, setFeedback] = useState('');
  const [selected, setSelected] = useState<Customer | null>(null);
  const [form, setForm] = useState(emptyForm);
  const [history, setHistory] = useState<Session[] | null>(null);
  const [historyError, setHistoryError] = useState(false);
  const [historyOffset, setHistoryOffset] = useState(0);

  useEffect(() => {
    const request = new AbortController();
    setLoading(true);
    setError('');
    apiClient.get<Customer[]>('/customers', { params: { search: query, offset, limit: pageSize }, signal: request.signal })
      .then(result => setCustomers(result.data))
      .catch(() => { if (!request.signal.aborted) setError('Customers could not be loaded.'); })
      .finally(() => { if (!request.signal.aborted) setLoading(false); });
    return () => request.abort();
  }, [query, offset, revision]);

  const customerId = selected?.id;
  useEffect(() => {
    if (!customerId) return;
    const request = new AbortController();
    setHistory(null);
    setHistoryError(false);
    apiClient.get<Session[]>(`/customers/${customerId}/sessions`, {
      params: { offset: historyOffset, limit: pageSize }, signal: request.signal,
    }).then(result => setHistory(result.data))
      .catch(() => { if (!request.signal.aborted) setHistoryError(true); });
    return () => request.abort();
  }, [customerId, historyOffset]);

  function select(customer: Customer | null) {
    setSelected(customer);
    setHistoryOffset(0);
    setForm(customer ? { name: customer.name, phone: customer.phone ?? '', email: customer.email ?? '', isActive: customer.isActive } : emptyForm);
    setFeedback('');
  }

  async function save(event: FormEvent<HTMLFormElement>) {
    event.preventDefault();
    if (!form.name.trim()) {
      setFeedback('Enter a customer name.');
      return;
    }
    setSaving(true);
    setFeedback('');
    const payload = { ...form, phone: form.phone.trim() || null, email: form.email.trim() || null };
    try {
      const response = await (selected
        ? apiClient.put<Customer>(`/customers/${selected.id}`, payload)
        : apiClient.post<Customer>('/customers', payload));
      select(response.data);
      setFeedback('Customer saved.');
      setRevision(value => value + 1);
    } catch {
      setFeedback('Customer could not be saved. Check the contact details and try again.');
    } finally {
      setSaving(false);
    }
  }

  const input = 'w-full rounded border border-slate-700 bg-slate-950 px-3 py-2';
  return (
    <div className="space-y-5">
      <h1 className="text-2xl font-bold">Customers</h1>
      <div className="grid gap-5 lg:grid-cols-2">
        <section className="space-y-3 rounded-xl border border-slate-800 bg-slate-900 p-4">
          <label className="block space-y-1">
            <span>Search by name, code, phone or email</span>
            <input className={input} maxLength={100} value={query} onChange={event => { setQuery(event.target.value); setOffset(0); }} />
          </label>
          {loading && <p role="status">Loading customers…</p>}
          {error && <p role="alert">{error} <button type="button" onClick={() => setRevision(value => value + 1)}>Retry</button></p>}
          {!loading && !error && customers.length === 0 && <p>No customers found.</p>}
          {!loading && !error && (
            <ul className="divide-y divide-slate-800">
              {customers.map(customer => (
                <li key={customer.id}>
                  <button type="button" disabled={saving} onClick={() => select(customer)}
                    aria-pressed={selected?.id === customer.id} className="flex w-full justify-between gap-3 py-2 text-left">
                    <span>{customer.name} <span className="text-sm text-slate-400">{customer.customerCode}</span></span>
                    <span>{customer.isActive ? 'Active' : 'Inactive'}</span>
                  </button>
                </li>
              ))}
            </ul>
          )}
          <div className="flex gap-4">
            <button type="button" disabled={loading || offset === 0} onClick={() => setOffset(offset - pageSize)}>Previous</button>
            <button type="button" disabled={loading || customers.length < pageSize} onClick={() => setOffset(offset + pageSize)}>Next</button>
          </div>
        </section>
        <section className="space-y-4 rounded-xl border border-slate-800 bg-slate-900 p-4">
          {canEdit && (
            <form className="space-y-3" onSubmit={save}>
              <h2 className="font-semibold">{selected ? 'Edit customer' : 'Register customer'}</h2>
              <fieldset disabled={saving} className="space-y-3">
                <label className="block">Name<input className={input} required maxLength={100} value={form.name} onChange={e => setForm({ ...form, name: e.target.value })} /></label>
                <label className="block">Phone<input className={input} type="tel" maxLength={20} value={form.phone} onChange={e => setForm({ ...form, phone: e.target.value })} /></label>
                <label className="block">Email<input className={input} type="email" maxLength={100} value={form.email} onChange={e => setForm({ ...form, email: e.target.value })} /></label>
                <label className="flex gap-2"><input type="checkbox" checked={form.isActive} onChange={e => setForm({ ...form, isActive: e.target.checked })} />Active</label>
                <div className="flex gap-4">
                  <button className="rounded bg-emerald-700 px-4 py-2" type="submit">{saving ? 'Saving…' : 'Save customer'}</button>
                  {selected && <button type="button" onClick={() => select(null)}>New customer</button>}
                </div>
              </fieldset>
              {feedback && <p role="status">{feedback}</p>}
            </form>
          )}
          {selected && (
            <div className="space-y-2">
              {canEdit && selected.isActive && (
                <Link className="text-emerald-400 underline" to="/sessions/manage" state={{ customer: selected }}>Choose a PC for this customer</Link>
              )}
              {!canEdit && <p>{selected.name} · {selected.email ?? 'No email'} · {selected.phone ?? 'No phone'}</p>}
              <h2 className="font-semibold">Session history</h2>
              {historyError && <p role="alert">Session history could not be loaded.</p>}
              {!historyError && !history && <p role="status">Loading session history…</p>}
              {history?.length === 0 && <p>No sessions on this page.</p>}
              <ul className="space-y-1">
                {history?.map(session => <li key={session.id}>{session.startedAt ? new Date(session.startedAt).toLocaleString() : 'Unstarted'} · {session.status} · ₹{session.totalAmount.toFixed(2)}</li>)}
              </ul>
              <div className="flex gap-4">
                <button type="button" disabled={historyOffset === 0} onClick={() => setHistoryOffset(historyOffset - pageSize)}>Previous sessions</button>
                <button type="button" disabled={!history || history.length < pageSize} onClick={() => setHistoryOffset(historyOffset + pageSize)}>Next sessions</button>
              </div>
            </div>
          )}
          {!canEdit && !selected && <p>Select a customer to view their profile and sessions.</p>}
        </section>
      </div>
    </div>
  );
}
