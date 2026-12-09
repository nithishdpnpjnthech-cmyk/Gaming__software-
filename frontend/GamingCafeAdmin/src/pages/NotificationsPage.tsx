import React, { useEffect, useState } from 'react';
import { apiClient } from '../services/api';
import { readApiError } from '../services/api-error';
import { useAuth } from '../contexts/AuthContext';
import {
  listMyNotifications,
  markAllNotificationsRead,
  markNotificationRead,
  type UserNotificationItem,
} from '../services/notifications-api';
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
  const { user } = useAuth();
  const isAdmin = user?.roles?.some(r => r === 'SUPER_ADMIN' || r === 'ADMIN') ?? false;
  const [tab, setTab] = useState<'inbox' | 'outbox'>('inbox');

  // Personal User Inbox (UserNotification)
  const [inboxItems, setInboxItems] = useState<UserNotificationItem[]>([]);
  const [unreadCount, setUnreadCount] = useState(0);
  const [totalCount, setTotalCount] = useState(0);
  const [inboxOffset, setInboxOffset] = useState(0);
  const [inboxStatusFilter, setInboxStatusFilter] = useState<'ALL' | 'UNREAD' | 'READ'>('ALL');
  const [inboxTypeFilter, setInboxTypeFilter] = useState('');
  const [inboxLoading, setInboxLoading] = useState(true);
  const [inboxBusy, setInboxBusy] = useState(false);
  const [inboxError, setInboxError] = useState('');
  const [inboxFeedback, setInboxFeedback] = useState('');

  // Global Outbox Diagnostics (Admin / Super Admin only)
  const [outboxItems, setOutboxItems] = useState<OutboxItem[]>([]);
  const [outboxLoading, setOutboxLoading] = useState(false);
  const [outboxError, setOutboxError] = useState('');
  const [outboxStatusFilter, setOutboxStatusFilter] = useState('');

  const outboxList = useList(outboxItems, {
    text: n => [n.eventType, n.targetGroup, n.methodName, n.status, n.lastError],
    filters: [
      { label: 'Status', get: n => n.status },
      { label: 'Event', get: n => n.eventType },
    ],
  });

  const loadInbox = async () => {
    setInboxLoading(true);
    setInboxError('');
    try {
      const page = await listMyNotifications({
        offset: inboxOffset,
        limit: 25,
        status: inboxStatusFilter,
        type: inboxTypeFilter.trim() || undefined,
      });
      setInboxItems(page.items);
      setUnreadCount(page.unreadCount);
      setTotalCount(page.totalCount);
    } catch (err) {
      setInboxError(readApiError(err).message || 'Could not load your notification inbox.');
    } finally {
      setInboxLoading(false);
    }
  };

  const loadOutbox = async () => {
    if (!isAdmin) return;
    setOutboxLoading(true);
    setOutboxError('');
    try {
      const res = await apiClient.get<OutboxItem[]>('/reports/notifications', {
        params: { limit: 200, status: outboxStatusFilter || undefined },
      });
      setOutboxItems(Array.isArray(res?.data) ? res.data : []);
    } catch (err) {
      setOutboxError(readApiError(err).message || 'Could not load notification outbox history.');
    } finally {
      setOutboxLoading(false);
    }
  };

  useEffect(() => {
    if (tab === 'inbox') {
      void loadInbox();
    } else if (tab === 'outbox' && isAdmin) {
      void loadOutbox();
    }
  }, [tab, inboxOffset, inboxStatusFilter, inboxTypeFilter, outboxStatusFilter, isAdmin]);

  const handleMarkRead = async (id: string) => {
    setInboxBusy(true);
    setInboxError('');
    setInboxFeedback('');
    try {
      await markNotificationRead(id);
      await loadInbox();
      window.dispatchEvent(new CustomEvent('gcms:notifications-changed'));
    } catch (err) {
      setInboxError(readApiError(err).message || 'Could not mark notification as read.');
    } finally {
      setInboxBusy(false);
    }
  };

  const handleMarkAllRead = async () => {
    setInboxBusy(true);
    setInboxError('');
    setInboxFeedback('');
    try {
      const result = await markAllNotificationsRead();
      setInboxFeedback(`Marked ${result.updatedCount} notification(s) as read.`);
      await loadInbox();
      window.dispatchEvent(new CustomEvent('gcms:notifications-changed'));
    } catch (err) {
      setInboxError(readApiError(err).message || 'Could not mark all notifications as read.');
    } finally {
      setInboxBusy(false);
    }
  };

  return (
    <div className="space-y-6">
      <div className="flex flex-wrap items-center justify-between gap-3">
        <div>
          <h1 className="text-2xl font-bold text-white">Notifications</h1>
          <p className="text-sm text-slate-400">
            Personal notification inbox ({unreadCount} unread) persisted per user in PostgreSQL.
          </p>
        </div>
        <div className="flex items-center gap-2">
          <button
            type="button"
            onClick={() => setTab('inbox')}
            className={`px-3.5 py-2 rounded-lg text-xs font-semibold ${tab === 'inbox' ? 'bg-indigo-600 text-white' : 'bg-slate-800 text-slate-300'}`}
          >
            My Inbox ({unreadCount})
          </button>
          {isAdmin && (
            <button
              type="button"
              onClick={() => setTab('outbox')}
              className={`px-3.5 py-2 rounded-lg text-xs font-semibold ${tab === 'outbox' ? 'bg-indigo-600 text-white' : 'bg-slate-800 text-slate-300'}`}
            >
              Outbox Delivery Log
            </button>
          )}
        </div>
      </div>

      {tab === 'inbox' ? (
        <div className="space-y-4">
          <div className="flex flex-wrap items-center justify-between gap-3">
            <div className="flex flex-wrap items-center gap-2">
              <select
                aria-label="Inbox read filter"
                value={inboxStatusFilter}
                onChange={e => {
                  setInboxOffset(0);
                  setInboxStatusFilter(e.target.value as 'ALL' | 'UNREAD' | 'READ');
                }}
                className="px-3 py-2 rounded-lg bg-slate-900 border border-slate-800 text-xs text-slate-200"
              >
                <option value="ALL">All notifications</option>
                <option value="UNREAD">Unread only</option>
                <option value="READ">Read only</option>
              </select>
              <input
                type="text"
                aria-label="Notification type filter"
                placeholder="Filter by event type..."
                value={inboxTypeFilter}
                onChange={e => {
                  setInboxOffset(0);
                  setInboxTypeFilter(e.target.value);
                }}
                className="px-3 py-2 rounded-lg bg-slate-900 border border-slate-800 text-xs text-slate-200"
              />
              <button
                type="button"
                onClick={() => {
                  setInboxOffset(0);
                  void loadInbox();
                }}
                className="px-3.5 py-2 rounded-lg bg-slate-800 text-xs font-semibold text-slate-200"
              >
                Refresh
              </button>
            </div>
            <button
              type="button"
              disabled={inboxBusy || unreadCount === 0}
              onClick={() => void handleMarkAllRead()}
              className="px-3.5 py-2 rounded-lg bg-emerald-700 hover:bg-emerald-600 text-xs font-semibold text-white disabled:opacity-50"
            >
              Mark all read
            </button>
          </div>

          {inboxError && <p role="alert" className="p-3 bg-rose-500/10 border border-rose-500/30 text-rose-400 text-xs rounded-lg">{inboxError}</p>}
          {inboxFeedback && <p role="status" className="p-3 bg-emerald-500/10 border border-emerald-500/30 text-emerald-300 text-xs rounded-lg">{inboxFeedback}</p>}

          {inboxLoading ? (
            <p role="status" className="text-slate-400">Loading inbox notifications…</p>
          ) : inboxItems.length === 0 ? (
            <p className="text-slate-400">No notifications in your inbox for the current filter.</p>
          ) : (
            <div className="bg-slate-900 border border-slate-800 rounded-xl divide-y divide-slate-800">
              {inboxItems.map(item => (
                <div key={item.id} className={`p-4 flex flex-wrap items-start justify-between gap-3 ${item.isRead ? 'opacity-75' : 'bg-slate-900/90'}`}>
                  <div className="space-y-1">
                    <div className="flex items-center gap-2">
                      <span className={`text-[11px] font-mono px-2 py-0.5 rounded ${item.isRead ? 'bg-slate-800 text-slate-400' : 'bg-indigo-600/30 text-indigo-300'}`}>
                        {item.status}
                      </span>
                      <span className="font-semibold text-sm text-white">{item.title}</span>
                      <span className="text-xs font-mono text-slate-400">{item.notificationType}</span>
                    </div>
                    <p className="text-sm text-slate-300">{item.message}</p>
                    <p className="text-xs text-slate-500">
                      Created: {new Date(item.createdAtUtc).toLocaleString()}
                      {item.readAtUtc ? ` · Read: ${new Date(item.readAtUtc).toLocaleString()}` : ''}
                    </p>
                  </div>
                  {!item.isRead && (
                    <button
                      type="button"
                      disabled={inboxBusy}
                      onClick={() => void handleMarkRead(item.id)}
                      className="px-3 py-1.5 rounded-lg bg-slate-800 hover:bg-slate-700 text-xs font-semibold text-white disabled:opacity-50"
                    >
                      Mark read
                    </button>
                  )}
                </div>
              ))}
            </div>
          )}

          <div className="flex items-center justify-between text-xs text-slate-400">
            <span>Showing {inboxItems.length} of {totalCount}</span>
            <div className="flex gap-2">
              <button
                type="button"
                disabled={inboxOffset === 0}
                onClick={() => setInboxOffset(Math.max(0, inboxOffset - 25))}
                className="px-3 py-1.5 rounded bg-slate-800 text-slate-200 disabled:opacity-50"
              >
                Previous
              </button>
              <button
                type="button"
                disabled={inboxOffset + inboxItems.length >= totalCount}
                onClick={() => setInboxOffset(inboxOffset + 25)}
                className="px-3 py-1.5 rounded bg-slate-800 text-slate-200 disabled:opacity-50"
              >
                Next
              </button>
            </div>
          </div>
        </div>
      ) : (
        <div className="space-y-4">
          <div className="flex flex-wrap items-center justify-between gap-3">
            <p className="text-sm text-slate-400">Durable SignalR notification outbox records (<code className="font-mono">notification_outbox</code>).</p>
            <div className="flex items-center gap-2">
              <select
                aria-label="Notification delivery status filter"
                value={outboxStatusFilter}
                onChange={e => setOutboxStatusFilter(e.target.value)}
                className="px-3 py-2 rounded-lg bg-slate-900 border border-slate-800 text-xs text-slate-200"
              >
                <option value="">All statuses</option>
                <option value="PENDING">PENDING</option>
                <option value="DELIVERED">DELIVERED</option>
                <option value="FAILED">FAILED</option>
              </select>
              <button type="button" onClick={() => void loadOutbox()} className="px-3.5 py-2 rounded-lg bg-slate-800 text-xs font-semibold text-slate-200">
                Refresh Outbox
              </button>
            </div>
          </div>

          {outboxError && <p role="alert" className="p-3 bg-rose-500/10 border border-rose-500/30 text-rose-400 text-xs rounded-lg">{outboxError}</p>}
          {outboxLoading ? (
            <p role="status" className="text-slate-400">Loading outbox delivery records…</p>
          ) : outboxItems.length === 0 ? (
            <p className="text-slate-400">No outbox notifications recorded yet.</p>
          ) : (
            <>
              <ListToolbar list={outboxList} placeholder="Search event, target, status or error" />
              <div className="bg-slate-900 border border-slate-800 rounded-xl overflow-x-auto">
                <table className="w-full text-sm text-left">
                  <thead className="text-slate-400 border-b border-slate-800">
                    <tr>
                      <th className="p-4">Event</th>
                      <th className="p-4">Target</th>
                      <th className="p-4">Status</th>
                      <th className="p-4">Attempts</th>
                      <th className="p-4">Last Error</th>
                      <th className="p-4">Created / Delivered</th>
                    </tr>
                  </thead>
                  <tbody>
                    {outboxList.rows.length === 0 && (
                      <tr><td colSpan={6} className="p-8 text-center text-slate-500">No notifications match your search or filters.</td></tr>
                    )}
                    {outboxList.rows.map(n => (
                      <tr key={n.id} className="border-t border-slate-800">
                        <td className="p-4 font-medium text-white">{n.eventType}</td>
                        <td className="p-4 font-mono text-xs text-slate-400">{n.targetGroup} ({n.methodName})</td>
                        <td className="p-4">{n.status}</td>
                        <td className="p-4">{n.attemptCount}</td>
                        <td className="p-4 text-xs text-rose-300">{n.lastError || '—'}</td>
                        <td className="p-4 text-slate-400 text-xs">
                          <div>Created: {new Date(n.createdAtUtc).toLocaleString()}</div>
                          {n.deliveredAtUtc && <div>Delivered: {new Date(n.deliveredAtUtc).toLocaleString()}</div>}
                        </td>
                      </tr>
                    ))}
                  </tbody>
                </table>
              </div>
              <ListPager list={outboxList} />
            </>
          )}
        </div>
      )}
    </div>
  );
};
