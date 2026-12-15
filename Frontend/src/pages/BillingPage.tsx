import React, { useCallback, useEffect, useRef, useState } from 'react';
import { apiClient } from '../services/api';
import { readApiError, type ApiErrorLike } from '../services/api-error';
import { useAuth } from '../contexts/AuthContext';
import { getSignalRConnection, paymentEvents } from '../services/signalr';
import { ReceiptDialog, type Receipt } from '../../shared-ui/src/ReceiptDialog';
import {
  listPaymentHistory,
  PREPAID_WALLET_STATUS,
  resolveInvoicePaidAmount,
  resolveInvoiceRemainingBalance,
  toInvoiceReceipt,
} from '../services/session-billing-api';
import {
  debitWalletForInvoice,
  getCustomerWallet,
  refundInvoiceToWallet,
  type CustomerWalletStatus,
} from '../services/wallet-api';
import type { InvoiceDetail, PaymentHistoryRecord } from '../types';
import { endOfDayUtc, startOfDayUtc } from '../services/date-range';

type BackendReceipt = {
  receiptNumber: string;
  businessName: string;
  customerName: string;
  stationCode?: string | null;
  issuedAtUtc: string;
  subtotal: number;
  discountAmount: number;
  taxAmount: number;
  totalAmount: number;
  lines: { label: string; quantity: number; lineTotal: number }[];
  payments: { method: string; amount: number }[];
};

function mapReceipt(data: BackendReceipt): Receipt {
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
}

