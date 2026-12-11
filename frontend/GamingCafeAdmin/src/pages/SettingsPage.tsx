import React, { useEffect, useState } from 'react';
import { readApiError, apiMessage } from '../services/api-error';
import { apiClient } from '../services/api';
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
  const isSuperAdmin = user?.roles?.includes('SUPER_ADMIN') ?? false;
  const canManagePricing = isSuperAdmin || (user?.roles?.includes('ADMIN') ?? false);
  // Every value comes from the server; nothing is pre-filled with sample data.
  const [heartbeatInterval, setHeartbeatInterval] = useState('');
  const [heartbeatTimeout, setHeartbeatTimeout] = useState('');
  const [cafeName, setCafeName] = useState('');
  const [maxPendingDevices, setMaxPendingDevices] = useState('');
  const [tokenExpiryMinutes, setTokenExpiryMinutes] = useState('');
  const [loaded, setLoaded] = useState(false);
  const [message, setMessage] = useState('');
  const [policyError, setPolicyError] = useState('');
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

  // Task 8: Pricing Rates & Packages state
  const [rates, setRates] = useState<SessionRate[]>([]);
  const [packages, setPackages] = useState<SessionPackage[]>([]);
  const [pricingLoading, setPricingLoading] = useState(false);
  const [pricingSaving, setPricingSaving] = useState(false);
  const [pricingError, setPricingError] = useState('');
  const [pricingMessage, setPricingMessage] = useState('');
  const [editingRateId, setEditingRateId] = useState<string | null>(null);
  const [rateName, setRateName] = useState('');
  const [rateDesc, setRateDesc] = useState('');
  const [rateHourly, setRateHourly] = useState('');
  const [rateWeekend, setRateWeekend] = useState('');
  const [ratePeak, setRatePeak] = useState('');
  const [ratePeakStart, setRatePeakStart] = useState('');
  const [ratePeakEnd, setRatePeakEnd] = useState('');
  const [rateMinCharge, setRateMinCharge] = useState('');
  const [rateActive, setRateActive] = useState(true);
  const [rateDefault, setRateDefault] = useState(false);

  const [editingPkgId, setEditingPkgId] = useState<string | null>(null);
  const [pkgName, setPkgName] = useState('');
  const [pkgDesc, setPkgDesc] = useState('');
  const [pkgMinutes, setPkgMinutes] = useState('');
  const [pkgPrice, setPkgPrice] = useState('');
  const [pkgActive, setPkgActive] = useState(true);

  const fetchSettings = async () => {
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
      if (res.data['max_pending_devices'] !== undefined) {
        setMaxPendingDevices(unquote(res.data['max_pending_devices']));
      }
      if (res.data['token_expiry_minutes'] !== undefined) {
        setTokenExpiryMinutes(unquote(res.data['token_expiry_minutes']));
      }
      setLoaded(true);
    } catch (err) {
      setLoadError(`Saved settings could not be loaded, so saving is turned off. ${readApiError(err).message.replace(/\.$/, '')}.`);
    }
  };

  const loadPricing = async () => {
    if (!canManagePricing) return;
    setPricingLoading(true);
    setPricingError('');
    try {
      const [rateRows, pkgRows] = await Promise.all([listPricingRates(), listPricingPackages()]);
      setRates(rateRows);
      setPackages(pkgRows);
    } catch (err) {
      setPricingError(readApiError(err).message || 'Could not load pricing rates and packages.');
    } finally {
      setPricingLoading(false);
    }
  };

  useEffect(() => {
    void fetchSettings();
  }, []);

  useEffect(() => {
    if (loaded && canManagePricing) {
      void loadPricing();
    }
  }, [loaded, canManagePricing]);

  const handleSave = async (e: React.FormEvent) => {
    e.preventDefault();
    if (!loaded) return;
    setMessage('');
    setPolicyError('');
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
      await fetchSettings();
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
      setVerifyQuote(null);
      await fetchSettings();
    } catch (err) {
      setTaxMessage(`Tax settings could not be saved: ${apiMessage(err)}`);
    }
  };

  const runVerifyQuote = async () => {
    setVerifyingQuote(true);
    setVerifyQuoteError('');
    try {
      const q = await fetchSessionPriceQuote({
        pricingType: 'HOURLY',
        durationMinutes: 60,
        ...(verifyQuoteRateId ? { rateId: verifyQuoteRateId } : {}),
      });
      setVerifyQuote(q);
    } catch (err) {
      setVerifyQuote(null);
      setVerifyQuoteError(readApiError(err).message || 'Could not calculate verification quote.');
    } finally {
      setVerifyingQuote(false);
    }
  };

  const resetRateForm = () => {
    setEditingRateId(null);
    setRateName('');
    setRateDesc('');
    setRateHourly('');
    setRateWeekend('');
    setRatePeak('');
    setRatePeakStart('');
    setRatePeakEnd('');
    setRateMinCharge('');
    setRateActive(true);
    setRateDefault(false);
  };

  const editRate = (r: SessionRate) => {
    setEditingRateId(r.id);
    setRateName(r.name);
    setRateDesc(r.description ?? '');
    setRateHourly(String(r.hourlyRate));
    setRateWeekend(r.weekendRate != null ? String(r.weekendRate) : '');
    setRatePeak(r.peakRate != null ? String(r.peakRate) : '');
    setRatePeakStart(r.peakStartHour != null ? String(r.peakStartHour) : '');
    setRatePeakEnd(r.peakEndHour != null ? String(r.peakEndHour) : '');
    setRateMinCharge(r.minimumCharge != null ? String(r.minimumCharge) : '');
    setRateActive(r.isActive);
    setRateDefault(r.isDefault);
    setPricingError('');
    setPricingMessage('');
  };

  const saveRate = async (e: React.FormEvent) => {
    e.preventDefault();
    setPricingError('');
    setPricingMessage('');
    const name = rateName.trim();
    const hourlyRate = Number(rateHourly);
    if (!name || name.length > 100) {
      setPricingError('Rate name is required (at most 100 characters).');
      return;
    }
    if (!Number.isFinite(hourlyRate) || hourlyRate <= 0) {
      setPricingError('Hourly rate must be greater than zero.');
      return;
    }
    if (rateDefault && !rateActive) {
      setPricingError('The default rate must be active.');
      return;
    }
    const weekendRate = rateWeekend.trim() ? Number(rateWeekend) : null;
    if (weekendRate !== null && (!Number.isFinite(weekendRate) || weekendRate <= 0)) {
      setPricingError('Weekend rate must be greater than zero.');
      return;
    }
    const minCharge = rateMinCharge.trim() ? Number(rateMinCharge) : null;
    if (minCharge !== null && (!Number.isFinite(minCharge) || minCharge < 0)) {
      setPricingError('Minimum charge must be zero or more.');
      return;
    }
    const hasPeakRate = ratePeak.trim() !== '';
    const hasPeakStart = ratePeakStart.trim() !== '';
    const hasPeakEnd = ratePeakEnd.trim() !== '';
    if (hasPeakRate || hasPeakStart || hasPeakEnd) {
      if (!hasPeakRate || !hasPeakStart || !hasPeakEnd) {
        setPricingError('Peak pricing requires peak rate, peak start hour, and peak end hour together.');
        return;
      }
      const peakVal = Number(ratePeak);
      const startHr = Number(ratePeakStart);
      const endHr = Number(ratePeakEnd);
      if (!Number.isFinite(peakVal) || peakVal <= 0) {
        setPricingError('Peak rate must be greater than zero.');
        return;
      }
      if (!Number.isInteger(startHr) || !Number.isInteger(endHr) || startHr < 0 || startHr > 23 || endHr < 0 || endHr > 23 || startHr > endHr) {
        setPricingError('Peak hours must be whole numbers between 0 and 23, with start hour <= end hour.');
        return;
      }
    }
    const payload = {
      name,
      description: rateDesc.trim() || null,
      hourlyRate,
      weekendRate: rateWeekend.trim() ? Number(rateWeekend) : null,
      peakRate: ratePeak.trim() ? Number(ratePeak) : null,
      peakStartHour: ratePeakStart.trim() ? Number(ratePeakStart) : null,
      peakEndHour: ratePeakEnd.trim() ? Number(ratePeakEnd) : null,
      minimumCharge: rateMinCharge.trim() ? Number(rateMinCharge) : null,
      isActive: rateActive,
      isDefault: rateDefault,
    };

    setPricingSaving(true);
    try {
      if (editingRateId) {
        await updatePricingRate(editingRateId, payload);
        setPricingMessage(`Rate "${name}" updated.`);
      } else {
        await createPricingRate(payload);
        setPricingMessage(`Rate "${name}" created.`);
      }
      resetRateForm();
      await loadPricing();
    } catch (err) {
      setPricingError(readApiError(err).message || 'Could not save pricing rate.');
    } finally {
      setPricingSaving(false);
    }
  };

  const toggleRateActive = async (r: SessionRate) => {
    setPricingError('');
    setPricingMessage('');
    setPricingSaving(true);
    try {
      await updatePricingRate(r.id, {
        name: r.name,
        description: r.description ?? null,
        hourlyRate: r.hourlyRate,
        weekendRate: r.weekendRate ?? null,
        peakRate: r.peakRate ?? null,
        peakStartHour: r.peakStartHour ?? null,
        peakEndHour: r.peakEndHour ?? null,
        minimumCharge: r.minimumCharge ?? null,
        isActive: !r.isActive,
        isDefault: r.isDefault,
      });
      setPricingMessage(`Rate "${r.name}" ${!r.isActive ? 'enabled' : 'disabled'}.`);
      await loadPricing();
    } catch (err) {
      setPricingError(readApiError(err).message || 'Could not toggle rate status.');
    } finally {
      setPricingSaving(false);
    }
  };

  const savePackage = async (e: React.FormEvent) => {
    e.preventDefault();
    setPricingError('');
    setPricingMessage('');
    const name = pkgName.trim();
    const durationMinutes = Number(pkgMinutes);
    const price = Number(pkgPrice);
    if (!name || name.length > 100) {
      setPricingError('Package name is required.');
      return;
    }
    if (!Number.isInteger(durationMinutes) || durationMinutes < 1) {
      setPricingError('Package duration must be a positive whole number of minutes.');
      return;
    }
    if (!Number.isFinite(price) || price < 0) {
      setPricingError('Package price must be zero or more.');
      return;
    }
    setPricingSaving(true);
    try {
      const payload = {
        name,
        description: pkgDesc.trim() || null,
        durationMinutes,
        price,
        isActive: pkgActive,
      };
      if (editingPkgId) {
        await updatePricingPackage(editingPkgId, payload);
        setPricingMessage(`Package "${name}" updated.`);
      } else {
        await createPricingPackage(payload);
        setPricingMessage(`Package "${name}" created.`);
      }
      setEditingPkgId(null);
      setPkgName('');
      setPkgDesc('');
      setPkgMinutes('');
      setPkgPrice('');
      setPkgActive(true);
      await loadPricing();
    } catch (err) {
      setPricingError(readApiError(err).message || 'Could not save package.');
    } finally {
      setPricingSaving(false);
    }
  };

  const togglePackageActive = async (p: SessionPackage) => {
    setPricingError('');
    setPricingMessage('');
    setPricingSaving(true);
    try {
      await updatePricingPackage(p.id, {
        name: p.name,
        description: p.description ?? null,
        durationMinutes: p.durationMinutes,
        price: p.price,
        isActive: !p.isActive,
      });
      setPricingMessage(`Package "${p.name}" ${!p.isActive ? 'enabled' : 'disabled'}.`);
      await loadPricing();
    } catch (err) {
      setPricingError(readApiError(err).message || 'Could not toggle package status.');
    } finally {
      setPricingSaving(false);
    }
  };

  return (
    <div className="max-w-4xl space-y-6">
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

          <div className="grid grid-cols-1 sm:grid-cols-2 gap-4">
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
                min="10"
                max="3600"
                value={heartbeatTimeout}
                onChange={(e) => setHeartbeatTimeout(e.target.value)}
                className="w-full px-3 py-2 bg-slate-950 border border-slate-700 rounded-lg text-white"
              />
              <span className="text-[11px] text-slate-500 mt-1 block">
                Threshold after which stations lacking heartbeats transition from ONLINE to OFFLINE.
              </span>
            </div>

            <div>
              <label htmlFor="max-pending-devices" className="block text-slate-400 font-semibold uppercase mb-1">
                Max Pending Device Approvals
              </label>
              <input
                id="max-pending-devices"
                type="number"
                min="1"
                max="1000"
                placeholder="Persisted policy (optional)"
                value={maxPendingDevices}
                onChange={(e) => setMaxPendingDevices(e.target.value)}
                className="w-full px-3 py-2 bg-slate-950 border border-slate-700 rounded-lg text-white"
              />
            </div>

            <div>
              <label htmlFor="token-expiry-minutes" className="block text-slate-400 font-semibold uppercase mb-1">
                Session Token Expiry Policy (Minutes)
              </label>
              <input
                id="token-expiry-minutes"
                type="number"
                min="5"
                max="1440"
                placeholder="Persisted policy (optional)"
                value={tokenExpiryMinutes}
                onChange={(e) => setTokenExpiryMinutes(e.target.value)}
                className="w-full px-3 py-2 bg-slate-950 border border-slate-700 rounded-lg text-white"
              />
            </div>
          </div>
        </fieldset>

        {isSuperAdmin ? (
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
        ) : (
          <p className="text-xs text-slate-400">Only SUPER_ADMIN (Owner) can modify global LAN and security policy settings.</p>
        )}
      </form>
      {!isSuperAdmin && (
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

      {isSuperAdmin && <form onSubmit={saveTax} className="bg-slate-900 border border-slate-800 rounded-xl p-6 space-y-3">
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
          <button type="submit" disabled={!loaded} className="px-4 py-2 bg-emerald-600 rounded-lg text-white text-sm font-semibold disabled:opacity-50 disabled:cursor-not-allowed">Save tax settings</button>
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
