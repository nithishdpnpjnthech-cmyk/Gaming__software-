import React, { useEffect, useState } from 'react';
import { apiClient } from '../services/api';

interface ReportSummary {
  range: string;
  confirmedRevenue: number;
  totalSessions: number;
  activeSessions: number;
  totalDevices: number;
  maintenanceDevices: number;
  totalCustomers: number;
  dailySeries: { date: string; revenue: number }[];
}

export const ReportsPage: React.FC = () => {
  const [range, setRange] = useState<'day' | 'week' | 'month'>('week');
  const [summary, setSummary] = useState<ReportSummary | null>(null);
  const [error, setError] = useState('');
  const [loading, setLoading] = useState(true);

  const load = async (selectedRange: string) => {
    setLoading(true);
    setError('');
    try {
      const res = await apiClient.get<ReportSummary>('/reports/summary', { params: { range: selectedRange } });
      setSummary(res.data);
    } catch {
      setError('Could not load reports from backend.');
    } finally {
      setLoading(false);
    }
  };

  useEffect(() => {
    void load(range);
  }, [range]);

  const exportCsv = () => {
    window.open(`${apiClient.defaults.baseURL}/reports/export/sessions.csv`, '_blank');
  };

  return (
    <div className="space-y-6">
      <div className="flex flex-wrap items-center justify-between gap-4">
        <div>
          <h1 className="text-2xl font-bold text-white">Reports & Analytics</h1>
          <p className="text-sm text-slate-400">Verified revenue and utilization metrics from PostgreSQL.</p>
        </div>
        <div className="flex items-center gap-2">
          {(['day', 'week', 'month'] as const).map(r => (
            <button
              key={r}
              onClick={() => setRange(r)}
              className={`px-3 py-1.5 rounded-lg text-xs font-semibold uppercase ${range === r ? 'bg-emerald-600 text-white' : 'bg-slate-800 text-slate-300'}`}
            >
              {r}
            </button>
          ))}
          <button onClick={exportCsv} className="px-3.5 py-1.5 rounded-lg text-xs font-semibold bg-sky-700 hover:bg-sky-600 text-white">
            Export Sessions CSV
          </button>
        </div>
      </div>

      {error && <p role="alert" className="text-rose-400">{error}</p>}
      {loading ? <p role="status" className="text-slate-400">Loading analytics…</p> : summary && (
        <>
          <div className="grid grid-cols-1 md:grid-cols-4 gap-4">
            <div className="bg-slate-900 border border-slate-800 rounded-xl p-5">
              <div className="text-xs text-slate-400 uppercase">Confirmed Revenue</div>
              <div className="text-2xl font-bold text-emerald-400 mt-1">INR {summary.confirmedRevenue.toFixed(2)}</div>
            </div>
            <div className="bg-slate-900 border border-slate-800 rounded-xl p-5">
              <div className="text-xs text-slate-400 uppercase">Sessions ({summary.range})</div>
              <div className="text-2xl font-bold text-white mt-1">{summary.totalSessions} ({summary.activeSessions} active)</div>
            </div>
            <div className="bg-slate-900 border border-slate-800 rounded-xl p-5">
              <div className="text-xs text-slate-400 uppercase">Approved PCs</div>
              <div className="text-2xl font-bold text-white mt-1">{summary.totalDevices} ({summary.maintenanceDevices} maint)</div>
            </div>
            <div className="bg-slate-900 border border-slate-800 rounded-xl p-5">
              <div className="text-xs text-slate-400 uppercase">Registered Customers</div>
              <div className="text-2xl font-bold text-white mt-1">{summary.totalCustomers}</div>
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
    </div>
  );
};
