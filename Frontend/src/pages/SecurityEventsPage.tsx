import React, { useEffect, useState } from 'react';
import { readApiError } from '../services/api-error';
import { devices as deviceService } from '../services/devices';
import { SecurityEvent } from '../types';
import { RefreshCw } from 'lucide-react';
import { ListPager, ListToolbar, useList } from '../components/ListControls';

export const SecurityEventsPage: React.FC = () => {
  const [events, setEvents] = useState<SecurityEvent[]>([]);
  const [isLoading, setIsLoading] = useState(true);
  const [loadError, setLoadError] = useState('');
  const list = useList(events, {
    text: evt => [evt.deviceCode || 'SERVER', evt.eventType, evt.outcome ?? 'NOT APPLICABLE', evt.details ?? ''],
    filters: [
      { label: 'Event type', get: evt => evt.eventType },
      { label: 'Outcome', get: evt => evt.outcome ?? 'NOT APPLICABLE' },
    ],
  });

  const outcome = (event: SecurityEvent) => event.outcome ?? 'NOT APPLICABLE';

  const fetchEvents = async () => {
    setIsLoading(true);
    try {
      const res = await deviceService.securityEvents(100);
      setLoadError('');
      setEvents(res);
    } catch (err) {
      setLoadError(`Security events could not be loaded. ${readApiError(err).message.replace(/\.$/, "")}.`);
    } finally {
      setIsLoading(false);
    }
  };

  useEffect(() => {
    fetchEvents();
  }, []);

  return (
    <div className="space-y-6">
      {loadError && (
        <div role="alert" className="rounded-xl border border-red-500/40 bg-red-500/10 px-4 py-3 text-sm text-red-200">
          {loadError}
        </div>
      )}
      <div className="flex items-center justify-between">
        <div>
          <h1 className="text-2xl font-bold text-white tracking-tight">Security &amp; Authentication Events</h1>
          <p className="text-sm text-slate-400 mt-1">
            Real-time security telemetry: device challenge requests, certificate validations, and login attempts.
          </p>
        </div>
        <button
          onClick={fetchEvents}
          className="flex items-center gap-2 px-3.5 py-2 rounded-lg bg-slate-900 border border-slate-800 hover:bg-slate-800 text-xs font-semibold text-slate-300"
        >
          <RefreshCw className={`w-3.5 h-3.5 ${isLoading ? 'animate-spin' : ''}`} />
          Refresh
        </button>
      </div>

      <ListToolbar list={list} placeholder="Search device code, event type or details" />

      <div className="bg-slate-900 border border-slate-800 rounded-xl overflow-x-auto shadow-sm">
        <table className="w-full text-left text-xs">
          <thead className="bg-slate-950/50 text-slate-400 border-b border-slate-800 uppercase font-semibold">
            <tr>
              <th className="px-5 py-3.5">Device Code</th>
              <th className="px-5 py-3.5">Event Type</th>
              <th className="px-5 py-3.5">Outcome</th>
              <th className="px-5 py-3.5">Details</th>
              <th className="px-5 py-3.5 text-right">Timestamp</th>
            </tr>
          </thead>
          <tbody className="divide-y divide-slate-800/60 font-mono text-slate-300">
            {list.rows.length > 0 ? (
              list.rows.map((evt) => (
                <tr key={evt.id} className="hover:bg-slate-800/30">
                  <td className="px-5 py-3.5 font-bold text-white">{evt.deviceCode || 'SERVER'}</td>
                  <td className="px-5 py-3.5 font-bold text-purple-400">{evt.eventType}</td>
                  <td className="px-5 py-3.5">
                    <span
                      className={`px-2 py-0.5 rounded text-[11px] font-bold ${
                        evt.outcome === 'SUCCESS'
                          ? 'bg-emerald-500/10 text-emerald-400'
                          : !evt.outcome
                            ? 'bg-slate-700/50 text-slate-300'
                          : 'bg-rose-500/10 text-rose-400'
                      }`}
                    >
                      {outcome(evt)}
                    </span>
                  </td>
                  <td className="px-5 py-3.5 text-slate-400 max-w-md truncate">{evt.details || '—'}</td>
                  <td className="px-5 py-3.5 text-right text-slate-500">
                    {new Date(evt.occurredAt).toLocaleString()}
                  </td>
                </tr>
              ))
            ) : (
              <tr>
                <td colSpan={5} className="py-12 text-center text-slate-500 font-sans">
                  {events.length ? 'No security events match your search or filters.' : 'No security events recorded yet.'}
                </td>
              </tr>
            )}
          </tbody>
        </table>
      </div>
      <ListPager list={list} />
    </div>
  );
};
