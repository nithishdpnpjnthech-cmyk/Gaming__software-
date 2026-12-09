import React, { useEffect, useState } from 'react';
import { readApiError } from '../services/api-error';
import { apiClient } from '../services/api';
import { Settings, Save } from 'lucide-react';
import { useAuth } from '../contexts/AuthContext';

export const SettingsPage: React.FC = () => {
  const { user } = useAuth();
  // Every value comes from the server; nothing is pre-filled with sample data.
  const [heartbeatInterval, setHeartbeatInterval] = useState('');
  const [heartbeatTimeout, setHeartbeatTimeout] = useState('');
  const [cafeName, setCafeName] = useState('');
  const [loaded, setLoaded] = useState(false);
  const [message, setMessage] = useState('');
  const [saveFailed, setSaveFailed] = useState(false);
  const [isSaving, setIsSaving] = useState(false);
  const [loadError, setLoadError] = useState('');
  const [taxPercent, setTaxPercent] = useState('');
  const [taxMethod, setTaxMethod] = useState('');
  const [zeroTaxApproved, setZeroTaxApproved] = useState(false);
  const [quoteValidity, setQuoteValidity] = useState('');
  const [taxMessage, setTaxMessage] = useState('');

  const fetchSettings = async () => {
    setLoadError('');
    try {
      const res = await apiClient.get<Record<string, string>>('/settings');
      if (res.data['billing.tax_percent'] !== undefined) setTaxPercent(res.data['billing.tax_percent']);
      if (res.data['billing.tax_method'] !== undefined) setTaxMethod(res.data['billing.tax_method'].replace(/"/g, ''));
      if (res.data['billing.quote_validity_minutes'] !== undefined) setQuoteValidity(res.data['billing.quote_validity_minutes']);
      if (res.data['billing.tax_zero_rate_approved'] !== undefined) setZeroTaxApproved(res.data['billing.tax_zero_rate_approved'] === 'true');
      if (res.data['heartbeat_interval_seconds']) {
        setHeartbeatInterval(res.data['heartbeat_interval_seconds'].replace(/"/g, ''));
      }
      if (res.data['heartbeat_timeout_seconds']) {
        setHeartbeatTimeout(res.data['heartbeat_timeout_seconds'].replace(/"/g, ''));
      }
      if (res.data['cafe_name']) {
        setCafeName(res.data['cafe_name'].replace(/"/g, ''));
      }
      setLoaded(true);
    } catch (err) {
      setLoadError(`Saved settings could not be loaded, so saving is turned off. ${readApiError(err).message.replace(/\.$/, "")}.`);
    }
  };

  useEffect(() => {
    void fetchSettings();
  }, []);

  const handleSave = async (e: React.FormEvent) => {
    e.preventDefault();
    if (!loaded) return;
    setIsSaving(true);
    setMessage('');
    setSaveFailed(false);

    try {
      await apiClient.put('/settings/heartbeat_interval_seconds', JSON.stringify(String(heartbeatInterval)));
      await apiClient.put('/settings/heartbeat_timeout_seconds', JSON.stringify(String(heartbeatTimeout)));
      await apiClient.put('/settings/cafe_name', JSON.stringify(JSON.stringify(cafeName)));

      setMessage('System settings saved successfully!');
    } catch (err: any) {
      setSaveFailed(true);
      setMessage(`Save failed: ${err.response?.data?.message || err.message}`);
    } finally {
      setIsSaving(false);
    }
  };

  const saveTax = async (e: React.FormEvent) => {
    e.preventDefault();
    if (!loaded) return;
    const rate = Number(taxPercent);
    if (taxPercent.trim() === '' || !Number.isFinite(rate) || rate < 0 || rate > 100) {
      setTaxMessage('Enter a percentage between 0 and 100.'); return;
    }
    if (taxMethod !== 'INCLUSIVE' && taxMethod !== 'EXCLUSIVE') {
      setTaxMessage('Select how tax is applied.'); return;
    }
    const validity = quoteValidity.trim();
    if (validity !== '' && (!/^\d+$/.test(validity) || Number(validity) < 1 || Number(validity) > 1440)) {
      setTaxMessage('Quote validity must be a whole number of minutes from 1 to 1440.'); return;
    }
    if (rate === 0 && !zeroTaxApproved) {
      setTaxMessage('A 0% tax rate needs the owner approval box to be ticked.'); return;
    }
    try {
      // The settings API takes the JSON value as a JSON string body.
      if (rate === 0) await apiClient.put('/settings/billing.tax_zero_rate_approved', JSON.stringify('true'));
      await apiClient.put('/settings/billing.tax_percent', JSON.stringify(String(rate)));
      await apiClient.put('/settings/billing.tax_method', JSON.stringify(JSON.stringify(taxMethod)));
      if (validity !== '') await apiClient.put('/settings/billing.quote_validity_minutes', JSON.stringify(validity));
      setTaxMessage('Tax settings saved. Existing invoices are unchanged.');
    } catch (err: any) {
      setTaxMessage(`Tax settings could not be saved: ${err.response?.data?.message || err.message}`);
    }
  };

  return (
    <div className="max-w-2xl space-y-6">
      {loadError && (
        <div role="alert" className="rounded-xl border border-red-500/40 bg-red-500/10 px-4 py-3 text-sm text-red-200">
          {loadError}{' '}
          <button type="button" className="underline font-semibold" onClick={() => void fetchSettings()}>Retry</button>
        </div>
      )}
      {!loaded && !loadError && <p role="status" className="text-sm text-slate-400">Loading saved settings…</p>}
      <div>
        <h1 className="text-2xl font-bold text-white tracking-tight">System &amp; LAN Network Settings</h1>
        <p className="text-sm text-slate-400 mt-1">
          Configure central LAN timing thresholds, cafe metadata, and security parameters.
        </p>
      </div>

      {message && (
        <div role={saveFailed ? 'alert' : 'status'} className={saveFailed
          ? 'p-3.5 rounded-lg bg-red-500/10 border border-red-500/30 text-red-300 text-xs'
          : 'p-3.5 rounded-lg bg-emerald-500/10 border border-emerald-500/30 text-emerald-400 text-xs'}>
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
            <label className="block text-slate-400 font-semibold uppercase mb-1" htmlFor="cafe-name">Gaming Cafe Name</label>
            <input
              id="cafe-name"
              type="text"
              required
              placeholder={loaded ? 'Not set' : ''}
              value={cafeName}
              onChange={(e) => setCafeName(e.target.value)}
              className="w-full px-3 py-2 bg-slate-950 border border-slate-700 rounded-lg text-white"
            />
          </div>

          <div>
            <label className="block text-slate-400 font-semibold uppercase mb-1" htmlFor="heartbeat-interval">
              Heartbeat Interval (Seconds)
            </label>
            <input
              id="heartbeat-interval"
              type="number"
              required
              placeholder={loaded ? 'Not set' : ''}
              min="1"
              max="60"
              value={heartbeatInterval}
              onChange={(e) => setHeartbeatInterval(e.target.value)}
              className="w-full px-3 py-2 bg-slate-950 border border-slate-700 rounded-lg text-white"
            />
            <span className="text-[11px] text-slate-500 mt-1 block">
              How frequently active client agents push telemetry over SignalR.
            </span>
          </div>

          <div>
            <label className="block text-slate-400 font-semibold uppercase mb-1" htmlFor="heartbeat-timeout">
              Offline Detection Timeout (Seconds)
            </label>
            <input
              id="heartbeat-timeout"
              type="number"
              required
              placeholder={loaded ? 'Not set' : ''}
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
            disabled={isSaving || !loaded}
            className="disabled:opacity-50 disabled:cursor-not-allowed px-5 py-2.5 rounded-lg bg-emerald-600 hover:bg-emerald-500 text-white font-semibold text-xs transition-colors flex items-center gap-2 shadow-lg shadow-emerald-950/40"
          >
            <Save className="w-4 h-4" />
            {isSaving ? 'Saving Changes...' : 'Save Settings'}
          </button>
        </div>
      </form>
      {user?.roles?.includes('SUPER_ADMIN') && <form onSubmit={saveTax} className="bg-slate-900 border border-slate-800 rounded-xl p-6 space-y-3">
        <label className="block text-sm font-semibold" htmlFor="tax-rate">Tax percentage</label>
        <p className="text-xs text-slate-400">The owner must confirm the applicable rule. Existing invoice amounts are not recalculated.</p>
        <input id="tax-rate" type="number" min="0" max="100" step="0.01" required value={taxPercent} onChange={e => setTaxPercent(e.target.value)} className="w-full px-3 py-2 bg-slate-950 border border-slate-700 rounded-lg text-white" />
        <label className="block text-sm font-semibold" htmlFor="tax-method">How tax is applied</label>
        <select id="tax-method" required value={taxMethod} onChange={e => setTaxMethod(e.target.value)} className="w-full px-3 py-2 bg-slate-950 border border-slate-700 rounded-lg text-white">
          <option value="">Select…</option>
          <option value="INCLUSIVE">Included in listed prices (INCLUSIVE)</option>
          <option value="EXCLUSIVE">Added on top of listed prices (EXCLUSIVE)</option>
        </select>
        {Number(taxPercent) === 0 && taxPercent.trim() !== '' && <label className="flex items-center gap-2 text-sm">
          <input type="checkbox" checked={zeroTaxApproved} onChange={e => setZeroTaxApproved(e.target.checked)} />
          The owner has approved a 0% tax rate
        </label>}
        <label className="block text-sm font-semibold" htmlFor="quote-validity">Quote validity (minutes)</label>
        <p className="text-xs text-slate-400">How long a price quote stays valid before a session must start. Needed only for binding quotes; leave empty if not decided.</p>
        <input id="quote-validity" type="number" min="1" max="1440" step="1" value={quoteValidity} onChange={e => setQuoteValidity(e.target.value)} className="w-full px-3 py-2 bg-slate-950 border border-slate-700 rounded-lg text-white" />
        <button type="submit" disabled={!loaded} className="px-4 py-2 bg-emerald-600 rounded-lg disabled:opacity-50 disabled:cursor-not-allowed">Save tax settings</button>
        {taxMessage && <p role="status" className="text-sm text-slate-300">{taxMessage}</p>}
      </form>}
    </div>
  );
};
