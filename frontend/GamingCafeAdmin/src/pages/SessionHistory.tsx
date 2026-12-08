import { useState } from 'react';
import { useQuery } from '@tanstack/react-query';
import { DataTable, money, type Column } from '../../shared-ui/src/ui';
import { apiClient } from '../services/api';
import { readApiError } from '../services/api-error';
import type { GamingSession } from '../types';

export const sessionHistoryKey = ['session-manager', 'history'] as const;

const statuses = ['CREATED', 'ACTIVE', 'PAUSED', 'COMPLETED', 'CANCELLED', 'TERMINATED'] as const satisfies readonly GamingSession['sessionStatus'][];
const limits = [25, 50, 100];
const unavailable = '—';
const dateTime = new Intl.DateTimeFormat(undefined, { dateStyle: 'medium', timeStyle: 'medium' });

export function formatSessionTime(value?: string | null) {
  const timestamp = value ? Date.parse(value) : NaN;
  return Number.isFinite(timestamp) ? dateTime.format(timestamp) : unavailable;
}

function formatElapsed(seconds?: number | null) {
  if (typeof seconds !== 'number' || !Number.isFinite(seconds) || seconds < 0) return unavailable;
  const minutes = Math.floor(seconds / 60);
  return `${Math.floor(minutes / 60)}h ${minutes % 60}m ${Math.floor(seconds) % 60}s`;
}

const columns: Column<GamingSession>[] = [
  { label: 'Session ID', value: session => session.id },
  { label: 'Customer', value: session => session.customerName || unavailable },
  { label: 'Device / station', value: session => session.deviceDisplayName || session.deviceCode || session.deviceId || unavailable },
  { label: 'Lifecycle status', value: session => session.sessionStatus || unavailable },
  { label: 'Actual start time', value: session => session.startTimeUtc ?? '', render: session => formatSessionTime(session.startTimeUtc) },
  { label: 'Actual end time', value: session => session.actualEndTimeUtc ?? '', render: session => formatSessionTime(session.actualEndTimeUtc) },
  { label: 'Elapsed duration', value: session => session.elapsedSeconds ?? '', render: session => formatElapsed(session.elapsedSeconds) },
  { label: 'Total amount', value: session => session.totalAmount ?? '', render: session => Number.isFinite(session.totalAmount) ? money(session.totalAmount) : unavailable },
  { label: 'Payment status', value: session => session.paymentStatus?.replace(/_/g, ' ') || unavailable },
  { label: 'Payment method', value: session => session.paymentMethod || unavailable },
];

export function SessionHistory() {
  const [status, setStatus] = useState('');
  const [limit, setLimit] = useState(100);
  const [search, setSearch] = useState('');
  const history = useQuery({
    queryKey: [...sessionHistoryKey, status, limit],
    queryFn: async ({ signal }) => (await apiClient.get<GamingSession[]>('/sessions', {
      params: { status: status || undefined, limit },
      signal,
    })).data,
  });
  const term = search.trim().toLowerCase();
  const visibleHistory = (history.data ?? []).filter(session =>
    !term || [session.id, session.deviceId, session.deviceCode, session.deviceDisplayName, session.customerName]
      .some(value => value?.toLowerCase().includes(term)));
  const hasFilters = status !== '' || term !== '';

  return (
    <section className="stack" aria-labelledby="session-history-heading">
      <h2 id="session-history-heading">Session history</h2>
      <div className="row">
        <label>
          Find session or device{' '}
          <input type="search" placeholder="Session ID, device code, or customer"
            value={search} onChange={event => setSearch(event.target.value)} />
        </label>
        <label>
          Lifecycle status{' '}
          <select value={status} onChange={event => setStatus(event.target.value)}>
            <option value="">All statuses</option>
            {statuses.map(value => <option key={value} value={value}>{value}</option>)}
          </select>
        </label>
        <label>
          Result limit{' '}
          <select value={limit} onChange={event => setLimit(Number(event.target.value))}>
            {limits.map(value => <option key={value} value={value}>{value}</option>)}
          </select>
        </label>
        <button type="button" className="secondary" disabled={!hasFilters}
          onClick={() => { setStatus(''); setSearch(''); }}>Reset filters</button>
      </div>
      {history.isPending && <p role="status">Loading session history…</p>}
      {history.isError && (
        <div role="alert">
          Session history could not be loaded. {readApiError(history.error).message}{' '}
          <button className="secondary" type="button" disabled={history.isFetching} onClick={() => void history.refetch()}>Retry history</button>
        </div>
      )}
      {history.isSuccess && !visibleHistory.length && <p>No sessions match these filters.</p>}
      {!!visibleHistory.length && <DataTable key={`${status}-${limit}-${term}`} rows={visibleHistory} columns={columns} />}
    </section>
  );
}
