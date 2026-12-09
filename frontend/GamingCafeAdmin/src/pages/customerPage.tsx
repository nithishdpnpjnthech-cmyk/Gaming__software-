import { FormEvent, useEffect, useRef, useState } from 'react';
import { Link } from 'react-router-dom';
import { useAuth } from '../contexts/AuthContext';
import { apiClient } from '../services/api';
import { readApiError } from '../services/api-error';
import { createIdempotencyKey, listInvoices, listPaymentHistory, resolveInvoicePaidAmount, resolveInvoiceRemainingBalance } from '../services/session-billing-api';
import {
  getCustomerWallet,
  listWalletTransactions,
  provisionCustomerWallet,
  topUpCustomerWalletCash,
  type CustomerWalletStatus,
  type WalletTransactionItem,
} from '../services/wallet-api';
import type { InvoiceDetail, PaymentHistoryRecord } from '../types';

type Customer = { id: string; customerCode: string; name: string; phone: string | null; email: string | null; isActive: boolean };
type Session = { id: string; status: string; startedAt: string | null; totalAmount: number };
const emptyForm = { name: '', phone: '', email: '', isActive: true };
const emailPattern = /^[^\s@]+@[^\s@]+\.[^\s@]+$/;
const phonePattern = /^[+\d\s()-]{7,20}$/;

