import React, { useEffect, useState } from 'react';
import { apiClient } from '../services/api';
import { readApiError } from '../services/api-error';
import { fetchSessionPriceQuote } from '../services/session-billing-api';
import type { PriceQuote } from '../types';
import { Settings, Save } from 'lucide-react';
import { useAuth } from '../contexts/AuthContext';

const unquote = (raw?: string) => (raw ?? '').replace(/^"+|"+$/g, '');

export const SettingsPage: React.FC = () => {
  const { user } = useAuth();
  const [heartbeatInterval, setHeartbeatInterval] = useState('5');
  const [heartbeatTimeout, setHeartbeatTimeout] = useState('15');
  const [cafeName, setCafeName] = useState('Elite Gaming Lounge');
  const [message, setMessage] = useState('');
  const [loadError, setLoadError] = useState('');
  const [isSaving, setIsSaving] = useState(false);
  const [taxPercent, setTaxPercent] = useState('');
  const [taxMethod, setTaxMethod] = useState('');
  const [zeroTaxApproved, setZeroTaxApproved] = useState(false);
  const [quoteValidity, setQuoteValidity] = useState('');
  const [taxMessage, setTaxMessage] = useState('');
  const [verifyQuote, setVerifyQuote] = useState<PriceQuote | null>(null);
  const [verifyQuoteError, setVerifyQuoteError] = useState('');
  const [verifyingQuote, setVerifyingQuote] = useState(false);

  const loadSettings = async () => {
    setLoadError('');
    try {
      const res = await apiClient.get<Record<string, string>>('/settings');
      if (res.data['billing.tax_percent'] !== undefined) setTaxPercent(unquote(res.data['billing.tax_percent']));
      if (res.data['billing.tax_method'] !== undefined) setTaxMethod(unquote(res.data['billing.tax_method']));
      if (res.data['billing.quote_validity_minutes'] !== undefined) setQuoteValidity(unquote(res.data['billing.quote_validity_minutes']));
      if (res.data['billing.tax_zero_rate_approved'] !== undefined) setZeroTaxApproved(unquote(res.data['billing.tax_zero_rate_approved']) === 'true');
      if (res.data['heartbeat_interval_seconds']) {
        setHeartbeatInterval(unquote(res.data['heartbeat_interval_seconds']));
      }
      if (res.data['heartbeat_timeout_seconds']) {
        setHeartbeatTimeout(unquote(res.data['heartbeat_timeout_seconds']));
      }
      if (res.data['cafe_name']) {
        setCafeName(unquote(res.data['cafe_name']));
      }
    } catch (err) {
      setLoadError(readApiError(err).message || 'Could not load settings.');
    }
  };

  useEffect(() => {
    void loadSettings();
  }, []);

  const handleSave = async (e: React.FormEvent) => {
    e.preventDefault();
    setIsSaving(true);
    setMessage('');

    try {
      await apiClient.put('/settings/heartbeat_interval_seconds', JSON.stringify(String(heartbeatInterval)));
      await apiClient.put('/settings/heartbeat_timeout_seconds', JSON.stringify(String(heartbeatTimeout)));
      await apiClient.put('/settings/cafe_name', JSON.stringify(JSON.stringify(cafeName)));

      setMessage('System settings saved successfully!');
      await loadSettings();
    } catch (err) {
      setMessage(`Save failed: ${readApiError(err).message}`);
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
      setVerifyQuote(null);
      await loadSettings();
    } catch (err) {
      setTaxMessage(`Tax settings could not be saved: ${readApiError(err).message}`);
    }
  };

  const runVerifyQuote = async () => {
    setVerifyingQuote(true);
    setVerifyQuoteError('');
    try {
      const q = await fetchSessionPriceQuote({ pricingType: 'HOURLY', durationMinutes: 60 });
      setVerifyQuote(q);
    } catch (err) {
      setVerifyQuote(null);
      setVerifyQuoteError(readApiError(err).message || 'Could not calculate verification quote.');
    } finally {
      setVerifyingQuote(false);
    }
  };

  return (
    <div className="max-w-2xl space-y-6">
      <div>
        <h1 className="text-2xl font-bold text-white tracking-tight">System &amp; LAN Network Settings</h1>
        <p className="text-sm text-slate-400 mt-1">
          Configure central LAN timing thresholds, cafe metadata, and security parameters.
        </p>
      </div>

      {loadError && (
        <div role="alert" className="p-3.5 rounded-lg bg-red-500/10 border border-red-500/30 text-red-400 text-xs">
          {loadError}
        </div>
      )}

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
      {!user?.roles?.includes('SUPER_ADMIN') && (
        <div className="bg-slate-900 border border-slate-800 rounded-xl p-6 space-y-2">
          <h2 className="text-sm font-semibold text-white">Current Tax Configuration (Read-Only)</h2>
          <p className="text-xs text-slate-400">Only SUPER_ADMIN (Owner) can update billing tax settings.</p>
          <div className="grid grid-cols-1 sm:grid-cols-3 gap-3 pt-2 text-xs">
            <div className="bg-slate-950 border border-slate-800 rounded-lg p-3">
              <div className="text-slate-500">Tax percentage</div>
              <div className="text-white font-semibold mt-0.5">{taxPercent !== '' ? `${taxPercent}%` : 'Not configured'}</div>
            </div>
            <div className="bg-slate-950 border border-slate-800 rounded-lg p-3">
              <div className="text-slate-500">Tax method</div>
              <div className="text-white font-semibold mt-0.5">{taxMethod || 'Not configured'}</div>
            </div>
            <div className="bg-slate-950 border border-slate-800 rounded-lg p-3">
              <div className="text-slate-500">Quote validity</div>
              <div className="text-white font-semibold mt-0.5">{quoteValidity !== '' ? `${quoteValidity} min` : 'Not configured'}</div>
            </div>
          </div>
        </div>
      )}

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
        <div className="flex flex-wrap items-center gap-3 pt-1">
          <button type="submit" className="px-4 py-2 bg-emerald-600 rounded-lg text-white text-sm font-semibold">Save tax settings</button>
          <button
            type="button"
            onClick={runVerifyQuote}
            disabled={verifyingQuote}
            className="px-4 py-2 bg-slate-800 hover:bg-slate-700 border border-slate-700 rounded-lg text-slate-200 text-sm font-medium disabled:opacity-50"
          >
            {verifyingQuote ? 'Verifying quote...' : 'Verify live quote'}
          </button>
        </div>
        {taxMessage && <p role="status" className="text-sm text-slate-300">{taxMessage}</p>}
      </form>}

      <div className="bg-slate-900 border border-slate-800 rounded-xl p-6 space-y-3">
        <div className="flex items-center justify-between gap-3">
          <div>
            <h2 className="text-sm font-semibold text-white">Tax Quote Verification (60 min Default Hourly Rate)</h2>
            <p className="text-xs text-slate-400">Requests a live server quote from PricingEngine using persisted tax settings.</p>
          </div>
          {!user?.roles?.includes('SUPER_ADMIN') && (
            <button
              type="button"
              onClick={runVerifyQuote}
              disabled={verifyingQuote}
              className="px-3.5 py-2 bg-slate-800 hover:bg-slate-700 border border-slate-700 rounded-lg text-slate-200 text-xs font-medium disabled:opacity-50"
            >
              {verifyingQuote ? 'Verifying quote...' : 'Verify live quote'}
            </button>
          )}
        </div>
        {verifyQuoteError && (
          <p role="alert" className="text-xs text-red-400 bg-red-500/10 border border-red-500/30 rounded-lg px-3 py-2">
            {verifyQuoteError}
          </p>
        )}
        {verifyQuote && (
          <div className="grid grid-cols-2 sm:grid-cols-3 gap-3 text-xs bg-slate-950 border border-slate-800 rounded-lg p-3.5">
            <div>
              <div className="text-slate-500">Rate</div>
              <div className="text-white font-medium">{verifyQuote.appliedRateName ?? 'Default Hourly'}</div>
            </div>
            <div>
              <div className="text-slate-500">Base amount</div>
              <div className="text-white font-medium">₹{Number(verifyQuote.baseAmount ?? 0).toFixed(2)}</div>
            </div>
            <div>
              <div className="text-slate-500">Tax policy</div>
              <div className="text-white font-medium">
                {verifyQuote.gstPercentage ?? verifyQuote.taxPercentage ?? 0}% ({verifyQuote.taxMethod ?? verifyQuote.taxPolicy ?? 'Configured'})
              </div>
            </div>
            <div>
              <div className="text-slate-500">Tax amount</div>
              <div className="text-white font-medium">₹{Number(verifyQuote.taxAmount ?? 0).toFixed(2)}</div>
            </div>
            <div>
              <div className="text-slate-500">Total quote</div>
              <div className="text-emerald-400 font-semibold">₹{Number(verifyQuote.totalAmount).toFixed(2)}</div>
            </div>
          </div>
        )}
      </div>
    </div>
  );
};
