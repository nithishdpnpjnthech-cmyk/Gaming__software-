import React, { useEffect, useRef, useState } from 'react';
import { apiClient } from '../services/api';
import { useAuth } from '../contexts/AuthContext';
import { getSignalRConnection, paymentEvents } from '../services/signalr';
import {
  PREPAID_WALLET_STATUS,
  resolveInvoicePaidAmount,
  resolveInvoiceRemainingBalance,
} from '../services/session-billing-api';
import type { InvoiceDetail } from '../types';

export const BillingPage: React.FC = () => {
  const { user } = useAuth();
  const [invoices, setInvoices] = useState<InvoiceDetail[]>([]);
  const [selected, setSelected] = useState<InvoiceDetail | null>(null);
  const [error, setError] = useState('');
  const [loading, setLoading] = useState(true);
  const [saving, setSaving] = useState(false);
  const [offset, setOffset] = useState(0);
  const [cashAmountInput, setCashAmountInput] = useState('');
  const [failureReason, setFailureReason] = useState('');
  const [offerCode, setOfferCode] = useState('');
  const keys = useRef<Record<string, string>>({});
  const canConfirm = user?.roles?.some(role => ['SUPER_ADMIN', 'ADMIN', 'STAFF'].includes(role)) ?? false;
  const canRefund = user?.roles?.some(role => ['SUPER_ADMIN', 'ADMIN'].includes(role)) ?? false;

  const load = async () => {
    setLoading(true); setError('');
    try { const response = await apiClient.get<InvoiceDetail[]>('/billing/invoices', { params: { offset, limit: 50 } }); setInvoices(response.data); }
    catch { setError('Could not load invoices. Please retry.'); }
    finally { setLoading(false); }
  };
  useEffect(() => { void load(); }, [offset]);

  // Reload the visible page when another screen or the server records a payment or refund.
  const loadRef = useRef(load);
  loadRef.current = load;
  useEffect(() => {
    const hub = getSignalRConnection();
    let timer: number | undefined;
    const onPayment = () => {
      window.clearTimeout(timer);
      timer = window.setTimeout(() => void loadRef.current(), 500);
    };
    paymentEvents.forEach(event => hub.on(event, onPayment));
    return () => {
      window.clearTimeout(timer);
      paymentEvents.forEach(event => hub.off(event, onPayment));
    };
  }, []);

  const open = async (id: string) => {
    setError('');
    try {
      const response = await apiClient.get<InvoiceDetail>(`/billing/invoices/${id}`);
      setSelected(response.data);
      const rem = Math.round(resolveInvoiceRemainingBalance(response.data) * 100) / 100;
      setCashAmountInput(rem.toFixed(2));
    }
    catch { setError('Could not load invoice details.'); }
  };

  const paid = selected ? resolveInvoicePaidAmount(selected) : 0;
  const balance = selected ? Math.round(resolveInvoiceRemainingBalance(selected) * 100) / 100 : 0;

  const applyOffer = async () => {
    if (!selected || !offerCode.trim()) return;
    setSaving(true); setError('');
    try {
      await apiClient.post(`/billing/invoices/${selected.id}/apply-offer`, { offerCode: offerCode.trim() });
      setOfferCode('');
      await open(selected.id); await load();
    } catch (err: any) {
      setError(err.response?.data?.message || 'Could not apply offer code.');
    } finally {
      setSaving(false);
    }
  };

  const confirmCash = async () => {
    if (!selected || balance <= 0) return;
    const parsedAmount = Number(cashAmountInput);
    const amountToPay = Number.isFinite(parsedAmount) && parsedAmount > 0 ? Math.round(parsedAmount * 100) / 100 : balance;
    const isPartial = amountToPay < balance;
    if (amountToPay > balance) {
      setError('Cash amount cannot exceed the remaining invoice balance.');
      return;
    }
    if (!window.confirm(`Confirm that ${selected.currency} ${amountToPay.toFixed(2)} was received in cash${isPartial ? ' (partial payment)' : ''}?`)) return;
    setSaving(true); setError('');
    const keyName = `pay:${selected.id}:${amountToPay}`;
    const key = keys.current[keyName] ??= crypto.randomUUID();
    try {
      await apiClient.post(`/billing/invoices/${selected.id}/cash-confirmations`, {
        amount: amountToPay,
        idempotencyKey: key,
        allowPartial: isPartial
      });
      delete keys.current[keyName];
      await open(selected.id); await load();
    } catch (err: any) { setError(err.response?.data?.message || 'Cash confirmation failed. Retry uses the same payment key.'); }
    finally { setSaving(false); }
  };

  const recordFailure = async () => {
    if (!selected || balance <= 0) return;
    const reason = failureReason.trim() || window.prompt('Enter payment failure reason:');
    if (!reason) return;
    setSaving(true); setError('');
    const key = crypto.randomUUID();
    try {
      await apiClient.post(`/billing/invoices/${selected.id}/payment-failures`, {
        amount: balance,
        idempotencyKey: key,
        reason
      });
      setFailureReason('');
      await open(selected.id);
    } catch (err: any) {
      setError(err.response?.data?.message || 'Could not record payment failure.');
    } finally {
      setSaving(false);
    }
  };

  const confirmRefund = async () => {
    if (!selected || paid <= 0 || !window.confirm(`Confirm that ${selected.currency} ${paid.toFixed(2)} was physically returned in cash?`)) return;
    setSaving(true); setError('');
    const keyName = `refund:${selected.id}`;
    const key = keys.current[keyName] ??= crypto.randomUUID();
    try {
      await apiClient.post(`/billing/invoices/${selected.id}/cash-refunds`, { amount: paid, idempotencyKey: key });
      delete keys.current[keyName];
      await open(selected.id); await load();
    } catch (err: any) { setError(err.response?.data?.message || 'Cash refund confirmation failed. Retry uses the same key.'); }
    finally { setSaving(false); }
  };

  return <div className="space-y-6">
    <h1 className="text-2xl font-bold text-white">Billing and invoices</h1>
    {error && <p role="alert" className="text-rose-400">{error}</p>}
    {loading ? <p role="status">Loading invoices…</p> : invoices.length === 0 ? <p className="text-slate-400">No invoices found.</p> :
      <div className="bg-slate-900 border border-slate-800 rounded-xl overflow-x-auto"><table className="w-full text-sm text-left">
        <thead className="text-slate-400"><tr><th className="p-4">Invoice</th><th>Customer / Station</th><th>Created</th><th>Total</th><th>Paid</th><th>Balance</th><th>Status</th><th /></tr></thead>
        <tbody>{invoices.map(i => {
          const rowPaid = resolveInvoicePaidAmount(i);
          const rowBalance = resolveInvoiceRemainingBalance(i);
          return <tr className="border-t border-slate-800" key={i.id}>
            <td className="p-4">{i.invoiceNumber}</td>
            <td>{i.customerName ?? 'Guest'}{i.deviceCode ? ` · ${i.deviceCode}` : ''}</td>
            <td>{new Date(i.createdAtUtc).toLocaleString()}</td>
            <td>{i.currency} {i.totalAmount.toFixed(2)}</td>
            <td>{i.currency} {rowPaid.toFixed(2)}</td>
            <td>{i.currency} {rowBalance.toFixed(2)}</td>
            <td>{i.invoiceStatus}</td>
            <td><button className="text-emerald-400 p-3" onClick={() => void open(i.id)}>Details</button></td>
          </tr>;
        })}</tbody>
      </table></div>}
    <div className="flex gap-4"><button disabled={offset === 0} onClick={() => setOffset(Math.max(0, offset - 50))}>Previous</button><button disabled={invoices.length < 50} onClick={() => setOffset(offset + 50)}>Next</button></div>
    {selected && <section className="bg-slate-900 border border-slate-800 rounded-xl p-6 space-y-3">
      <h2 className="font-bold text-lg">{selected.invoiceNumber}</h2>
      {(selected.customerName || selected.deviceCode || selected.appliedRateName || selected.packageName) && (
        <p className="text-sm text-slate-300">
          {selected.customerName ? `Customer: ${selected.customerName}` : 'Guest'}
          {selected.deviceCode ? ` · Station: ${selected.deviceDisplayName ?? selected.deviceCode}` : ''}
          {(selected.appliedRateName || selected.packageName) ? ` · Plan: ${selected.appliedRateName ?? selected.packageName}` : ''}
          {selected.allocatedDurationMinutes ? ` · ${selected.allocatedDurationMinutes}m` : ''}
          {selected.paymentReference ? ` · Ref: ${selected.paymentReference}` : ''}
        </p>
      )}
      <p>Subtotal: {selected.currency} {selected.subtotal.toFixed(2)} · Discount: {selected.discountAmount.toFixed(2)} · Tax included: {selected.taxAmount.toFixed(2)} {selected.taxPercentageSnapshot == null ? '(rate unavailable)' : `(${selected.taxPercentageSnapshot}%)`}</p>
      <p>Total: {selected.currency} {selected.totalAmount.toFixed(2)} · Paid: {paid.toFixed(2)} · Balance: {balance.toFixed(2)} · {selected.invoiceStatus}</p>
      <h3 className="font-semibold">Payment history</h3>
      {selected.payments?.length ? selected.payments.map(p => <p key={p.id}>{new Date(p.paidAt).toLocaleString()} — {p.paymentMethod} {p.amount.toFixed(2)} ({p.paymentStatus})</p>) : <p className="text-slate-400">No recorded payments.</p>}
      {canConfirm && ['ISSUED', 'PARTIALLY_PAID'].includes(selected.invoiceStatus) && (
        <div className="space-y-3 pt-2">
          <div className="flex flex-wrap items-center gap-2">
            <label className="text-xs text-slate-300 flex items-center gap-2">
              Offer code:
              <input
                type="text"
                aria-label="Offer code"
                value={offerCode}
                onChange={e => setOfferCode(e.target.value)}
                className="w-32 rounded border border-slate-700 bg-slate-950 px-2 py-1 text-sm text-white"
              />
            </label>
            <button disabled={saving || !offerCode.trim()} onClick={() => void applyOffer()} className="px-3 py-1.5 bg-indigo-700 rounded-lg text-sm disabled:opacity-50">Apply offer</button>
          </div>
          <div className="flex flex-wrap items-center gap-3">
            <label className="text-xs text-slate-300 flex items-center gap-2">
              Amount:
              <input
                type="number"
                step="0.01"
                min="0.01"
                max={balance}
                aria-label="Cash payment amount"
                value={cashAmountInput}
                onChange={(e) => setCashAmountInput(e.target.value)}
                className="w-28 rounded border border-slate-700 bg-slate-950 px-2 py-1 text-sm text-white"
              />
            </label>
            <button disabled={saving || balance <= 0} onClick={() => void confirmCash()} className="px-4 py-2 bg-emerald-700 rounded-lg disabled:opacity-50">{saving ? 'Recording…' : 'Confirm cash received'}</button>
            <button disabled={saving || balance <= 0} onClick={() => void recordFailure()} className="px-4 py-2 bg-rose-800 rounded-lg disabled:opacity-50">Record payment failure</button>
          </div>
          <p className="text-xs text-slate-400">{PREPAID_WALLET_STATUS.label}: {PREPAID_WALLET_STATUS.detail}</p>
        </div>
      )}
      {canRefund && ['PAID', 'PARTIALLY_PAID'].includes(selected.invoiceStatus) && selected.payments?.every(p => p.paymentMethod === 'CASH') && <button disabled={saving || paid <= 0} onClick={() => void confirmRefund()} className="px-4 py-2 bg-amber-700 rounded-lg disabled:opacity-50">{saving ? 'Recording…' : 'Confirm cash returned'}</button>}
    </section>}
  </div>;
};