export const BillingPage: React.FC = () => {
  const { user } = useAuth();
  const [view, setView] = useState<'invoices' | 'payments'>('invoices');
  const [invoices, setInvoices] = useState<InvoiceDetail[]>([]);
  const [payments, setPayments] = useState<PaymentHistoryRecord[]>([]);
  const [selected, setSelected] = useState<InvoiceDetail | null>(null);
  const [receiptInvoice, setReceiptInvoice] = useState<InvoiceDetail | null>(null);
  const [error, setError] = useState('');
  const [feedback, setFeedback] = useState('');
  const [loading, setLoading] = useState(true);
  const [paymentsLoading, setPaymentsLoading] = useState(false);
  const [saving, setSaving] = useState(false);
  const [offset, setOffset] = useState(0);
  const [paymentOffset, setPaymentOffset] = useState(0);
  const [searchInput, setSearchInput] = useState('');
  const [statusFilter, setStatusFilter] = useState('');
  const [customerIdFilter, setCustomerIdFilter] = useState('');
  const [sessionIdFilter, setSessionIdFilter] = useState('');
  const [fromDate, setFromDate] = useState('');
  const [toDate, setToDate] = useState('');
  const [paymentMethodFilter, setPaymentMethodFilter] = useState('');
  const [paymentStatusFilter, setPaymentStatusFilter] = useState('');
  const [appliedFilters, setAppliedFilters] = useState<{
    search?: string;
    status?: string;
    customerId?: string;
    sessionId?: string;
    fromUtc?: string;
    toUtc?: string;
  }>({});
  const [cashAmountInput, setCashAmountInput] = useState('');
  const [cashReference, setCashReference] = useState('');
  const [failureReason, setFailureReason] = useState('');
  const [offerCode, setOfferCode] = useState('');
  const [refundReason, setRefundReason] = useState('');
  const [voidReason, setVoidReason] = useState('');
  const [customerWallet, setCustomerWallet] = useState<CustomerWalletStatus | null>(null);
  const [activeReceipt, setActiveReceipt] = useState<{ receipt: Receipt; business: string } | null>(null);
  const keys = useRef<Record<string, string>>({});
  const inFlight = useRef(false);
  const canConfirm = user?.roles?.some(role => ['SUPER_ADMIN', 'ADMIN', 'STAFF'].includes(role)) ?? false;
  const canRefund = user?.roles?.some(role => ['SUPER_ADMIN', 'ADMIN'].includes(role)) ?? false;

  const load = useCallback(async () => {
    setLoading(true); setError('');
    try {
      const response = await apiClient.get<InvoiceDetail[]>('/billing/invoices', {
        params: { offset, limit: 50, ...appliedFilters },
      });
      setInvoices(response.data);
    }
    catch (err) { setError(readApiError(err).message || 'Could not load invoices. Please retry.'); }
    finally { setLoading(false); }
  }, [offset, appliedFilters]);
  useEffect(() => { void load(); }, [load]);

  const loadPayments = useCallback(async () => {
    setPaymentsLoading(true); setError('');
    try {
      const rows = await listPaymentHistory({
        offset: paymentOffset,
        limit: 50,
        search: appliedFilters.search,
        customerId: appliedFilters.customerId,
        sessionId: appliedFilters.sessionId,
        fromUtc: appliedFilters.fromUtc,
        toUtc: appliedFilters.toUtc,
        status: paymentStatusFilter || undefined,
        paymentMethod: paymentMethodFilter || undefined,
      });
      setPayments(rows);
    } catch (err) {
      setError(readApiError(err).message || 'Could not load payment history. Please retry.');
    } finally {
      setPaymentsLoading(false);
    }
  }, [paymentOffset, appliedFilters, paymentMethodFilter, paymentStatusFilter]);
  useEffect(() => {
    if (view === 'payments') { void loadPayments(); }
  }, [view, loadPayments]);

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
    setCustomerWallet(null);
    try {
      const response = await apiClient.get<InvoiceDetail>(`/billing/invoices/${id}`);
      setSelected(response.data);
      const rem = Math.round(resolveInvoiceRemainingBalance(response.data) * 100) / 100;
      setCashAmountInput(rem.toFixed(2));
      if (response.data.customerId) {
        getCustomerWallet(response.data.customerId).then(w => { if (w) setCustomerWallet(w); }).catch(() => {});
      }
    }
    catch (err) { setError(readApiError(err).message || 'Could not load invoice details.'); }
  };

  const paid = selected ? resolveInvoicePaidAmount(selected) : 0;
  const balance = selected ? Math.round(resolveInvoiceRemainingBalance(selected) * 100) / 100 : 0;

  const applyOffer = async () => {
    if (!selected || !offerCode.trim() || inFlight.current) return;
    inFlight.current = true;
    setSaving(true); setError(''); setFeedback('');
    try {
      await apiClient.post(`/billing/invoices/${selected.id}/apply-offer`, { code: offerCode.trim() });
      setOfferCode('');
      setFeedback('Offer code applied.');
      await open(selected.id); await load();
      if (view === 'payments') await loadPayments();
    } catch (err) {
      setError(readApiError(err).message || 'Could not apply offer code.');
    } finally {
      inFlight.current = false;
      setSaving(false);
    }
  };

  const confirmCash = async () => {
    if (!selected || balance <= 0 || inFlight.current) return;
    const parsedAmount = Number(cashAmountInput);
    const amountToPay = Number.isFinite(parsedAmount) && parsedAmount > 0 ? Math.round(parsedAmount * 100) / 100 : balance;
    const isPartial = amountToPay < balance;
    if (amountToPay <= 0 || amountToPay > balance) {
      setError('Cash amount must be positive and cannot exceed the remaining invoice balance.');
      return;
    }
    if (!window.confirm(`Confirm that ${selected.currency} ${amountToPay.toFixed(2)} was received in cash${isPartial ? ' (partial payment)' : ''}?`)) return;
    inFlight.current = true;
    setSaving(true); setError(''); setFeedback('');
    const keyName = `pay:${selected.id}:${amountToPay}`;
    const key = keys.current[keyName] ??= crypto.randomUUID();
    const cleanRef = cashReference.trim() || undefined;
    try {
      await apiClient.post(`/billing/invoices/${selected.id}/cash-confirmations`, {
        amount: amountToPay,
        idempotencyKey: key,
        allowPartial: isPartial,
        reference: cleanRef,
      });
      delete keys.current[keyName];
      setCashReference('');
      setFeedback('Cash payment confirmed.');
      await open(selected.id); await load();
      if (view === 'payments') await loadPayments();
    } catch (err) { setError(`${readApiError(err).message} Retry uses the same payment key.`); }
    finally { inFlight.current = false; setSaving(false); }
  };

  const confirmWalletDebit = async () => {
    if (!selected || balance <= 0 || inFlight.current) return;
    if (!selected.customerId) {
      setError('Prepaid wallet payment is only available for registered customers.');
      return;
    }
    const parsedAmount = Number(cashAmountInput);
    const amountToPay = Number.isFinite(parsedAmount) && parsedAmount > 0 ? Math.round(parsedAmount * 100) / 100 : balance;
    const isPartial = amountToPay < balance;
    if (amountToPay <= 0 || amountToPay > balance) {
      setError('Wallet debit amount must be positive and cannot exceed the remaining invoice balance.');
      return;
    }
    if (!window.confirm(`Debit ${selected.currency} ${amountToPay.toFixed(2)} from customer prepaid wallet${isPartial ? ' (partial payment)' : ''}?`)) return;
    inFlight.current = true;
    setSaving(true); setError(''); setFeedback('');
    const keyName = `wallet-pay:${selected.id}:${amountToPay}`;
    const key = keys.current[keyName] ??= crypto.randomUUID();
    const cleanRef = cashReference.trim() || undefined;
    try {
      const res = await debitWalletForInvoice(selected.id, {
        amount: amountToPay,
        idempotencyKey: key,
        allowPartial: isPartial,
        reference: cleanRef,
      });
      delete keys.current[keyName];
      setCashReference('');
      setCustomerWallet(res.wallet);
      setFeedback(`Prepaid wallet payment recorded. Remaining wallet balance: ${res.wallet.currency} ${res.wallet.balance.toFixed(2)}.`);
      await open(selected.id); await load();
      if (view === 'payments') await loadPayments();
    } catch (err) { setError(`${readApiError(err).message} Retry uses the same payment key.`); }
    finally { inFlight.current = false; setSaving(false); }
  };

  const recordFailure = async () => {
    if (!selected || balance <= 0 || inFlight.current) return;
    const reason = failureReason.trim() || window.prompt('Enter payment failure reason:');
    if (!reason) return;
    inFlight.current = true;
    setSaving(true); setError(''); setFeedback('');
    const key = crypto.randomUUID();
    try {
      await apiClient.post(`/billing/invoices/${selected.id}/payment-failures`, {
        amount: balance,
        idempotencyKey: key,
        reason
      });
      setFailureReason('');
      setFeedback('Payment failure recorded.');
      await open(selected.id);
      if (view === 'payments') await loadPayments();
    } catch (err) {
      setError(readApiError(err).message || 'Could not record payment failure.');
    } finally {
      inFlight.current = false;
      setSaving(false);
    }
  };

  const confirmRefund = async () => {
    if (!selected || paid <= 0 || inFlight.current) return;
    if (!window.confirm(`Confirm that ${selected.currency} ${paid.toFixed(2)} was physically returned in cash?`)) return;
    inFlight.current = true;
    setSaving(true); setError(''); setFeedback('');
    const keyName = `refund:${selected.id}:${paid}`;
    const key = keys.current[keyName] ??= crypto.randomUUID();
    const cleanReason = refundReason.trim() || undefined;
    try {
      await apiClient.post(`/billing/invoices/${selected.id}/cash-refunds`, {
        amount: paid,
        idempotencyKey: key,
        reason: cleanReason,
        reference: cleanReason,
      });
      delete keys.current[keyName];
      setRefundReason('');
      setFeedback('Cash refund recorded.');
      await open(selected.id); await load();
      if (view === 'payments') await loadPayments();
    } catch (err) { setError(`${readApiError(err).message} Retry uses the same key.`); }
    finally { inFlight.current = false; setSaving(false); }
  };

  const confirmWalletRefund = async () => {
    if (!selected || inFlight.current) return;
    const refundableWallet = (selected.payments ?? [])
      .filter(p => (p.paymentStatus === 'PAID' || p.paymentStatus === 'REFUNDED') && p.paymentMethod === 'WALLET')
      .reduce((acc, p) => acc + p.amount, 0);
    if (refundableWallet <= 0) return;
    const reason = refundReason.trim() || window.prompt('Enter wallet refund reason:');
    if (!reason) return;
    if (!window.confirm(`Refund ${selected.currency} ${refundableWallet.toFixed(2)} back to customer prepaid wallet?`)) return;
    inFlight.current = true;
    setSaving(true); setError(''); setFeedback('');
    const keyName = `wallet-refund:${selected.id}:${refundableWallet}`;
    const key = keys.current[keyName] ??= crypto.randomUUID();
    try {
      const res = await refundInvoiceToWallet(selected.id, {
        amount: Math.round(refundableWallet * 100) / 100,
        idempotencyKey: key,
        reason,
      });
      delete keys.current[keyName];
      setRefundReason('');
      setCustomerWallet(res.wallet);
      setFeedback(`Wallet refund credited. New balance: ${res.wallet.currency} ${res.wallet.balance.toFixed(2)}.`);
      await open(selected.id); await load();
      if (view === 'payments') await loadPayments();
    } catch (err) { setError(`${readApiError(err).message} Retry uses the same key.`); }
    finally { inFlight.current = false; setSaving(false); }
  };

  const handleVoid = async () => {
    if (!selected || selected.invoiceStatus !== 'ISSUED' || paid > 0 || inFlight.current) return;
    const reason = voidReason.trim() || window.prompt('Enter void reason:');
    if (!reason) return;
    if (!window.confirm(`Void unpaid invoice ${selected.invoiceNumber}? This action is audited and cannot be undone.`)) return;
    inFlight.current = true;
    setSaving(true); setError(''); setFeedback('');
    try {
      await apiClient.post(`/billing/invoices/${selected.id}/void`, { reason });
      setVoidReason('');
      setFeedback('Invoice voided.');
      await open(selected.id); await load();
      if (view === 'payments') await loadPayments();
    } catch (err) {
      setError(readApiError(err).message || 'Could not void invoice.');
    } finally {
      inFlight.current = false;
      setSaving(false);
    }
  };

  const applyFilters = (e: React.FormEvent) => {
    e.preventDefault();
    setOffset(0);
    setPaymentOffset(0);
    setAppliedFilters({
      search: searchInput.trim() || undefined,
      status: statusFilter || undefined,
      customerId: customerIdFilter.trim() || undefined,
      sessionId: sessionIdFilter.trim() || undefined,
      fromUtc: fromDate ? new Date(startOfDayUtc(fromDate)).toISOString() : undefined,
      toUtc: toDate ? new Date(endOfDayUtc(toDate)).toISOString() : undefined,
    });
  };

  const resetFilters = () => {
    setSearchInput('');
    setStatusFilter('');
    setCustomerIdFilter('');
    setSessionIdFilter('');
    setFromDate('');
    setToDate('');
    setPaymentMethodFilter('');
    setPaymentStatusFilter('');
    setOffset(0);
    setPaymentOffset(0);
    setAppliedFilters({});
  };

  const openReceipt = async () => {
    if (!selected) return;
    setError('');
    try {
      const { data } = await apiClient.get<BackendReceipt>(`/billing/invoices/${selected.id}/receipt`);
      setActiveReceipt({ receipt: mapReceipt(data), business: data.businessName });
    } catch (caught) {
      const err = caught as ApiErrorLike;
      setError(err.response?.data?.message || 'Could not load invoice receipt.');
    }
  };

  const downloadPdf = async () => {
    if (!selected) return;
    setError('');
    try {
      const response = await apiClient.get<Blob>(`/billing/invoices/${selected.id}/receipt.pdf`, { responseType: 'blob' });
      const url = URL.createObjectURL(response.data);
      const link = document.createElement('a');
      link.href = url;
      link.download = `${selected.invoiceNumber}.pdf`;
      link.click();
      window.setTimeout(() => URL.revokeObjectURL(url), 1000);
    } catch (caught) {
      const err = caught as ApiErrorLike;
      setError(err.response?.data?.message || 'Could not download receipt PDF.');
    }
  };

  return <div className="space-y-6">
    <div className="flex flex-wrap items-center justify-between gap-3">
      <h1 className="text-2xl font-bold text-white">Billing and invoices</h1>
      <div className="flex gap-2">
        <button type="button" onClick={() => setView('invoices')} className={`px-3 py-1.5 rounded-lg text-sm font-semibold ${view === 'invoices' ? 'bg-indigo-600 text-white' : 'bg-slate-800 text-slate-300'}`}>Invoices</button>
        <button type="button" onClick={() => setView('payments')} className={`px-3 py-1.5 rounded-lg text-sm font-semibold ${view === 'payments' ? 'bg-indigo-600 text-white' : 'bg-slate-800 text-slate-300'}`}>Payment history</button>
      </div>
    </div>

    <form onSubmit={applyFilters} className="bg-slate-900 border border-slate-800 rounded-xl p-4 flex flex-wrap gap-3 items-end text-xs">
      <label className="flex flex-col gap-1 text-slate-300">
        Search (invoice / customer / PC / ref)
        <input type="search" value={searchInput} onChange={e => setSearchInput(e.target.value)} placeholder="INV-..., customer, PC-01" className="rounded border border-slate-700 bg-slate-950 px-2.5 py-1.5 text-sm text-white" />
      </label>
      {view === 'invoices' ? (
        <label className="flex flex-col gap-1 text-slate-300">
          Invoice status
          <select value={statusFilter} onChange={e => setStatusFilter(e.target.value)} className="rounded border border-slate-700 bg-slate-950 px-2.5 py-1.5 text-sm text-white">
            <option value="">All statuses</option>
            <option value="ISSUED">ISSUED</option>
            <option value="PARTIALLY_PAID">PARTIALLY_PAID</option>
            <option value="PAID">PAID</option>
            <option value="REFUNDED">REFUNDED</option>
            <option value="CANCELLED">CANCELLED</option>
          </select>
        </label>
      ) : (
        <>
          <label className="flex flex-col gap-1 text-slate-300">
            Payment status
            <select value={paymentStatusFilter} onChange={e => setPaymentStatusFilter(e.target.value)} className="rounded border border-slate-700 bg-slate-950 px-2.5 py-1.5 text-sm text-white">
              <option value="">All</option>
              <option value="PAID">PAID</option>
              <option value="FAILED">FAILED</option>
              <option value="REFUNDED">REFUNDED</option>
            </select>
          </label>
          <label className="flex flex-col gap-1 text-slate-300">
            Method
            <select value={paymentMethodFilter} onChange={e => setPaymentMethodFilter(e.target.value)} className="rounded border border-slate-700 bg-slate-950 px-2.5 py-1.5 text-sm text-white">
              <option value="">All</option>
              <option value="CASH">CASH</option>
            </select>
          </label>
        </>
      )}
      <label className="flex flex-col gap-1 text-slate-300">
        Session ID
        <input type="text" value={sessionIdFilter} onChange={e => setSessionIdFilter(e.target.value)} placeholder="Session GUID" className="rounded border border-slate-700 bg-slate-950 px-2.5 py-1.5 text-sm text-white" />
      </label>
      <label className="flex flex-col gap-1 text-slate-300">
        Customer ID
        <input type="text" value={customerIdFilter} onChange={e => setCustomerIdFilter(e.target.value)} placeholder="Customer GUID" className="rounded border border-slate-700 bg-slate-950 px-2.5 py-1.5 text-sm text-white" />
      </label>
      <label className="flex flex-col gap-1 text-slate-300">
        From
        <input type="date" value={fromDate} onChange={e => setFromDate(e.target.value)} className="rounded border border-slate-700 bg-slate-950 px-2 py-1 text-sm text-white" />
      </label>
      <label className="flex flex-col gap-1 text-slate-300">
        To
        <input type="date" value={toDate} onChange={e => setToDate(e.target.value)} className="rounded border border-slate-700 bg-slate-950 px-2 py-1 text-sm text-white" />
      </label>
      <button type="submit" className="px-3 py-1.5 bg-indigo-600 rounded-lg text-white font-semibold">Apply filters</button>
      <button type="button" onClick={resetFilters} className="px-3 py-1.5 bg-slate-800 rounded-lg text-slate-300">Reset</button>
    </form>

    {error && <p role="alert" className="text-rose-400">{error}</p>}
    {feedback && <p role="status" className="text-emerald-400">{feedback}</p>}

    {view === 'invoices' ? (
      <>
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
      </>
    ) : (
      <>
        {paymentsLoading ? <p role="status">Loading payment history…</p> : payments.length === 0 ? <p className="text-slate-400">No payments found.</p> :
          <div className="bg-slate-900 border border-slate-800 rounded-xl overflow-x-auto"><table className="w-full text-sm text-left">
            <thead className="text-slate-400"><tr><th className="p-4">Timestamp</th><th>Invoice</th><th>Customer</th><th>Session / PC</th><th>Method</th><th>Type</th><th>Reference</th><th>Amount</th><th>Status</th><th>Actor</th></tr></thead>
            <tbody>{payments.map(p => (
              <tr className="border-t border-slate-800" key={p.id}>
                <td className="p-4">{new Date(p.paidAt).toLocaleString()}</td>
                <td>{p.invoiceNumber ?? p.invoiceId}</td>
                <td>{p.customerName ?? 'Guest'}</td>
                <td className="font-mono text-xs">{p.deviceCode ? `${p.deviceCode} · ` : ''}{p.sessionId.slice(0, 8)}</td>
                <td>{p.paymentMethod}</td>
                <td>{p.paymentType}</td>
                <td>{p.paymentReference ?? '—'}</td>
                <td>{p.currency} {p.amount.toFixed(2)}</td>
                <td>{p.paymentStatus}</td>
                <td>{p.recordedByUsername ?? p.recordedByUserId ?? 'System'}</td>
              </tr>
            ))}</tbody>
          </table></div>}
        <div className="flex gap-4"><button disabled={paymentOffset === 0} onClick={() => setPaymentOffset(Math.max(0, paymentOffset - 50))}>Previous</button><button disabled={payments.length < 50} onClick={() => setPaymentOffset(paymentOffset + 50)}>Next</button></div>
      </>
    )}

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
      <p>Subtotal: {selected.currency} {selected.subtotal.toFixed(2)} · Discount: {selected.discountAmount.toFixed(2)} · Tax {selected.taxMethod === 'EXCLUSIVE' ? 'added' : 'included'}: {selected.taxAmount.toFixed(2)} {selected.taxPercentageSnapshot == null ? '(rate unavailable)' : `(${selected.taxPercentageSnapshot}%)`}</p>
      <p>Total: {selected.currency} {selected.totalAmount.toFixed(2)} · Paid: {paid.toFixed(2)} · Balance: {balance.toFixed(2)} · {selected.invoiceStatus}</p>
      <h3 className="font-semibold">Payment history</h3>
      {selected.payments?.length ? selected.payments.map(p => (
        <p key={p.id}>
          {new Date(p.paidAt).toLocaleString()} — {p.paymentMethod} {p.paymentType ? `(${p.paymentType}) ` : ''}{p.amount.toFixed(2)} ({p.paymentStatus})
          {p.paymentReference ? ` · Ref: ${p.paymentReference}` : ''}
          {p.recordedByUsername ? ` · By ${p.recordedByUsername}` : ''}
        </p>
      )) : <p className="text-slate-400">No recorded payments.</p>}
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
            <input
              type="text"
              aria-label="Cash payment reference"
              value={cashReference}
              onChange={(e) => setCashReference(e.target.value)}
              placeholder="Receipt / note ref (optional)"
              className="w-44 rounded border border-slate-700 bg-slate-950 px-2 py-1 text-sm text-white"
            />
            <button disabled={saving || balance <= 0} onClick={() => void confirmCash()} className="px-4 py-2 bg-emerald-700 rounded-lg disabled:opacity-50">{saving ? 'Recording…' : 'Confirm cash received'}</button>
            {selected.customerId && (
              <button disabled={saving || balance <= 0} onClick={() => void confirmWalletDebit()} className="px-4 py-2 bg-indigo-700 hover:bg-indigo-600 rounded-lg disabled:opacity-50">
                Pay with Prepaid Wallet{customerWallet?.provisioned ? ` (${customerWallet.currency} ${customerWallet.balance.toFixed(2)})` : ''}
              </button>
            )}
            <button disabled={saving || balance <= 0} onClick={() => void recordFailure()} className="px-4 py-2 bg-rose-800 rounded-lg disabled:opacity-50">Record payment failure</button>
          </div>
          <p className="text-xs text-slate-400">
            {PREPAID_WALLET_STATUS.label}: {selected.customerId ? (customerWallet?.provisioned ? `Wallet balance ${customerWallet.currency} ${customerWallet.balance.toFixed(2)}.` : PREPAID_WALLET_STATUS.detail) : 'Guest session (wallet unavailable without registered customer).'} UPI, Card &amp; Split settlement remain disabled until gateway endpoints are implemented.
          </p>
        </div>
      )}
      {canRefund && ['PAID', 'PARTIALLY_PAID'].includes(selected.invoiceStatus) && selected.payments?.every(p => p.paymentMethod === 'CASH') && (
        <div className="flex flex-wrap items-center gap-3 pt-2">
          <input
            type="text"
            aria-label="Refund reason"
            value={refundReason}
            onChange={e => setRefundReason(e.target.value)}
            placeholder="Refund reason / reference (optional)"
            className="w-60 rounded border border-slate-700 bg-slate-950 px-2.5 py-1.5 text-sm text-white"
          />
          <button disabled={saving || paid <= 0} onClick={() => void confirmRefund()} className="px-4 py-2 bg-amber-700 rounded-lg disabled:opacity-50">{saving ? 'Recording…' : 'Confirm cash returned'}</button>
        </div>
      )}
      {canRefund && ['PAID', 'PARTIALLY_PAID'].includes(selected.invoiceStatus) && selected.payments?.some(p => p.paymentMethod === 'WALLET' && (p.paymentStatus === 'PAID' || p.paymentStatus === 'REFUNDED')) && (
        <div className="flex flex-wrap items-center gap-3 pt-2">
          <input
            type="text"
            aria-label="Wallet refund reason"
            value={refundReason}
            onChange={e => setRefundReason(e.target.value)}
            placeholder="Wallet refund reason"
            className="w-60 rounded border border-slate-700 bg-slate-950 px-2.5 py-1.5 text-sm text-white"
          />
          <button disabled={saving} onClick={() => void confirmWalletRefund()} className="px-4 py-2 bg-amber-700 rounded-lg disabled:opacity-50">
            {saving ? 'Recording…' : 'Refund to Prepaid Wallet'}
          </button>
        </div>
      )}
      {canRefund && selected.invoiceStatus === 'ISSUED' && paid <= 0 && (
        <div className="flex flex-wrap items-center gap-3 pt-2 border-t border-slate-800">
          <input
            type="text"
            aria-label="Void reason"
            value={voidReason}
            onChange={e => setVoidReason(e.target.value)}
            placeholder="Reason for voiding unpaid invoice"
            className="w-60 rounded border border-slate-700 bg-slate-950 px-2.5 py-1.5 text-sm text-white"
          />
          <button disabled={saving} onClick={() => void handleVoid()} className="px-4 py-2 bg-slate-700 hover:bg-slate-600 rounded-lg disabled:opacity-50">Void invoice</button>
        </div>
      )}
      {selected.payments?.some(p => p.paymentStatus === 'PAID' || p.paymentStatus === 'REFUNDED') && (
        <div className="flex flex-wrap gap-3 pt-2">
          <button type="button" onClick={() => setReceiptInvoice(selected)} className="px-4 py-2 bg-indigo-700 hover:bg-indigo-600 rounded-lg text-sm font-semibold">
            View / Print Receipt
          </button>
          <button type="button" onClick={() => void openReceipt()} className="px-3.5 py-1.5 bg-slate-800 hover:bg-slate-700 rounded-lg text-xs font-semibold">View server receipt</button>
          <button type="button" onClick={() => void downloadPdf()} className="px-3.5 py-1.5 bg-sky-800 hover:bg-sky-700 rounded-lg text-xs font-semibold">Download PDF</button>
        </div>
      )}
    </section>}
    {receiptInvoice && (
      <ReceiptDialog
        business="Gaming Cafe"
        title={`Receipt ${receiptInvoice.invoiceNumber}`}
        receipts={[toInvoiceReceipt(receiptInvoice)]}
        close={() => setReceiptInvoice(null)}
      />
    )}
    {activeReceipt && <ReceiptDialog business={activeReceipt.business} receipts={[activeReceipt.receipt]} close={() => setActiveReceipt(null)} />}
  </div>;
};
