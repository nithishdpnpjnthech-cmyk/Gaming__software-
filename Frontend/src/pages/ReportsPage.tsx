import React, { useCallback, useEffect, useState } from 'react';
import { apiClient } from '../services/api';
import { readApiError } from '../services/api-error';
import { useLatestRequest } from '../hooks/useLatestRequest';
import { endOfDayUtc, startOfDayUtc } from '../services/date-range';

interface BranchOption {
  id: string;
  code: string;
  name: string;
  isActive: boolean;
}

interface BranchBreakdownRow {
  branchId: string;
  branchCode: string;
  branchName: string;
  sessionCount: number;
  confirmedRevenue: number;
  invoicedTotal: number;
  outstandingBalanceTotal: number;
}

interface ReportSummary {
  range: string;
  branchId?: string | null;
  confirmedRevenue: number;
  invoicedTotal?: number;
  outstandingBalanceTotal?: number;
  openInvoicesCount?: number;
  paidInvoicesCount?: number;
  posOrderCount?: number;
  posSalesTotal?: number;
  totalSessions: number;
  activeSessions: number;
  totalDevices: number;
  maintenanceDevices: number;
  totalCustomers: number;
  activeRatesCount?: number;
  activePackagesCount?: number;
  activeStaffCount?: number;
  paymentMethodBreakdown?: { paymentMethod: string; netAmount: number; count: number }[];
  rateBreakdown?: { rateName: string; sessionCount: number; totalBilled: number }[];
  branchBreakdown?: BranchBreakdownRow[];
  dailySeries: { date: string; revenue: number }[];
}

// This endpoint is the newer operational report. Keep it alongside the verified
// branch/POS report above so the two report contracts remain available together.
interface OperationalAnalytics {
  grossSessionRevenue: number;
  grossPosRevenue: number;
  walletTopUpRevenue: number;
  totalExpenses: number;
  totalRefundsAndCancellations: number;
  netOperatingRevenue: number;
  reconciledCashInflow: number;
  customerAnalytics: {
    activeMemberships: number;
    totalWalletLiability: number;
    repeatCustomersInPeriod: number;
  };
}

interface InventoryReport {
  summary: {
    totalSkus: number;
    availableSkus: number;
    lowStockSkus: number;
    outOfStockSkus: number;
    totalUnitsOnHand: number;
    stockRetailValue: number;
    costValuationAvailable: boolean;
    valuationBasisNote: string;
    periodOrdersCount: number;
    periodSalesRevenue: number;
    periodUnitsSold: number;
    periodRestockedUnits: number;
    periodAdjustedNetUnits: number;
  };
  products: {
    productId: string;
    name: string;
    categoryName: string;
    sellingPrice: number;
    stockQuantity: number;
    stockRetailValue: number;
    isAvailable: boolean;
    lowStock: boolean;
  }[];
  movementsTotalCount: number;
  movements: {
    id: string;
    productName: string;
    movementType: string;
    quantityDelta: number;
    reason: string;
    recordedByUsername?: string | null;
    occurredAtUtc: string;
  }[];
}

