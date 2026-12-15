import React, { useCallback, useEffect, useState } from 'react';
import { devices as deviceService } from '../services/devices';
import { readApiError } from '../services/api-error';
import { AuditLog } from '../types';
import { RefreshCw, User } from 'lucide-react';
import { ListPager, ListToolbar, useList } from '../components/ListControls';
import { useLatestRequest } from '../hooks/useLatestRequest';
import { endOfDayUtc, startOfDayUtc } from '../services/date-range';

const targetTypes = ['', 'Customer', 'User', 'SessionRate', 'SessionPackage', 'SystemSetting', 'SessionInvoice', 'Device', 'GamingSession'];

export const AuditLogsPage: React.FC = () => {
  const [logs, setLogs] = useState<AuditLog[]>([]);
  const [isLoading, setIsLoading] = useState(true);
  const [errorMessage, setErrorMessage] = useState('');
  const [offset, setOffset] = useState(0);
  const [pageSize, setPageSize] = useState(50);
  const [targetType, setTargetType] = useState('');
  const [actionFilter, setActionFilter] = useState('');
  const [searchQuery, setSearchQuery] = useState('');
  const [fromDate, setFromDate] = useState('');
  const [toDate, setToDate] = useState('');

  const list = useList(logs, {
    text: log => [log.username, log.action, log.targetType, log.targetId, log.details],
    filters: [
      { label: 'Action', get: log => log.action },
      { label: 'Administrator', get: log => log.username || 'System' },
    ],
  });

  const beginRequest = useLatestRequest();

  // Rebuilt only when a filter, the page or the page size changes, so the effect below runs exactly then. Every call (a
  // filter change, a keystroke in the search box or the Refresh button) supersedes the one before it, so a slow answer
  // to an older search can no longer replace the rows for the current one.
  const fetchLogs = useCallback(async () => {
    const isCurrent = beginRequest();
    setIsLoading(true);
    setErrorMessage('');
    try {
      const res = await deviceService.auditLog({
        offset,
        limit: pageSize,
        targetType: targetType || undefined,
        action: actionFilter.trim() || undefined,
        search: searchQuery.trim() || undefined,
        fromUtc: fromDate ? startOfDayUtc(fromDate) : undefined,
        toUtc: toDate ? endOfDayUtc(toDate) : undefined,
      });
      if (isCurrent()) setLogs(res);
    } catch (err) {
      if (isCurrent()) setErrorMessage(readApiError(err).message || 'Unable to load audit logs.');
    } finally {
      if (isCurrent()) setIsLoading(false);
    }
  }, [beginRequest, offset, pageSize, targetType, actionFilter, searchQuery, fromDate, toDate]);

  useEffect(() => {
    void fetchLogs();
  }, [fetchLogs]);

  const pageNumber = Math.floor(offset / pageSize) + 1;

  return (
    <div className="space-y-6">
      <div className="flex items-center justify-between">
        <div>
          <h1 className="text-2xl font-bold text-white tracking-tight">Administrative Audit Logs</h1>
          <p className="text-sm text-slate-400 mt-1">
            Server-recorded customer, staff, role, pricing, tax, policy, and device audit events.
          </p>
        </div>
        <button
          type="button"
          onClick={() => void fetchLogs()}
          className="flex items-center gap-2 px-3.5 py-2 rounded-lg bg-slate-900 border border-slate-800 hover:bg-slate-800 text-xs font-semibold text-slate-300"
        >
          <RefreshCw className={`w-3.5 h-3.5 ${isLoading ? 'animate-spin' : ''}`} />
          Refresh
        </button>
      </div>

      {errorMessage && (
        <p role="alert" className="p-3 bg-rose-500/10 border border-rose-500/30 text-rose-400 text-xs rounded-lg">
          Unable to refresh audit logs: {errorMessage}
        </p>
      )}

      <div className="grid grid-cols-1 sm:grid-cols-3 lg:grid-cols-6 gap-3 bg-slate-900 border border-slate-800 rounded-xl p-4 text-xs">
        <label className="block space-y-1">
          <span className="text-slate-400">Server Search</span>
          <input
            aria-label="Audit server search"
            value={searchQuery}
            onChange={e => { setSearchQuery(e.target.value); setOffset(0); }}
            placeholder="Actor, action or details"
            className="w-full px-3 py-2 bg-slate-950 border border-slate-700 rounded-lg text-white"
          />
        </label>
        <label className="block space-y-1">
          <span className="text-slate-400">Target Entity</span>
          <select
            aria-label="Audit target type"
            value={targetType}
            onChange={e => { setTargetType(e.target.value); setOffset(0); }}
            className="w-full px-3 py-2 bg-slate-950 border border-slate-700 rounded-lg text-white"
          >
            {targetTypes.map(t => (
              <option key={t || 'ALL'} value={t}>{t || 'All Targets'}</option>
            ))}
          </select>
        </label>
        <label className="block space-y-1">
          <span className="text-slate-400">Action Filter</span>
          <input
            aria-label="Audit action filter"
            value={actionFilter}
            onChange={e => { setActionFilter(e.target.value); setOffset(0); }}
            placeholder="e.g. SESSION_RATE, USER_"
            className="w-full px-3 py-2 bg-slate-950 border border-slate-700 rounded-lg text-white"
          />
        </label>
        <label className="block space-y-1">
          <span className="text-slate-400">From Date</span>
          <input
            aria-label="Audit from date"
            type="date"
            value={fromDate}
            onChange={e => { setFromDate(e.target.value); setOffset(0); }}
            className="w-full px-3 py-2 bg-slate-950 border border-slate-700 rounded-lg text-white"
          />
        </label>
        <label className="block space-y-1">
          <span className="text-slate-400">To Date</span>
          <input
            aria-label="Audit to date"
            type="date"
            value={toDate}
            onChange={e => { setToDate(e.target.value); setOffset(0); }}
            className="w-full px-3 py-2 bg-slate-950 border border-slate-700 rounded-lg text-white"
          />
        </label>
        <label className="block space-y-1">
          <span className="text-slate-400">Page Size</span>
          <select
            aria-label="Audit page size"
            value={pageSize}
            onChange={e => { setPageSize(Number(e.target.value)); setOffset(0); }}
            className="w-full px-3 py-2 bg-slate-950 border border-slate-700 rounded-lg text-white"
          >
            <option value={25}>25</option>
            <option value={50}>50</option>
            <option value={100}>100</option>
          </select>
        </label>
      </div>

      <ListToolbar list={list} placeholder="Quick filter within current page" />

      <div className="bg-slate-900 border border-slate-800 rounded-xl overflow-hidden shadow-sm">
        <table className="w-full text-left text-xs">
          <thead className="bg-slate-950/50 text-slate-400 border-b border-slate-800 uppercase font-semibold">
            <tr>
              <th className="px-5 py-3.5">Administrator</th>
              <th className="px-5 py-3.5">Action</th>
              <th className="px-5 py-3.5">Target</th>
              <th className="px-5 py-3.5">Details</th>
              <th className="px-5 py-3.5 text-right">Timestamp</th>
            </tr>
          </thead>
          <tbody className="divide-y divide-slate-800/60 font-mono text-slate-300">
            {list.rows.length > 0 ? (
              list.rows.map((log) => (
                <tr key={log.id} className="hover:bg-slate-800/30">
                  <td className="px-5 py-3.5 text-white flex items-center gap-2">
                    <User className="w-3.5 h-3.5 text-slate-500" />
                    <span>{log.username || 'System'}</span>
                  </td>
                  <td className="px-5 py-3.5 font-bold text-emerald-400">{log.action}</td>
                  <td className="px-5 py-3.5 text-slate-400">
                    {log.targetType} {log.targetId ? `(${log.targetId.substring(0, 8)})` : ''}
                  </td>
                  <td className="px-5 py-3.5 text-slate-400 max-w-md truncate">{log.details || '—'}</td>
                  <td className="px-5 py-3.5 text-right text-slate-500" title={log.occurredAt}>
                    {new Date(log.occurredAt).toLocaleString()}
                  </td>
                </tr>
              ))
            ) : (
              <tr>
                <td colSpan={5} className="py-12 text-center text-slate-500 font-sans">
                  {errorMessage ? 'Audit logs are unavailable.' : isLoading ? 'Loading audit logs…' : logs.length ? 'No audit logs match your search or filters.' : 'No audit logs recorded yet.'}
                </td>
              </tr>
            )}
          </tbody>
        </table>
      </div>
      <div className="flex flex-wrap items-center justify-between gap-3 text-xs text-slate-400">
        <div className="flex items-center gap-3">
          <button
            type="button"
            disabled={isLoading || offset === 0}
            onClick={() => setOffset(Math.max(0, offset - pageSize))}
            className="px-3 py-1.5 rounded bg-slate-900 border border-slate-800 disabled:opacity-40"
          >
            Previous Server Page
          </button>
          <span>Server Page {pageNumber} ({logs.length} fetched)</span>
          <button
            type="button"
            disabled={isLoading || logs.length < pageSize}
            onClick={() => setOffset(offset + pageSize)}
            className="px-3 py-1.5 rounded bg-slate-900 border border-slate-800 disabled:opacity-40"
          >
            Next Server Page
          </button>
        </div>
        <ListPager list={list} />
      </div>
    </div>
  );
};
