import React, { useEffect, useState } from 'react';
import { readApiError, apiMessage } from '../services/api-error';
import { apiClient } from '../services/api';
import { readApiError } from '../services/api-error';
import {
  createPricingPackage,
  createPricingRate,
  listPricingPackages,
  listPricingRates,
  updatePricingPackage,
  updatePricingRate,
} from '../services/pricing-api';
import { fetchSessionPriceQuote } from '../services/session-billing-api';
import type { PriceQuote, SessionPackage, SessionRate } from '../types';
import { Settings, Save } from 'lucide-react';
import { useAuth } from '../contexts/AuthContext';

const unquote = (raw?: string) => (raw ?? '').replace(/^"+|"+$/g, '');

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
  const [verifyQuote, setVerifyQuote] = useState<PriceQuote | null>(null);
  const [verifyQuoteError, setVerifyQuoteError] = useState('');
  const [verifyingQuote, setVerifyingQuote] = useState(false);
  const [verifyQuoteRateId, setVerifyQuoteRateId] = useState('');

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

    const cleanCafeName = cafeName.trim();
    if (!cleanCafeName || cleanCafeName.length > 120) {
      setPolicyError('Gaming cafe name must be between 1 and 120 characters.');
      return;
    }
    const interval = Number(heartbeatInterval);
    if (!Number.isInteger(interval) || interval < 1 || interval > 60) {
      setPolicyError('Heartbeat interval must be a whole number between 1 and 60 seconds.');
      return;
    }
    const timeout = Number(heartbeatTimeout);
    if (!Number.isInteger(timeout) || timeout < 10 || timeout > 3600) {
      setPolicyError('Offline detection timeout must be a whole number between 10 and 3600 seconds.');
      return;
    }
    if (maxPendingDevices.trim() !== '') {
      const maxPending = Number(maxPendingDevices.trim());
      if (!Number.isInteger(maxPending) || maxPending < 1 || maxPending > 1000) {
        setPolicyError('Max pending device approvals must be a whole number between 1 and 1000.');
        return;
      }
    }
    if (tokenExpiryMinutes.trim() !== '') {
      const tokenExpiry = Number(tokenExpiryMinutes.trim());
      if (!Number.isInteger(tokenExpiry) || tokenExpiry < 5 || tokenExpiry > 1440) {
        setPolicyError('Session token expiry policy must be a whole number between 5 and 1440 minutes.');
        return;
      }
    }

    setIsSaving(true);
    try {
      await apiClient.put('/settings/heartbeat_interval_seconds', JSON.stringify(String(interval)));
      await apiClient.put('/settings/heartbeat_timeout_seconds', JSON.stringify(String(timeout)));
      await apiClient.put('/settings/cafe_name', JSON.stringify(JSON.stringify(cleanCafeName)));
      if (maxPendingDevices.trim() !== '') {
        await apiClient.put('/settings/max_pending_devices', JSON.stringify(maxPendingDevices.trim()));
      }
      if (tokenExpiryMinutes.trim() !== '') {
        await apiClient.put('/settings/token_expiry_minutes', JSON.stringify(tokenExpiryMinutes.trim()));
      }

      setMessage('System settings saved successfully!');
    } catch (err) {
      setSaveFailed(true);
      setMessage(`Save failed: ${apiMessage(err)}`);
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
    } catch (err) {
      setTaxMessage(`Tax settings could not be saved: ${apiMessage(err)}`);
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
        <h1 className="text-2xl font-bold text-white tracking-tight">System, Pricing &amp; Business Policy Settings</h1>
        <p className="text-sm text-slate-400 mt-1">
          Configure central LAN policies, billing tax rules, and active session pricing rates &amp; packages.
        </p>
      </div>

      {loadError && (
        <div role="alert" className="p-3.5 rounded-lg bg-red-500/10 border border-red-500/30 text-red-400 text-xs">
          {loadError}
        </div>
      )}

      {policyError && (
        <div role="alert" className="p-3.5 rounded-lg bg-red-500/10 border border-red-500/30 text-red-400 text-xs">
          {policyError}
        </div>
      )}

      {message && (
        <div role={saveFailed ? 'alert' : 'status'} className={saveFailed
          ? 'p-3.5 rounded-lg bg-red-500/10 border border-red-500/30 text-red-300 text-xs'
          : 'p-3.5 rounded-lg bg-emerald-500/10 border border-emerald-500/30 text-emerald-400 text-xs'}>
          {message}
        </div>
      )}

      <form noValidate onSubmit={handleSave} className="bg-slate-900 border border-slate-800 rounded-xl p-6 space-y-5">
        <div className="flex items-center gap-2 pb-4 border-b border-slate-800 font-bold text-base text-white">
          <Settings className="w-5 h-5 text-emerald-400" />
          <span>General LAN &amp; Security Policy Configuration</span>
        </div>

        <fieldset disabled={!isSuperAdmin} className="space-y-4 text-xs">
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
        </fieldset>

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
      )}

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

      {canManagePricing && (
        <div className="bg-slate-900 border border-slate-800 rounded-xl p-6 space-y-5">
          <div>
            <h2 className="text-base font-bold text-white">Pricing Rates &amp; Packages</h2>
            <p className="text-xs text-slate-400">Manage persisted hourly rates and session packages used by PricingEngine. Changes apply to new quotes only.</p>
          </div>

          {pricingError && <p role="alert" className="p-3 bg-rose-500/10 border border-rose-500/30 text-rose-400 text-xs rounded-lg">{pricingError}</p>}
          {pricingMessage && <p role="status" className="p-3 bg-emerald-500/10 border border-emerald-500/30 text-emerald-400 text-xs rounded-lg">{pricingMessage}</p>}
          {pricingLoading && <p role="status" className="text-xs text-slate-400">Loading pricing catalog…</p>}

          <form onSubmit={saveRate} className="space-y-3 border border-slate-800 rounded-lg p-4 bg-slate-950/60 text-xs">
            <h3 className="font-semibold text-white">{editingRateId ? 'Edit Hourly Rate' : 'Create Hourly Rate'}</h3>
            <div className="grid grid-cols-1 sm:grid-cols-3 gap-3">
              <label className="block space-y-1">
                <span>Rate Name</span>
                <input aria-label="Rate name" required value={rateName} onChange={e => setRateName(e.target.value)} className="w-full px-3 py-2 bg-slate-950 border border-slate-700 rounded text-white" />
              </label>
              <label className="block space-y-1">
                <span>Hourly Rate (INR)</span>
                <input aria-label="Hourly rate" type="number" step="0.01" min="0.01" required value={rateHourly} onChange={e => setRateHourly(e.target.value)} className="w-full px-3 py-2 bg-slate-950 border border-slate-700 rounded text-white" />
              </label>
              <label className="block space-y-1">
                <span>Minimum Charge</span>
                <input aria-label="Minimum charge" type="number" step="0.01" min="0" value={rateMinCharge} onChange={e => setRateMinCharge(e.target.value)} className="w-full px-3 py-2 bg-slate-950 border border-slate-700 rounded text-white" />
              </label>
              <label className="block space-y-1">
                <span>Weekend Rate</span>
                <input aria-label="Weekend rate" type="number" step="0.01" min="0.01" value={rateWeekend} onChange={e => setRateWeekend(e.target.value)} className="w-full px-3 py-2 bg-slate-950 border border-slate-700 rounded text-white" />
              </label>
              <label className="block space-y-1">
                <span>Peak Rate</span>
                <input aria-label="Peak rate" type="number" step="0.01" min="0.01" value={ratePeak} onChange={e => setRatePeak(e.target.value)} className="w-full px-3 py-2 bg-slate-950 border border-slate-700 rounded text-white" />
              </label>
              <label className="block space-y-1">
                <span>Description</span>
                <input aria-label="Rate description" value={rateDesc} onChange={e => setRateDesc(e.target.value)} className="w-full px-3 py-2 bg-slate-950 border border-slate-700 rounded text-white" />
              </label>
              <label className="block space-y-1">
                <span>Peak Start Hour (0-23)</span>
                <input aria-label="Peak start hour" type="number" min="0" max="23" value={ratePeakStart} onChange={e => setRatePeakStart(e.target.value)} className="w-full px-3 py-2 bg-slate-950 border border-slate-700 rounded text-white" />
              </label>
              <label className="block space-y-1">
                <span>Peak End Hour (0-23)</span>
                <input aria-label="Peak end hour" type="number" min="0" max="23" value={ratePeakEnd} onChange={e => setRatePeakEnd(e.target.value)} className="w-full px-3 py-2 bg-slate-950 border border-slate-700 rounded text-white" />
              </label>
              <div className="flex items-end gap-4 pb-2">
                <label className="flex items-center gap-1.5"><input type="checkbox" checked={rateActive} onChange={e => setRateActive(e.target.checked)} />Active</label>
                <label className="flex items-center gap-1.5"><input type="checkbox" checked={rateDefault} onChange={e => setRateDefault(e.target.checked)} />Default</label>
              </div>
            </div>
            <div className="flex gap-2">
              <button type="submit" disabled={pricingSaving} className="px-4 py-2 bg-emerald-600 rounded text-white font-semibold disabled:opacity-50">
                {editingRateId ? 'Save Rate' : 'Create Rate'}
              </button>
              {editingRateId && (
                <button type="button" onClick={resetRateForm} className="px-3 py-2 bg-slate-800 rounded text-slate-300">Cancel Edit</button>
              )}
            </div>
          </form>

          {rates.length > 0 && (
            <div className="overflow-x-auto">
              <table className="w-full text-left text-xs">
                <thead className="text-slate-400 border-b border-slate-800 uppercase">
                  <tr>
                    <th className="py-2 pr-3">Rate</th>
                    <th className="py-2 pr-3">Hourly</th>
                    <th className="py-2 pr-3">Weekend / Peak</th>
                    <th className="py-2 pr-3">Status</th>
                    <th className="py-2 text-right">Actions</th>
                  </tr>
                </thead>
                <tbody className="divide-y divide-slate-800">
                  {rates.map(r => (
                    <tr key={r.id}>
                      <td className="py-2 pr-3 font-medium text-white">
                        {r.name} {r.isDefault && <span className="ml-1 px-1.5 py-0.5 rounded bg-emerald-500/20 text-emerald-300 text-[10px]">DEFAULT</span>}
                      </td>
                      <td className="py-2 pr-3">₹{r.hourlyRate.toFixed(2)}</td>
                      <td className="py-2 pr-3 text-slate-400">
                        {r.weekendRate != null ? `Wknd ₹${r.weekendRate}` : '—'} · {r.peakRate != null ? `Peak ₹${r.peakRate} (${r.peakStartHour}-${r.peakEndHour}h)` : 'No peak'}
                      </td>
                      <td className="py-2 pr-3">{r.isActive ? 'Active' : 'Disabled'}</td>
                      <td className="py-2 text-right space-x-2">
                        <button type="button" onClick={() => editRate(r)} className="px-2 py-1 rounded bg-slate-800 text-slate-200">Edit Rate</button>
                        <button type="button" disabled={pricingSaving} onClick={() => void toggleRateActive(r)} className="px-2 py-1 rounded bg-slate-800 text-slate-200">
                          {r.isActive ? 'Disable Rate' : 'Enable Rate'}
                        </button>
                      </td>
                    </tr>
                  ))}
                </tbody>
              </table>
            </div>
          )}

          <form onSubmit={savePackage} className="space-y-3 border border-slate-800 rounded-lg p-4 bg-slate-950/60 text-xs">
            <h3 className="font-semibold text-white">{editingPkgId ? 'Edit Session Package' : 'Create Session Package'}</h3>
            <div className="grid grid-cols-1 sm:grid-cols-4 gap-3">
              <label className="block space-y-1">
                <span>Package Name</span>
                <input aria-label="Package name" required value={pkgName} onChange={e => setPkgName(e.target.value)} className="w-full px-3 py-2 bg-slate-950 border border-slate-700 rounded text-white" />
              </label>
              <label className="block space-y-1">
                <span>Duration (min)</span>
                <input aria-label="Package duration" type="number" min="1" step="1" required value={pkgMinutes} onChange={e => setPkgMinutes(e.target.value)} className="w-full px-3 py-2 bg-slate-950 border border-slate-700 rounded text-white" />
              </label>
              <label className="block space-y-1">
                <span>Package Price</span>
                <input aria-label="Package price" type="number" min="0" step="0.01" required value={pkgPrice} onChange={e => setPkgPrice(e.target.value)} className="w-full px-3 py-2 bg-slate-950 border border-slate-700 rounded text-white" />
              </label>
              <label className="flex items-end gap-2 pb-2">
                <input type="checkbox" checked={pkgActive} onChange={e => setPkgActive(e.target.checked)} />Active
              </label>
            </div>
            <button type="submit" disabled={pricingSaving} className="px-4 py-2 bg-emerald-600 rounded text-white font-semibold disabled:opacity-50">
              {editingPkgId ? 'Save Package' : 'Create Package'}
            </button>
          </form>

          {packages.length > 0 && (
            <ul className="divide-y divide-slate-800 text-xs">
              {packages.map(p => (
                <li key={p.id} className="py-2 flex items-center justify-between gap-3">
                  <span className="text-white">{p.name} · {p.durationMinutes} min · ₹{p.price.toFixed(2)} ({p.isActive ? 'Active' : 'Disabled'})</span>
                  <div className="space-x-2">
                    <button type="button" onClick={() => { setEditingPkgId(p.id); setPkgName(p.name); setPkgDesc(p.description ?? ''); setPkgMinutes(String(p.durationMinutes)); setPkgPrice(String(p.price)); setPkgActive(p.isActive); }} className="px-2 py-1 rounded bg-slate-800 text-slate-200">Edit Package</button>
                    <button type="button" disabled={pricingSaving} onClick={() => void togglePackageActive(p)} className="px-2 py-1 rounded bg-slate-800 text-slate-200">
                      {p.isActive ? 'Disable Package' : 'Enable Package'}
                    </button>
                  </div>
                </li>
              ))}
            </ul>
          )}
        </div>
      )}

      <div className="bg-slate-900 border border-slate-800 rounded-xl p-6 space-y-3">
        <div className="flex flex-wrap items-center justify-between gap-3">
          <div>
            <h2 className="text-sm font-semibold text-white">Tax Quote Verification (60 min Default Hourly Rate)</h2>
            <p className="text-xs text-slate-400">Requests a live server quote from PricingEngine using persisted tax settings.</p>
          </div>
          <div className="flex items-center gap-2">
            {rates.some(r => r.isActive) && (
              <select
                aria-label="Verification rate"
                value={verifyQuoteRateId}
                onChange={e => setVerifyQuoteRateId(e.target.value)}
                className="px-2.5 py-2 bg-slate-950 border border-slate-700 rounded-lg text-xs text-white"
              >
                <option value="">Default active rate</option>
                {rates.filter(r => r.isActive).map(r => (
                  <option key={r.id} value={r.id}>{r.name}</option>
                ))}
              </select>
            )}
            {!isSuperAdmin && (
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