export const ReportsPage: React.FC = () => {
  const [range, setRange] = useState<'day' | 'week' | 'month'>('week');
  const [branches, setBranches] = useState<BranchOption[]>([]);
  const [selectedBranchId, setSelectedBranchId] = useState('');
  const [fromDate, setFromDate] = useState('');
  const [toDate, setToDate] = useState('');
  const [appliedDates, setAppliedDates] = useState<{ fromUtc?: string; toUtc?: string }>({});

  const [summary, setSummary] = useState<ReportSummary | null>(null);
  const [analytics, setAnalytics] = useState<OperationalAnalytics | null>(null);
  const [inventory, setInventory] = useState<InventoryReport | null>(null);
  const [movementTypeFilter, setMovementTypeFilter] = useState('');
  const [error, setError] = useState('');
  const [inventoryError, setInventoryError] = useState('');
  const [analyticsError, setAnalyticsError] = useState('');
  const [exportError, setExportError] = useState('');
  const [exporting, setExporting] = useState(false);
  const [loading, setLoading] = useState(true);

  useEffect(() => {
    const controller = new AbortController();
    apiClient.get<BranchOption[]>('/reports/branches', { signal: controller.signal })
      .then(res => {
        if (Array.isArray(res?.data)) setBranches(res.data);
      })
      .catch(() => {
        // Optional metadata load; report summary handles missing branch dropdown cleanly.
      });
    return () => controller.abort();
  }, []);

  const beginRequest = useLatestRequest();

  // Rebuilt only when the range, branch, dates or movement filter change, so the effect below runs exactly then. A load
  // that has been superseded stops at its next step and writes nothing, so a slow answer for the previous range can no
  // longer replace (or fail over) the report for the current one.
  const load = useCallback(async () => {
    const isCurrent = beginRequest();
    setLoading(true);
    setError('');
    setInventoryError('');
    setAnalyticsError('');
    try {
      const summaryParams: Record<string, string | undefined> = {
        range,
        branchId: selectedBranchId || undefined,
        fromUtc: appliedDates.fromUtc,
        toUtc: appliedDates.toUtc,
      };
      const summaryRes = await apiClient.get<ReportSummary>('/reports/summary', { params: summaryParams });
      if (!isCurrent()) return;
      setSummary(summaryRes.data);
    } catch (err) {
      if (!isCurrent()) return;
      setError(readApiError(err).message || 'Could not load reports from backend.');
      setSummary(null);
    }

    try {
      const analyticsRes = await apiClient.get<OperationalAnalytics>('/reports/analytics', {
        params: {
          range,
          branchId: selectedBranchId || undefined,
          fromUtc: appliedDates.fromUtc,
          toUtc: appliedDates.toUtc,
        },
      });
      if (!isCurrent()) return;
      // Only render the finance block for a real analytics payload (never for an empty or partial body).
      const payload = analyticsRes?.data;
      setAnalytics(payload && typeof payload.netOperatingRevenue === 'number' && payload.customerAnalytics ? payload : null);
    } catch (err) {
      if (!isCurrent()) return;
      setAnalytics(null);
      setAnalyticsError(readApiError(err).message || 'Could not load the operational finance report.');
    }

    try {
      const invRes = await apiClient.get<InventoryReport>('/reports/inventory', {
        params: {
          fromUtc: appliedDates.fromUtc,
          toUtc: appliedDates.toUtc,
          movementType: movementTypeFilter || undefined,
          limit: 50,
        },
      });
      if (!isCurrent()) return;
      if (invRes?.data?.summary) {
        setInventory(invRes.data);
      } else {
        setInventory(null);
      }
    } catch (err) {
      if (isCurrent()) setInventoryError(readApiError(err).message || 'Could not load inventory report.');
    } finally {
      if (isCurrent()) setLoading(false);
    }
  }, [beginRequest, range, selectedBranchId, appliedDates, movementTypeFilter]);

  useEffect(() => {
    void load();
  }, [load]);

  const applyCustomDates = (e: React.FormEvent) => {
    e.preventDefault();
    setAppliedDates({
      fromUtc: fromDate ? startOfDayUtc(fromDate) : undefined,
      toUtc: toDate ? endOfDayUtc(toDate) : undefined,
    });
  };

  const clearCustomDates = () => {
    setFromDate('');
    setToDate('');
    setAppliedDates({});
  };

  const downloadCsv = async (path: string, params: Record<string, string | number | undefined>, filename: string) => {
    setExporting(true);
    setExportError('');
    try {
      const res = await apiClient.get<Blob>(path, { params, responseType: 'blob' });
      const blob = res.data instanceof Blob ? res.data : new Blob([String(res.data)], { type: 'text/csv;charset=utf-8;' });
      const url = URL.createObjectURL(blob);
      const link = document.createElement('a');
      link.href = url;
      link.download = filename;
      document.body.appendChild(link);
      link.click();
      link.remove();
      URL.revokeObjectURL(url);
    } catch (err) {
      setExportError(readApiError(err).message || 'Could not export CSV report.');
    } finally {
      setExporting(false);
    }
  };

  const exportCsv = () => {
    const days = range === 'day' ? 1 : range === 'month' ? 30 : 7;
    return downloadCsv(
      '/reports/export/sessions.csv',
      {
        days,
        branchId: selectedBranchId || undefined,
        fromUtc: appliedDates.fromUtc,
        toUtc: appliedDates.toUtc,
      },
      `gcms-sessions-${range}.csv`,
    );
  };

  const exportInventoryCsv = () =>
    downloadCsv('/reports/export/inventory.csv', {}, 'gcms-inventory.csv');

  const exportFinanceCsv = () =>
    downloadCsv(
      '/reports/export/finance.csv',
      {
        range,
        branchId: selectedBranchId || undefined,
        fromUtc: appliedDates.fromUtc,
        toUtc: appliedDates.toUtc,
      },
      `gcms-finance-${range}.csv`,
    );

  return (
    <div className="space-y-6">
      <div className="flex flex-wrap items-center justify-between gap-4">
        <div>
          <h1 className="text-2xl font-bold text-white">Reports &amp; Analytics</h1>
          <p className="text-sm text-slate-400">Verified M04 branch financial, session, billing, and POS inventory reports from PostgreSQL.</p>
        </div>
        <div className="flex flex-wrap items-center gap-2">
          {branches.length > 0 && (
            <select
              aria-label="Branch filter"
              value={selectedBranchId}
              onChange={e => setSelectedBranchId(e.target.value)}
              className="px-3 py-1.5 rounded-lg bg-slate-900 border border-slate-700 text-xs text-slate-200"
            >
              <option value="">All Branches</option>
              {branches.map(b => (
                <option key={b.id} value={b.id}>{b.name} ({b.code})</option>
              ))}
            </select>
          )}
          {(['day', 'week', 'month'] as const).map(r => (
            <button
              type="button"
              key={r}
              onClick={() => {
                setAppliedDates({});
                setFromDate('');
                setToDate('');
                setRange(r);
              }}
              className={`px-3 py-1.5 rounded-lg text-xs font-semibold uppercase ${range === r && !appliedDates.fromUtc && !appliedDates.toUtc ? 'bg-emerald-600 text-white' : 'bg-slate-800 text-slate-300'}`}
            >
              {r}
            </button>
          ))}
          <button
            type="button"
            disabled={exporting}
            onClick={() => void exportCsv()}
            className="px-3.5 py-1.5 rounded-lg text-xs font-semibold bg-sky-700 hover:bg-sky-600 text-white disabled:opacity-50"
          >
            {exporting ? 'Exporting…' : 'Export Sessions CSV'}
          </button>
          <button
            type="button"
            disabled={exporting}
            onClick={() => void exportInventoryCsv()}
            className="px-3.5 py-1.5 rounded-lg text-xs font-semibold bg-indigo-700 hover:bg-indigo-600 text-white disabled:opacity-50"
          >
            Export Inventory CSV
          </button>
          <button
            type="button"
            disabled={exporting}
            onClick={() => void exportFinanceCsv()}
            className="px-3.5 py-1.5 rounded-lg text-xs font-semibold bg-emerald-700 hover:bg-emerald-600 text-white disabled:opacity-50"
          >
            Export Finance CSV
          </button>
        </div>
      </div>

      <form onSubmit={applyCustomDates} className="flex flex-wrap items-end gap-3 bg-slate-900/70 border border-slate-800 rounded-xl p-4 text-xs">
        <label className="flex flex-col gap-1 text-slate-300">
          From date
          <input
            type="date"
            aria-label="Report from date"
            value={fromDate}
            onChange={e => setFromDate(e.target.value)}
            className="rounded border border-slate-700 bg-slate-950 px-2.5 py-1.5 text-slate-200"
          />
        </label>
        <label className="flex flex-col gap-1 text-slate-300">
          To date
          <input
            type="date"
            aria-label="Report to date"
            value={toDate}
            onChange={e => setToDate(e.target.value)}
            className="rounded border border-slate-700 bg-slate-950 px-2.5 py-1.5 text-slate-200"
          />
        </label>
        <button type="submit" className="px-3 py-1.5 rounded-lg bg-slate-700 hover:bg-slate-600 text-white font-semibold">Apply dates</button>
        {(appliedDates.fromUtc || appliedDates.toUtc) && (
          <button type="button" onClick={clearCustomDates} className="px-3 py-1.5 rounded-lg bg-slate-800 text-slate-300">Reset dates</button>
        )}
      </form>

      {error && <p role="alert" className="p-3 bg-rose-500/10 border border-rose-500/30 text-rose-400 text-xs rounded-lg">{error}</p>}
      {exportError && <p role="alert" className="p-3 bg-rose-500/10 border border-rose-500/30 text-rose-400 text-xs rounded-lg">{exportError}</p>}
      {analyticsError && <p role="alert" className="p-3 bg-rose-500/10 border border-rose-500/30 text-rose-400 text-xs rounded-lg">{analyticsError}</p>}

      {loading ? <p role="status" className="text-slate-400">Loading analytics…</p> : summary && (
        <>
          <div className="grid grid-cols-1 sm:grid-cols-2 lg:grid-cols-4 gap-4">
            <div className="bg-slate-900 border border-slate-800 rounded-xl p-5">
              <div className="text-xs text-slate-400 uppercase">Confirmed Revenue</div>
              <div className="text-2xl font-bold text-emerald-400 mt-1">INR {summary.confirmedRevenue.toFixed(2)}</div>
              {typeof summary.posSalesTotal === 'number' && (
                <div className="text-xs text-slate-400 mt-1">POS Sales: INR {summary.posSalesTotal.toFixed(2)} ({summary.posOrderCount ?? 0} orders)</div>
              )}
            </div>
            <div className="bg-slate-900 border border-slate-800 rounded-xl p-5">
              <div className="text-xs text-slate-400 uppercase">Invoiced ({summary.range})</div>
              <div className="text-2xl font-bold text-white mt-1">INR {(summary.invoicedTotal ?? 0).toFixed(2)}</div>
              <div className="text-xs text-slate-400 mt-1">
                Outstanding: INR {(summary.outstandingBalanceTotal ?? 0).toFixed(2)} ({summary.openInvoicesCount ?? 0} open / {summary.paidInvoicesCount ?? 0} paid)
              </div>
            </div>
            <div className="bg-slate-900 border border-slate-800 rounded-xl p-5">
              <div className="text-xs text-slate-400 uppercase">Sessions ({summary.range})</div>
              <div className="text-2xl font-bold text-white mt-1">{summary.totalSessions} ({summary.activeSessions} active)</div>
              <div className="text-xs text-slate-400 mt-1">
                PCs: {summary.totalDevices} ({summary.maintenanceDevices} maint)
              </div>
            </div>
            <div className="bg-slate-900 border border-slate-800 rounded-xl p-5">
              <div className="text-xs text-slate-400 uppercase">Customers / Staff / Rates</div>
              <div className="text-2xl font-bold text-white mt-1">{summary.totalCustomers} Customers</div>
              <div className="text-xs text-slate-400 mt-1">
                {summary.activeStaffCount ?? 0} active staff · {summary.activeRatesCount ?? 0} rates · {summary.activePackagesCount ?? 0} packages
              </div>
            </div>
          </div>

          {analytics && (
            <div className="bg-slate-900 border border-slate-800 rounded-xl p-5">
              <h2 className="text-base font-bold text-white mb-3">Operational Finance &amp; Customer Health</h2>
              <div className="grid grid-cols-2 md:grid-cols-4 gap-3 text-xs">
                <div className="rounded-lg bg-slate-950 p-3 border border-slate-800"><div className="text-slate-400">Session / POS Revenue</div><div className="text-lg font-bold text-emerald-400">INR {(analytics.grossSessionRevenue + analytics.grossPosRevenue).toFixed(2)}</div></div>
                <div className="rounded-lg bg-slate-950 p-3 border border-slate-800"><div className="text-slate-400">Expenses / Refunds</div><div className="text-lg font-bold text-rose-300">INR {(analytics.totalExpenses + analytics.totalRefundsAndCancellations).toFixed(2)}</div></div>
                <div className="rounded-lg bg-slate-950 p-3 border border-slate-800"><div className="text-slate-400">Net / Cash Inflow</div><div className="text-lg font-bold text-white">INR {analytics.netOperatingRevenue.toFixed(2)} / {analytics.reconciledCashInflow.toFixed(2)}</div></div>
                <div className="rounded-lg bg-slate-950 p-3 border border-slate-800"><div className="text-slate-400">Memberships / Wallet Liability</div><div className="text-lg font-bold text-indigo-300">{analytics.customerAnalytics.activeMemberships} / INR {analytics.customerAnalytics.totalWalletLiability.toFixed(2)}</div><div className="text-slate-500 mt-1">Repeat customers: {analytics.customerAnalytics.repeatCustomersInPeriod}</div></div>
              </div>
            </div>
          )}

          {summary.branchBreakdown && summary.branchBreakdown.length > 0 && (
            <div className="bg-slate-900 border border-slate-800 rounded-xl p-5">
              <h2 className="text-base font-bold text-white mb-3">Branch Breakdown</h2>
              <table className="w-full text-sm text-left">
                <thead className="text-slate-400 border-b border-slate-800">
                  <tr>
                    <th className="py-2">Branch</th>
                    <th className="py-2">Sessions</th>
                    <th className="py-2 text-right">Confirmed Revenue</th>
                    <th className="py-2 text-right">Invoiced Total</th>
                    <th className="py-2 text-right">Outstanding</th>
                  </tr>
                </thead>
                <tbody>
                  {summary.branchBreakdown.map(b => (
                    <tr key={b.branchId} className="border-b border-slate-800/60">
                      <td className="py-2 text-white font-medium">{b.branchName} ({b.branchCode})</td>
                      <td className="py-2 text-slate-300">{b.sessionCount}</td>
                      <td className="py-2 text-right text-emerald-400 font-semibold">INR {b.confirmedRevenue.toFixed(2)}</td>
                      <td className="py-2 text-right text-slate-200">INR {b.invoicedTotal.toFixed(2)}</td>
                      <td className="py-2 text-right text-amber-300">INR {b.outstandingBalanceTotal.toFixed(2)}</td>
                    </tr>
                  ))}
                </tbody>
              </table>
            </div>
          )}

          <div className="grid grid-cols-1 md:grid-cols-2 gap-4">
            <div className="bg-slate-900 border border-slate-800 rounded-xl p-5">
              <h2 className="text-base font-bold text-white mb-3">Payment Method Breakdown</h2>
              {summary.paymentMethodBreakdown && summary.paymentMethodBreakdown.length > 0 ? (
                <table className="w-full text-sm text-left">
                  <thead className="text-slate-400 border-b border-slate-800">
                    <tr><th className="py-2">Method</th><th className="py-2">Count</th><th className="py-2 text-right">Net Amount</th></tr>
                  </thead>
                  <tbody>
                    {summary.paymentMethodBreakdown.map(m => (
                      <tr key={m.paymentMethod} className="border-b border-slate-800/60">
                        <td className="py-2 text-white font-medium">{m.paymentMethod}</td>
                        <td className="py-2 text-slate-400">{m.count}</td>
                        <td className="py-2 text-right text-emerald-400 font-semibold">INR {m.netAmount.toFixed(2)}</td>
                      </tr>
                    ))}
                  </tbody>
                </table>
              ) : (
                <p className="text-xs text-slate-500">No settled payments in this range.</p>
              )}
            </div>

            <div className="bg-slate-900 border border-slate-800 rounded-xl p-5">
              <h2 className="text-base font-bold text-white mb-3">Pricing Rate Utilization</h2>
              {summary.rateBreakdown && summary.rateBreakdown.length > 0 ? (
                <table className="w-full text-sm text-left">
                  <thead className="text-slate-400 border-b border-slate-800">
                    <tr><th className="py-2">Rate Plan</th><th className="py-2">Sessions</th><th className="py-2 text-right">Billed Total</th></tr>
                  </thead>
                  <tbody>
                    {summary.rateBreakdown.map(r => (
                      <tr key={r.rateName} className="border-b border-slate-800/60">
                        <td className="py-2 text-white font-medium">{r.rateName}</td>
                        <td className="py-2 text-slate-400">{r.sessionCount}</td>
                        <td className="py-2 text-right text-emerald-400 font-semibold">INR {r.totalBilled.toFixed(2)}</td>
                      </tr>
                    ))}
                  </tbody>
                </table>
              ) : (
                <p className="text-xs text-slate-500">No billed sessions in this range.</p>
              )}
            </div>
          </div>

          <div className="bg-slate-900 border border-slate-800 rounded-xl p-5">
            <h2 className="text-base font-bold text-white mb-4">Daily Revenue Breakdown</h2>
            <table className="w-full text-sm text-left">
              <thead className="text-slate-400 border-b border-slate-800">
                <tr><th className="py-2">Date</th><th className="py-2">Confirmed Revenue (INR)</th></tr>
              </thead>
              <tbody>
                {summary.dailySeries.map(d => (
                  <tr key={d.date} className="border-b border-slate-800/60">
                    <td className="py-2 font-mono text-slate-300">{d.date}</td>
                    <td className="py-2 text-emerald-400 font-semibold">{d.revenue.toFixed(2)}</td>
                  </tr>
                ))}
              </tbody>
            </table>
          </div>
        </>
      )}

      {inventoryError && <p role="alert" className="p-3 bg-rose-500/10 border border-rose-500/30 text-rose-400 text-xs rounded-lg">{inventoryError}</p>}
      {inventory && (
        <div className="space-y-4">
          <div className="bg-slate-900 border border-slate-800 rounded-xl p-5 space-y-4">
            <div className="flex flex-wrap items-center justify-between gap-2">
              <div>
                <h2 className="text-base font-bold text-white">POS Inventory &amp; Stock Movements</h2>
                <p className="text-xs text-slate-400">{inventory.summary.valuationBasisNote}</p>
              </div>
              <select
                aria-label="Stock movement filter"
                value={movementTypeFilter}
                onChange={e => setMovementTypeFilter(e.target.value)}
                className="px-3 py-1.5 rounded-lg bg-slate-950 border border-slate-700 text-xs text-slate-200"
              >
                <option value="">All movements</option>
                <option value="SALE">SALE</option>
                <option value="RESTOCK">RESTOCK</option>
                <option value="ADJUSTMENT">ADJUSTMENT</option>
                <option value="REVERSAL">REVERSAL</option>
              </select>
            </div>

            <div className="grid grid-cols-2 sm:grid-cols-4 gap-3 text-xs">
              <div className="rounded-lg bg-slate-950 p-3 border border-slate-800">
                <div className="text-slate-400">Stock Retail Valuation</div>
                <div className="text-lg font-bold text-emerald-400 mt-0.5">INR {inventory.summary.stockRetailValue.toFixed(2)}</div>
              </div>
              <div className="rounded-lg bg-slate-950 p-3 border border-slate-800">
                <div className="text-slate-400">SKUs / Low Stock / Out</div>
                <div className="text-lg font-bold text-white mt-0.5">{inventory.summary.totalSkus} / {inventory.summary.lowStockSkus} / {inventory.summary.outOfStockSkus}</div>
              </div>
              <div className="rounded-lg bg-slate-950 p-3 border border-slate-800">
                <div className="text-slate-400">Units On Hand</div>
                <div className="text-lg font-bold text-white mt-0.5">{inventory.summary.totalUnitsOnHand}</div>
              </div>
              <div className="rounded-lg bg-slate-950 p-3 border border-slate-800">
                <div className="text-slate-400">Period Units Sold / Restocked</div>
                <div className="text-lg font-bold text-white mt-0.5">{inventory.summary.periodUnitsSold} / {inventory.summary.periodRestockedUnits}</div>
              </div>
            </div>

            {inventory.products.length > 0 && (
              <div className="overflow-x-auto">
                <table className="w-full text-sm text-left">
                  <thead className="text-slate-400 border-b border-slate-800">
                    <tr>
                      <th className="py-2">Product</th>
                      <th className="py-2">Category</th>
                      <th className="py-2 text-right">Price</th>
                      <th className="py-2 text-right">Stock Qty</th>
                      <th className="py-2 text-right">Retail Value</th>
                    </tr>
                  </thead>
                  <tbody>
                    {inventory.products.map(p => (
                      <tr key={p.productId} className="border-b border-slate-800/60">
                        <td className="py-2 text-white font-medium">{p.name}{p.lowStock ? ' (Low)' : ''}</td>
                        <td className="py-2 text-slate-400">{p.categoryName}</td>
                        <td className="py-2 text-right text-slate-300">INR {p.sellingPrice.toFixed(2)}</td>
                        <td className="py-2 text-right text-white">{p.stockQuantity}</td>
                        <td className="py-2 text-right text-emerald-400">INR {p.stockRetailValue.toFixed(2)}</td>
                      </tr>
                    ))}
                  </tbody>
                </table>
              </div>
            )}

            {inventory.movements.length > 0 && (
              <div className="overflow-x-auto pt-2 border-t border-slate-800">
                <h3 className="text-sm font-semibold text-white mb-2">Recent Stock Movements ({inventory.movementsTotalCount})</h3>
                <table className="w-full text-xs text-left">
                  <thead className="text-slate-400 border-b border-slate-800">
                    <tr>
                      <th className="py-2">Time</th>
                      <th className="py-2">Product</th>
                      <th className="py-2">Type</th>
                      <th className="py-2 text-right">Delta</th>
                      <th className="py-2">Reason</th>
                      <th className="py-2">Actor</th>
                    </tr>
                  </thead>
                  <tbody>
                    {inventory.movements.map(m => (
                      <tr key={m.id} className="border-b border-slate-800/60">
                        <td className="py-2 text-slate-400">{new Date(m.occurredAtUtc).toLocaleString()}</td>
                        <td className="py-2 text-white">{m.productName}</td>
                        <td className="py-2 font-mono text-slate-300">{m.movementType}</td>
                        <td className="py-2 text-right font-semibold text-white">{m.quantityDelta > 0 ? `+${m.quantityDelta}` : m.quantityDelta}</td>
                        <td className="py-2 text-slate-300">{m.reason}</td>
                        <td className="py-2 text-slate-400">{m.recordedByUsername ?? 'System'}</td>
                      </tr>
                    ))}
                  </tbody>
                </table>
              </div>
            )}
          </div>
        </div>
      )}
    </div>
  );
};
