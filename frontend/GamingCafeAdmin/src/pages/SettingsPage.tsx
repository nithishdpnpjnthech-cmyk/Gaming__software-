import React, { useEffect, useState } from 'react';
import { apiClient } from '../services/api';
import { Settings, Save, Check } from 'lucide-react';
import { useAuth } from '../contexts/AuthContext';

export const SettingsPage: React.FC = () => {
  const { user } = useAuth();
  const [settings, setSettings] = useState<Record<string, string>>({});
  const [heartbeatInterval, setHeartbeatInterval] = useState('5');
  const [heartbeatTimeout, setHeartbeatTimeout] = useState('15');
  const [cafeName, setCafeName] = useState('Elite Gaming Lounge');
  const [message, setMessage] = useState('');
  const [isSaving, setIsSaving] = useState(false);
  const [taxPercent, setTaxPercent] = useState('');
  const [taxMessage, setTaxMessage] = useState('');

  useEffect(() => {
    const fetchSettings = async () => {
      try {
        const res = await apiClient.get<Record<string, string>>('/settings');
        setSettings(res.data);
        if (res.data['billing.tax_percent'] !== undefined) setTaxPercent(res.data['billing.tax_percent']);
        if (res.data['heartbeat_interval_seconds']) {
          setHeartbeatInterval(res.data['heartbeat_interval_seconds'].replace(/"/g, ''));
        }
        if (res.data['heartbeat_timeout_seconds']) {
          setHeartbeatTimeout(res.data['heartbeat_timeout_seconds'].replace(/"/g, ''));
        }
        if (res.data['cafe_name']) {
          setCafeName(res.data['cafe_name'].replace(/"/g, ''));
        }
      } catch (err) {
        console.error(err);
      }
    };
    fetchSettings();
  }, []);

  const handleSave = async (e: React.FormEvent) => {
    e.preventDefault();
    setIsSaving(true);
    setMessage('');

    try {
      await apiClient.put('/settings/heartbeat_interval_seconds', heartbeatInterval);
      await apiClient.put('/settings/heartbeat_timeout_seconds', heartbeatTimeout);
      await apiClient.put('/settings/cafe_name', JSON.stringify(cafeName));

      setMessage('System settings saved successfully!');
    } catch (err: any) {
      setMessage(`Save failed: ${err.response?.data?.message || err.message}`);
    } finally {
      setIsSaving(false);
    }
  };

  const saveTax = async (e: React.FormEvent) => {
    e.preventDefault();
    const rate = Number(taxPercent);
    if (taxPercent.trim() === '' || !Number.isFinite(rate) || rate < 0 || rate > 100) {
      setTaxMessage('Enter a percentage between 0 and 100.'); return;
    }
    try {
      await apiClient.put('/settings/billing.tax_percent', JSON.stringify(String(rate)));
      setTaxMessage('Tax setting saved. Existing invoices are unchanged.');
    } catch { setTaxMessage('Tax setting could not be saved.'); }
  };

  return (
    <div className="max-w-2xl space-y-6">
      <div>
        <h1 className="text-2xl font-bold text-white tracking-tight">System &amp; LAN Network Settings</h1>
        <p className="text-sm text-slate-400 mt-1">
          Configure central LAN timing thresholds, cafe metadata, and security parameters.
        </p>
      </div>

      {message && (
        <div className="p-3.5 rounded-lg bg-emerald-500/10 border border-emerald-500/30 text-emerald-400 text-xs">
          {message}
        </div>
      )}

      <form onSubmit={handleSave} className="bg-slate-900 border border-slate-800 rounded-xl p-6 space-y-5">
        <div className="flex items-center gap-2 pb-4 border-b border-slate-800 font-bold text-base text-white">
          <Settings className="w-5 h-5 text-emerald-400" />
          <span>General LAN Configuration</span>
        </div>

        <div className="space-y-4 text-xs">
          <div>
            <label className="block text-slate-400 font-semibold uppercase mb-1">Gaming Cafe Name</label>
            <input
              type="text"
              value={cafeName}
              onChange={(e) => setCafeName(e.target.value)}
              className="w-full px-3 py-2 bg-slate-950 border border-slate-700 rounded-lg text-white"
            />
          </div>

          <div>
            <label className="block text-slate-400 font-semibold uppercase mb-1">
              Heartbeat Interval (Seconds)
            </label>
            <input
              type="number"
              min="1"
              max="60"
              value={heartbeatInterval}
              onChange={(e) => setHeartbeatInterval(e.target.value)}
              className="w-full px-3 py-2 bg-slate-950 border border-slate-700 rounded-lg text-white"
            />
            <span className="text-[11px] text-slate-500 mt-1 block">
              Default is 5 seconds. How frequently active client agents push telemetry over SignalR.
            </span>
          </div>

          <div>
            <label className="block text-slate-400 font-semibold uppercase mb-1">
              Offline Detection Timeout (Seconds)
            </label>
            <input
              type="number"
              min="5"
              max="300"
              value={heartbeatTimeout}
              onChange={(e) => setHeartbeatTimeout(e.target.value)}
              className="w-full px-3 py-2 bg-slate-950 border border-slate-700 rounded-lg text-white"
            />
            <span className="text-[11px] text-slate-500 mt-1 block">
              Threshold after which stations lacking heartbeats transition from ONLINE to OFFLINE.
            </span>
          </div>
        </div>

        <div className="pt-3 border-t border-slate-800 flex justify-end">
          <button
            type="submit"
            disabled={isSaving}
            className="px-5 py-2.5 rounded-lg bg-emerald-600 hover:bg-emerald-500 text-white font-semibold text-xs transition-colors flex items-center gap-2 shadow-lg shadow-emerald-950/40"
          >
            <Save className="w-4 h-4" />
            {isSaving ? 'Saving Changes...' : 'Save Settings'}
          </button>
        </div>
      </form>
      {user?.roles?.includes('SUPER_ADMIN') && <form onSubmit={saveTax} className="bg-slate-900 border border-slate-800 rounded-xl p-6 space-y-3">
        <label className="block text-sm font-semibold" htmlFor="tax-rate">Tax percentage included in listed prices</label>
        <p className="text-xs text-slate-400">The owner must confirm the applicable rule. Existing invoice amounts are not recalculated.</p>
        <input id="tax-rate" type="number" min="0" max="100" step="0.01" required value={taxPercent} onChange={e => setTaxPercent(e.target.value)} className="w-full px-3 py-2 bg-slate-950 border border-slate-700 rounded-lg text-white" />
        <button type="submit" className="px-4 py-2 bg-emerald-600 rounded-lg">Save tax rate</button>
        {taxMessage && <p role="status" className="text-sm text-slate-300">{taxMessage}</p>}
      </form>}
    </div>
  );
};
