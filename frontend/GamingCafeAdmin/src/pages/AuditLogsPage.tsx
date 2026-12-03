import React, { useEffect, useState } from 'react';
import { apiClient } from '../services/api';
import { AuditLog } from '../types';
import { FileText, RefreshCw, User } from 'lucide-react';
import { ListPager, ListToolbar, useList } from '../components/ListControls';

export const AuditLogsPage: React.FC = () => {
  const [logs, setLogs] = useState<AuditLog[]>([]);
  const [isLoading, setIsLoading] = useState(true);
  const list = useList(logs, {
    text: log => [log.username, log.action, log.targetType, log.targetId, log.details],
    filters: [
      { label: 'Action', get: log => log.action },
      { label: 'Administrator', get: log => log.username || 'System' },
    ],
  });

  const fetchLogs = async () => {
    setIsLoading(true);
    try {
      const res = await apiClient.get<AuditLog[]>('/devices/logs/audit?limit=100');
      setLogs(res.data);
    } catch (err) {
      console.error(err);
    } finally {
      setIsLoading(false);
    }
  };

  useEffect(() => {
    fetchLogs();
  }, []);

  return (
    <div className="space-y-6">
      <div className="flex items-center justify-between">
        <div>
          <h1 className="text-2xl font-bold text-white tracking-tight">Administrative Audit Logs</h1>
          <p className="text-sm text-slate-400 mt-1">
            Tamper-evident record of all administrative approvals, modifications, and command dispatches.
          </p>
        </div>
        <button
          onClick={fetchLogs}
          className="flex items-center gap-2 px-3.5 py-2 rounded-lg bg-slate-900 border border-slate-800 hover:bg-slate-800 text-xs font-semibold text-slate-300"
        >
          <RefreshCw className={`w-3.5 h-3.5 ${isLoading ? 'animate-spin' : ''}`} />
          Refresh
        </button>
      </div>

      <ListToolbar list={list} placeholder="Search administrator, action, target or details" />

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
                  <td className="px-5 py-3.5 text-right text-slate-500">
                    {new Date(log.occurredAt).toLocaleString()}
                  </td>
                </tr>
              ))
            ) : (
              <tr>
                <td colSpan={5} className="py-12 text-center text-slate-500 font-sans">
                  {logs.length ? 'No audit logs match your search or filters.' : 'No audit logs recorded yet.'}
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
