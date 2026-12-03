import React, { useEffect, useState } from 'react';
import { apiClient } from '../services/api';
import { ListPager, ListToolbar, useList } from '../components/ListControls';

interface OutboxItem {
  id: string;
  eventType: string;
  targetGroup: string;
  methodName: string;
  status: string;
  attemptCount: number;
  lastError?: string | null;
  createdAtUtc: string;
  deliveredAtUtc?: string | null;
}

export const NotificationsPage: React.FC = () => {
  const [items, setItems] = useState<OutboxItem[]>([]);
  const [loading, setLoading] = useState(true);
  const [error, setError] = useState('');
  const list = useList(items, {
    text: n => [n.eventType, n.targetGroup, n.methodName, n.status, n.lastError],
    filters: [
      { label: 'Status', get: n => n.status },
      { label: 'Event', get: n => n.eventType },
    ],
  });

  const load = async () => {
    setLoading(true);
    setError('');
    try {
      // The API returns the newest entries and caps limit at 200.
      const res = await apiClient.get<OutboxItem[]>('/reports/notifications', { params: { limit: 200 } });
      setItems(res.data);
    } catch {
      setError('Could not load notification outbox history.');
    } finally {
      setLoading(false);
    }
  };

  useEffect(() => {
    void load();
  }, []);

  return (
    <div className="space-y-6">
      <div className="flex items-center justify-between">
        <div>
          <h1 className="text-2xl font-bold text-white">Notifications & Outbox</h1>
          <p className="text-sm text-slate-400">Durable post-commit notification delivery history.</p>
        </div>
        <button onClick={() => void load()} className="px-3.5 py-2 rounded-lg bg-slate-800 text-xs font-semibold text-slate-200">
          Refresh
        </button>
      </div>

      {error && <p role="alert" className="text-rose-400">{error}</p>}
      {loading ? <p role="status" className="text-slate-400">Loading notifications…</p> : items.length === 0 ? (
        <p className="text-slate-400">No outbox notifications recorded yet.</p>
      ) : (
        <>
        <ListToolbar list={list} placeholder="Search event, target, status or error" />
        <div className="bg-slate-900 border border-slate-800 rounded-xl overflow-x-auto">
          <table className="w-full text-sm text-left">
            <thead className="text-slate-400 border-b border-slate-800">
              <tr>
                <th className="p-4">Event</th>
                <th className="p-4">Target</th>
                <th className="p-4">Status</th>
                <th className="p-4">Attempts</th>
                <th className="p-4">Created</th>
              </tr>
            </thead>
            <tbody>
              {list.rows.length === 0 && (
                <tr><td colSpan={5} className="p-8 text-center text-slate-500">No notifications match your search or filters.</td></tr>
              )}
              {list.rows.map(n => (
                <tr key={n.id} className="border-t border-slate-800">
                  <td className="p-4 font-medium text-white">{n.eventType}</td>
                  <td className="p-4 font-mono text-xs text-slate-400">{n.targetGroup} ({n.methodName})</td>
                  <td className="p-4">{n.status}</td>
                  <td className="p-4">{n.attemptCount}</td>
                  <td className="p-4 text-slate-400">{new Date(n.createdAtUtc).toLocaleString()}</td>
                </tr>
              ))}
            </tbody>
          </table>
        </div>
        <ListPager list={list} />
        </>
      )}
    </div>
  );
};