export function CustomerPage() {
  const { user } = useAuth();
  const canEdit = user?.roles.some(role => role === 'ADMIN' || role === 'SUPER_ADMIN');
  const [customers, setCustomers] = useState<Customer[]>([]);
  const [query, setQuery] = useState('');
  const [offset, setOffset] = useState(0);
  const [pageSize, setPageSize] = useState(25);
  const [revision, setRevision] = useState(0);
  const [loading, setLoading] = useState(true);
  const [saving, setSaving] = useState(false);
  const [error, setError] = useState('');
  const [formError, setFormError] = useState('');
  const [feedback, setFeedback] = useState('');
  const [selected, setSelected] = useState<Customer | null>(null);
  const [form, setForm] = useState(emptyForm);
  const [historyRevision, setHistoryRevision] = useState(0);
  const [history, setHistory] = useState<Session[] | null>(null);
  const [historyError, setHistoryError] = useState(false);
  const [historyOffset, setHistoryOffset] = useState(0);
  const [customerInvoices, setCustomerInvoices] = useState<InvoiceDetail[] | null>(null);
  const [invoicesError, setInvoicesError] = useState('');
  const [customerPayments, setCustomerPayments] = useState<PaymentHistoryRecord[] | null>(null);
  const [paymentsError, setPaymentsError] = useState('');
  const [walletStatus, setWalletStatus] = useState<CustomerWalletStatus | null>(null);
  const [walletTransactions, setWalletTransactions] = useState<WalletTransactionItem[]>([]);
  const [walletError, setWalletError] = useState('');
  const [walletFeedback, setWalletFeedback] = useState('');
  const [walletBusy, setWalletBusy] = useState(false);
  const [topUpAmount, setTopUpAmount] = useState('');
  const [topUpReference, setTopUpReference] = useState('');
  const [topUpReason, setTopUpReason] = useState('');
  const walletKeys = useRef<Record<string, string>>({});

  useEffect(() => {
    const request = new AbortController();
    setLoading(true);
    setError('');
    apiClient.get<Customer[]>('/customers', { params: { search: query, offset, limit: pageSize }, signal: request.signal })
      .then(result => setCustomers(result.data))
      .catch(err => { if (!request.signal.aborted) setError(readApiError(err).message || 'Customers could not be loaded.'); })
      .finally(() => { if (!request.signal.aborted) setLoading(false); });
    return () => request.abort();
  }, [query, offset, pageSize, revision]);

  const customerId = selected?.id;
  useEffect(() => {
    if (!customerId) return;
    const request = new AbortController();
    setHistory(null);
    setHistoryError(false);
    setCustomerInvoices(null);
    setInvoicesError('');
    setCustomerPayments(null);
    setPaymentsError('');
    setWalletStatus(null);
    setWalletTransactions([]);
    setWalletError('');

    apiClient.get<Session[]>(`/customers/${customerId}/sessions`, {
      params: { offset: historyOffset, limit: pageSize }, signal: request.signal,
    }).then(result => setHistory(result.data))
      .catch(() => { if (!request.signal.aborted) setHistoryError(true); });

    listInvoices({ customerId, offset: 0, limit: pageSize }, request.signal)
      .then(rows => setCustomerInvoices(rows))
      .catch(err => { if (!request.signal.aborted) setInvoicesError(readApiError(err).message || 'Invoices could not be loaded.'); });

    listPaymentHistory({ customerId, offset: 0, limit: pageSize }, request.signal)
      .then(rows => setCustomerPayments(rows))
      .catch(err => { if (!request.signal.aborted) setPaymentsError(readApiError(err).message || 'Payment history could not be loaded.'); });

    getCustomerWallet(customerId, request.signal)
      .then(wallet => { if (wallet) setWalletStatus(wallet); })
      .catch(err => { if (!request.signal.aborted) setWalletError(readApiError(err).message || 'Wallet status could not be loaded.'); });

    listWalletTransactions(customerId, { offset: 0, limit: 25 }, request.signal)
      .then(page => setWalletTransactions(page.items))
      .catch(() => { /* Wait for wallet check / keep ledger clean when unprovisioned */ });

    return () => request.abort();
  }, [customerId, historyOffset, pageSize, historyRevision]);

  async function handleProvisionWallet() {
    if (!selected || !canEdit || walletBusy) return;
    setWalletBusy(true);
    setWalletError('');
    setWalletFeedback('');
    try {
      const created = await provisionCustomerWallet(selected.id, 'INR');
      setWalletStatus(created);
      setWalletFeedback('Prepaid customer wallet provisioned.');
      setHistoryRevision(v => v + 1);
    } catch (err) {
      setWalletError(readApiError(err).message || 'Could not provision customer wallet.');
    } finally {
      setWalletBusy(false);
    }
  }

  async function handleTopUpCash(e: FormEvent<HTMLFormElement>) {
    e.preventDefault();
    if (!selected || !canEdit || walletBusy) return;
    const parsed = Number(topUpAmount);
    if (!Number.isFinite(parsed) || parsed <= 0) {
      setWalletError('Enter a positive wallet top-up amount.');
      return;
    }
    setWalletBusy(true);
    setWalletError('');
    setWalletFeedback('');
    const keyName = `topup:${selected.id}:${parsed}`;
    const idempotencyKey = walletKeys.current[keyName] ??= createIdempotencyKey();
    try {
      const result = await topUpCustomerWalletCash(selected.id, {
        amount: Math.round(parsed * 100) / 100,
        idempotencyKey,
        reference: topUpReference.trim() || undefined,
        reason: topUpReason.trim() || undefined,
      });
      delete walletKeys.current[keyName];
      setWalletStatus(result.wallet);
      setTopUpAmount('');
      setTopUpReference('');
      setTopUpReason('');
      setWalletFeedback(`Wallet credited: ${result.wallet.currency} ${result.wallet.balance.toFixed(2)} available.`);
      setHistoryRevision(v => v + 1);
    } catch (err) {
      setWalletError(`${readApiError(err).message || 'Cash top-up failed.'} Retry uses the same key.`);
    } finally {
      setWalletBusy(false);
    }
  }

  function select(customer: Customer | null) {
    setSelected(customer);
    setHistoryOffset(0);
    setForm(customer ? { name: customer.name, phone: customer.phone ?? '', email: customer.email ?? '', isActive: customer.isActive } : emptyForm);
    setFormError('');
    setFeedback('');
  }

  async function save(event: FormEvent<HTMLFormElement>) {
    event.preventDefault();
    const cleanName = form.name.trim();
    const cleanPhone = form.phone.trim();
    const cleanEmail = form.email.trim();
    setFormError('');
    setFeedback('');

    if (!cleanName) {
      setFormError('Enter a customer name.');
      return;
    }
    if (cleanPhone && !phonePattern.test(cleanPhone)) {
      setFormError('Enter a valid phone number (7-20 characters).');
      return;
    }
    if (cleanEmail && !emailPattern.test(cleanEmail)) {
      setFormError('Enter a valid email address.');
      return;
    }

    setSaving(true);
    const payload = { ...form, name: cleanName, phone: cleanPhone || null, email: cleanEmail || null };
    try {
      const response = await (selected
        ? apiClient.put<Customer>(`/customers/${selected.id}`, payload)
        : apiClient.post<Customer>('/customers', payload));
      select(response.data);
      setFeedback('Customer saved.');
      setRevision(value => value + 1);
    } catch (err) {
      setFormError(readApiError(err).message || 'Customer could not be saved.');
    } finally {
      setSaving(false);
    }
  }

  const pageNumber = Math.floor(offset / pageSize) + 1;
  const input = 'w-full rounded border border-slate-700 bg-slate-950 px-3 py-2';
  return (
    <div className="space-y-5">
      <h1 className="text-2xl font-bold">Customers</h1>
      <div className="grid gap-5 lg:grid-cols-2">
        <section className="space-y-3 rounded-xl border border-slate-800 bg-slate-900 p-4">
          <div className="flex flex-wrap gap-3 items-end">
            <label className="block flex-1 space-y-1">
              <span>Search by name, code, phone or email</span>
              <input className={input} maxLength={100} value={query} onChange={event => { setQuery(event.target.value); setOffset(0); }} />
            </label>
            <label className="block space-y-1">
              <span>Page size</span>
              <select
                aria-label="Customer page size"
                className="rounded border border-slate-700 bg-slate-950 px-2.5 py-2 text-sm"
                value={pageSize}
                onChange={event => { setPageSize(Number(event.target.value)); setOffset(0); setHistoryOffset(0); }}
              >
                <option value={10}>10</option>
                <option value={25}>25</option>
                <option value={50}>50</option>
              </select>
            </label>
          </div>
          {loading && <p role="status">Loading customers…</p>}
          {error && <p role="alert">{error} <button type="button" onClick={() => setRevision(value => value + 1)}>Retry</button></p>}
          {!loading && !error && customers.length === 0 && <p>No customers found.</p>}
          {!loading && !error && (
            <ul className="divide-y divide-slate-800">
              {customers.map(customer => (
                <li key={customer.id}>
                  <button type="button" disabled={saving} onClick={() => select(customer)}
                    aria-pressed={selected?.id === customer.id} className="flex w-full justify-between gap-3 py-2 text-left">
                    <span>
                      {customer.name} <span className="text-sm text-slate-400">{customer.customerCode}</span>
                      {(customer.phone || customer.email) && (
                        <span className="block text-xs text-slate-400">{[customer.phone, customer.email].filter(Boolean).join(' · ')}</span>
                      )}
                    </span>
                    <span>{customer.isActive ? 'Active' : 'Inactive'}</span>
                  </button>
                </li>
              ))}
            </ul>
          )}
          <div className="flex items-center gap-4 text-sm">
            <button type="button" disabled={loading || offset === 0} onClick={() => setOffset(Math.max(0, offset - pageSize))}>Previous</button>
            <span className="text-slate-400">Page {pageNumber} ({customers.length} shown)</span>
            <button type="button" disabled={loading || customers.length < pageSize} onClick={() => setOffset(offset + pageSize)}>Next</button>
          </div>
        </section>
        <section className="space-y-4 rounded-xl border border-slate-800 bg-slate-900 p-4">
          {canEdit && (
            <form className="space-y-3" noValidate onSubmit={save}>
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
              {formError && <p role="alert" className="text-rose-400 text-sm">{formError}</p>}
              {feedback && <p role="status" className="text-emerald-400 text-sm">{feedback}</p>}
            </form>
          )}
          {selected && (
            <div className="space-y-4 border-t border-slate-800 pt-3">
              <div className="flex flex-wrap items-center justify-between gap-2">
                {canEdit && selected.isActive && (
                  <Link className="text-emerald-400 underline" to="/sessions/manage" state={{ customer: selected }}>Choose a PC for this customer</Link>
                )}
                <button type="button" className="text-xs text-slate-300 underline" onClick={() => setHistoryRevision(v => v + 1)}>Refresh history</button>
              </div>
              {!canEdit && <p>{selected.name} · {selected.email ?? 'No email'} · {selected.phone ?? 'No phone'}</p>}

              <div className="space-y-2">
                <h2 className="font-semibold">Session history</h2>
                {historyError && <p role="alert">Session history could not be loaded.</p>}
                {!historyError && !history && <p role="status">Loading session history…</p>}
                {history?.length === 0 && <p>No sessions on this page.</p>}
                <ul className="space-y-1 text-sm">
                  {history?.map(session => <li key={session.id}>{session.startedAt ? new Date(session.startedAt).toLocaleString() : 'Unstarted'} · {session.status} · ₹{session.totalAmount.toFixed(2)}</li>)}
                </ul>
                <div className="flex gap-4 text-sm">
                  <button type="button" disabled={historyOffset === 0} onClick={() => setHistoryOffset(Math.max(0, historyOffset - pageSize))}>Previous sessions</button>
                  <button type="button" disabled={!history || history.length < pageSize} onClick={() => setHistoryOffset(historyOffset + pageSize)}>Next sessions</button>
                </div>
              </div>

              <div className="space-y-2 border-t border-slate-800 pt-3">
                <h2 className="font-semibold">Invoice history</h2>
                {invoicesError && <p role="alert" className="text-rose-400 text-sm">{invoicesError}</p>}
                {!invoicesError && !customerInvoices && <p role="status" className="text-sm text-slate-400">Loading customer invoices…</p>}
                {customerInvoices?.length === 0 && <p className="text-sm text-slate-400">No invoices recorded for this customer.</p>}
                <ul className="space-y-1 text-sm">
                  {customerInvoices?.map(inv => (
                    <li key={inv.id} className="flex flex-wrap justify-between gap-2 border-b border-slate-800/60 pb-1">
                      <span>{inv.invoiceNumber} · {inv.invoiceStatus}</span>
                      <span>Total ₹{inv.totalAmount.toFixed(2)} · Paid ₹{resolveInvoicePaidAmount(inv).toFixed(2)} · Balance ₹{resolveInvoiceRemainingBalance(inv).toFixed(2)}</span>
                    </li>
                  ))}
                </ul>
              </div>

              <div className="space-y-2 border-t border-slate-800 pt-3">
                <h2 className="font-semibold">Payment history</h2>
                {paymentsError && <p role="alert" className="text-rose-400 text-sm">{paymentsError}</p>}
                {!paymentsError && !customerPayments && <p role="status" className="text-sm text-slate-400">Loading customer payments…</p>}
                {customerPayments?.length === 0 && <p className="text-sm text-slate-400">No payments recorded for this customer.</p>}
                <ul className="space-y-1 text-sm">
                  {customerPayments?.map(pay => (
                    <li key={pay.id} className="flex flex-wrap justify-between gap-2 border-b border-slate-800/60 pb-1">
                      <span>{new Date(pay.paidAt).toLocaleString()} · {pay.invoiceNumber ?? pay.invoiceId} · {pay.paymentMethod} ({pay.paymentStatus}){pay.paymentReference ? ` · Ref: ${pay.paymentReference}` : ''}</span>
                      <span>{pay.currency} {pay.amount.toFixed(2)}</span>
                    </li>
                  ))}
                </ul>
              </div>

              <div className="space-y-3 border-t border-slate-800 pt-3">
                <div className="flex flex-wrap items-center justify-between gap-2">
                  <div>
                    <h2 className="font-semibold">Prepaid Wallet</h2>
                    <p className="text-xs text-slate-400">
                      Status: <span className="font-mono text-slate-200">{walletStatus?.status ?? 'NOT_PROVISIONED'}</span>
                      {' · '}
                      Balance: <span className="font-semibold text-emerald-400">{walletStatus?.currency ?? 'INR'} {(walletStatus?.balance ?? 0).toFixed(2)}</span>
                    </p>
                  </div>
                  {canEdit && selected.isActive && (!walletStatus || !walletStatus.provisioned) && (
                    <button
                      type="button"
                      disabled={walletBusy}
                      onClick={() => void handleProvisionWallet()}
                      className="rounded bg-indigo-700 hover:bg-indigo-600 px-3 py-1.5 text-xs font-semibold text-white disabled:opacity-50"
                    >
                      Provision Wallet
                    </button>
                  )}
                </div>

                {walletError && <p role="alert" className="text-xs text-rose-400">{walletError}</p>}
                {walletFeedback && <p role="status" className="text-xs text-emerald-400">{walletFeedback}</p>}

                {canEdit && selected.isActive && (
                  <form onSubmit={e => void handleTopUpCash(e)} className="flex flex-wrap items-end gap-2 text-xs">
                    <label className="flex flex-col gap-1">
                      Top-up cash (INR)
                      <input
                        type="number"
                        step="0.01"
                        min="0.01"
                        aria-label="Wallet top-up amount"
                        value={topUpAmount}
                        onChange={e => setTopUpAmount(e.target.value)}
                        className="w-28 rounded border border-slate-700 bg-slate-950 px-2 py-1 text-white"
                      />
                    </label>
                    <label className="flex flex-col gap-1">
                      Receipt ref
                      <input
                        type="text"
                        aria-label="Wallet top-up reference"
                        value={topUpReference}
                        onChange={e => setTopUpReference(e.target.value)}
                        className="w-32 rounded border border-slate-700 bg-slate-950 px-2 py-1 text-white"
                      />
                    </label>
                    <label className="flex flex-col gap-1">
                      Reason
                      <input
                        type="text"
                        aria-label="Wallet top-up reason"
                        value={topUpReason}
                        onChange={e => setTopUpReason(e.target.value)}
                        className="w-36 rounded border border-slate-700 bg-slate-950 px-2 py-1 text-white"
                      />
                    </label>
                    <button type="submit" disabled={walletBusy} className="rounded bg-emerald-700 hover:bg-emerald-600 px-3 py-1.5 font-semibold text-white disabled:opacity-50">
                      Top up cash
                    </button>
                  </form>
                )}

                <div className="space-y-1">
                  <div className="text-xs font-semibold text-slate-400">Wallet Ledger</div>
                  {walletTransactions.length === 0 ? (
                    <p className="text-xs text-slate-500">No wallet transactions recorded yet.</p>
                  ) : (
                    <ul className="space-y-1 text-xs">
                      {walletTransactions.map(tx => (
                        <li key={tx.id} className="flex flex-wrap justify-between gap-2 border-b border-slate-800/60 pb-1">
                          <span>
                            {new Date(tx.createdAtUtc).toLocaleString()} · <span className="font-mono text-white">{tx.transactionType}</span>
                            {tx.referenceCode ? ` · Ref: ${tx.referenceCode}` : ''}
                            {tx.reason ? ` · ${tx.reason}` : ''}
                          </span>
                          <span className="font-mono text-slate-200">
                            {tx.transactionType === 'DEBIT' ? '-' : '+'}{tx.currency} {tx.amount.toFixed(2)} (Bal: {tx.balanceAfter.toFixed(2)})
                          </span>
                        </li>
                      ))}
                    </ul>
                  )}
                </div>
              </div>
            </div>
          )}
          {!canEdit && !selected && <p>Select a customer to view their profile and sessions.</p>}
        </section>
      </div>
    </div>
  );
}
