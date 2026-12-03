import React, { useState, useEffect } from 'react';
import { useLocation } from 'react-router-dom';
import { apiClient } from '../services/api';
import { devices as deviceService } from '../services/devices';
import { getSignalRConnection, startSignalR } from '../services/signalr';
import { Device, GamingSession, SessionPackage, SessionExtensionRequest } from '../types';
import { 
  Play, Pause, PlayCircle, Clock, PlusCircle, XCircle, 
  RefreshCw, CheckCircle2, AlertCircle, ShieldAlert, DollarSign,
  Laptop, User as UserIcon, Tag
} from 'lucide-react';

export const SessionsPage: React.FC = () => {
  const location = useLocation();
  const [customer, setCustomer] = useState<{ id: string; name: string; phone: string | null } | null>(
    location.state?.customer ?? null,
  );
  const [devices, setDevices] = useState<Device[]>([]);
  const [activeSessions, setActiveSessions] = useState<GamingSession[]>([]);
  const [packages, setPackages] = useState<SessionPackage[]>([]);
  const [extensionRequests, setExtensionRequests] = useState<SessionExtensionRequest[]>([]);
  const [loading, setLoading] = useState<boolean>(true);
  const [selectedDevice, setSelectedDevice] = useState<Device | null>(null);

  // Start Session Modal State
  const [isStartModalOpen, setIsStartModalOpen] = useState(false);
  const [customerName, setCustomerName] = useState('');
  const [customerPhone, setCustomerPhone] = useState('');
  const [pricingType, setPricingType] = useState<'HOURLY' | 'PACKAGE'>('HOURLY');
  const [selectedPackageId, setSelectedPackageId] = useState('');
  const [durationMinutes, setDurationMinutes] = useState(60);
  const [discountAmount, setDiscountAmount] = useState(0);
  const [calculatedPrice, setCalculatedPrice] = useState<number | null>(null);
  const [quoteError, setQuoteError] = useState(false);

  // Extend Session Modal State
  const [isExtendModalOpen, setIsExtendModalOpen] = useState(false);
  const [extendSessionTarget, setExtendSessionTarget] = useState<GamingSession | null>(null);
  const [extendMinutes, setExtendMinutes] = useState(30);
  const [extendQuote, setExtendQuote] = useState<number | null>(null);
  const [extendQuoteError, setExtendQuoteError] = useState(false);

  const fetchData = async () => {
    try {
      setLoading(true);
      const [devRes, sessRes, pkgRes, extRes] = await Promise.all([
        deviceService.list(),
        apiClient.get<GamingSession[]>('/sessions/active'),
        apiClient.get<SessionPackage[]>('/sessions/packages'),
        apiClient.get<SessionExtensionRequest[]>('/sessions/extension-requests/pending')
      ]);

      setDevices(devRes.filter(d => d.registrationStatus === 'APPROVED'));
      setActiveSessions(sessRes.data);
      setPackages(pkgRes.data);
      setExtensionRequests(extRes.data);
    } catch (err) {
      console.error('Failed to load session data:', err);
    } finally {
      setLoading(false);
    }
  };

  useEffect(() => {
    fetchData();
    const hub = getSignalRConnection();
    const onExtensionRequest = () => { void fetchData(); };
    hub.on('ExtensionRequestReceived', onExtensionRequest);
    hub.on('ExtensionReviewed', onExtensionRequest);
    void startSignalR();
    const interval = setInterval(fetchData, 4000);
    return () => {
      clearInterval(interval);
      hub.off('ExtensionRequestReceived', onExtensionRequest);
      hub.off('ExtensionReviewed', onExtensionRequest);
    };
  }, []);

  useEffect(() => {
    setCalculatedPrice(null);
    setQuoteError(false);
    if (!isStartModalOpen || (pricingType === 'PACKAGE' && !selectedPackageId)) return;

    const request = new AbortController();
    apiClient.get<{ totalAmount: number }>('/sessions/calculate-price', {
      params: { pricingType, durationMinutes, packageId: selectedPackageId || undefined, discount: discountAmount },
      signal: request.signal,
    }).then(response => setCalculatedPrice(response.data.totalAmount))
      .catch(() => { if (!request.signal.aborted) setQuoteError(true); });
    return () => request.abort();
  }, [isStartModalOpen, pricingType, selectedPackageId, durationMinutes, discountAmount]);

  useEffect(() => {
    setExtendQuote(null);
    setExtendQuoteError(false);
    if (!isExtendModalOpen) return;
    const request = new AbortController();
    apiClient.get<{ totalAmount: number }>('/sessions/calculate-price', {
      params: { pricingType: 'HOURLY', durationMinutes: extendMinutes }, signal: request.signal,
    }).then(response => setExtendQuote(response.data.totalAmount))
      .catch(() => { if (!request.signal.aborted) setExtendQuoteError(true); });
    return () => request.abort();
  }, [isExtendModalOpen, extendMinutes]);

  const handleStartSession = async (e: React.FormEvent) => {
    e.preventDefault();
    if (!selectedDevice) return;

    try {
      await apiClient.post('/sessions/start', {
        deviceId: selectedDevice.id,
        customerId: customer?.id,
        customerName: customer?.name ?? customerName,
        customerPhone: customer?.phone ?? customerPhone,
        pricingType,
        packageId: pricingType === 'PACKAGE' ? selectedPackageId : null,
        durationMinutes: pricingType === 'PACKAGE' ? (packages.find(p => p.id === selectedPackageId)?.durationMinutes || durationMinutes) : durationMinutes,
        discountAmount: Number(discountAmount)
      });
      setIsStartModalOpen(false);
      setCustomerName('');
      setCustomerPhone('');
      setCustomer(null);
      setSelectedDevice(null);
      await fetchData();
    } catch (err: any) {
      alert(err.response?.data?.message || 'Failed to start session');
    }
  };

  const handlePauseSession = async (sessionId: string) => {
    try {
      await apiClient.post(`/sessions/${sessionId}/pause`);
      await fetchData();
    } catch (err: any) {
      alert(err.response?.data?.message || 'Failed to pause session');
    }
  };

  const handleResumeSession = async (sessionId: string) => {
    try {
      await apiClient.post(`/sessions/${sessionId}/resume`);
      await fetchData();
    } catch (err: any) {
      alert(err.response?.data?.message || 'Failed to resume session');
    }
  };

  const handleEndSession = async (sessionId: string) => {
    if (!confirm('Are you sure you want to end this gaming session? The PC will be locked.')) return;
    try {
      await apiClient.post(`/sessions/${sessionId}/end`);
      await fetchData();
    } catch (err: any) {
      alert(err.response?.data?.message || 'Failed to end session');
    }
  };

  const handleReviewExtension = async (requestId: string, approved: boolean) => {
    try {
      await apiClient.post(`/sessions/extension-requests/${requestId}/review`, {
        approved,
        adminNotes: approved ? 'Approved by admin' : 'Rejected by admin'
      });
      await fetchData();
    } catch (err: any) {
      alert(err.response?.data?.message || 'Failed to review extension request');
    }
  };

  const handleManualExtend = async (e: React.FormEvent) => {
    e.preventDefault();
    if (!extendSessionTarget) return;

    try {
      await apiClient.post(`/sessions/${extendSessionTarget.id}/extend`, {
        additionalMinutes: Number(extendMinutes)
      });
      setIsExtendModalOpen(false);
      setExtendSessionTarget(null);
      await fetchData();
    } catch (err: any) {
      alert(err.response?.data?.message || 'Failed to extend session');
    }
  };

  const formatTimeRemaining = (seconds: number) => {
    if (seconds <= 0) return '00:00:00';
    const h = Math.floor(seconds / 3600);
    const m = Math.floor((seconds % 3600) / 60);
    const s = seconds % 60;
    return `${h.toString().padStart(2, '0')}:${m.toString().padStart(2, '0')}:${s.toString().padStart(2, '0')}`;
  };

  return (
    <div className="space-y-6">
      {/* Header */}
      <div className="flex justify-between items-center bg-slate-900 border border-slate-800 p-6 rounded-2xl shadow-xl">
        <div>
          <h1 className="text-2xl font-black tracking-tight text-white flex items-center gap-3">
            <Clock className="w-7 h-7 text-indigo-400" />
            Gaming Session Operations
          </h1>
          <p className="text-sm text-slate-400 mt-1">
            Real-time station monitoring, billing, and timer synchronization.
          </p>
        </div>
        <button 
          onClick={fetchData}
          className="flex items-center gap-2 px-4 py-2 bg-slate-800 hover:bg-slate-700 text-slate-200 text-sm font-semibold rounded-xl border border-slate-700 transition-all shadow"
        >
          <RefreshCw className={`w-4 h-4 ${loading ? 'animate-spin text-indigo-400' : ''}`} />
          Refresh Fleet
        </button>
      </div>

      {/* Extension Requests Alert Banner */}
      {extensionRequests.length > 0 && (
        <div className="bg-amber-950/40 border border-amber-500/50 p-4 rounded-xl shadow-lg">
          <div className="flex items-center gap-3">
            <ShieldAlert className="w-6 h-6 text-amber-400 animate-pulse" />
            <h3 className="font-bold text-amber-200 text-base">
              Pending Customer Extension Requests ({extensionRequests.length})
            </h3>
          </div>
          <div className="mt-3 space-y-2">
            {extensionRequests.map(req => (
              <div key={req.id} className="flex justify-between items-center bg-slate-900/90 border border-amber-900/40 p-3 rounded-lg text-sm">
                <div>
                  <span className="font-bold text-white">{req.deviceCode}</span> – {req.customerName} requests 
                  <span className="font-bold text-amber-400 ml-1">+{req.requestedDurationMinutes} mins</span> 
                  (₹{req.calculatedAmount})
                </div>
                <div className="flex gap-2">
                  <button 
                    onClick={() => handleReviewExtension(req.id, true)}
                    className="px-3 py-1 bg-emerald-600 hover:bg-emerald-500 text-white font-bold rounded-lg text-xs"
                  >
                    Approve & Extend
                  </button>
                  <button 
                    onClick={() => handleReviewExtension(req.id, false)}
                    className="px-3 py-1 bg-red-600 hover:bg-red-500 text-white font-bold rounded-lg text-xs"
                  >
                    Reject
                  </button>
                </div>
              </div>
            ))}
          </div>
        </div>
      )}

      {/* Gaming Station Grid */}
      <div className="grid grid-cols-1 md:grid-cols-2 lg:grid-cols-3 xl:grid-cols-4 gap-5">
        {devices.map(device => {
          const session = activeSessions.find(s => s.deviceId === device.id);
          const isOccupied = !!session;
          const isPaused = session?.sessionStatus === 'PAUSED';

          return (
            <div 
              key={device.id} 
              className={`rounded-2xl border transition-all duration-300 p-5 flex flex-col justify-between shadow-xl ${
                !device.isOnline 
                  ? 'bg-slate-900/40 border-slate-800/80 opacity-70'
                  : isPaused
                    ? 'bg-amber-950/20 border-amber-500/40 ring-1 ring-amber-500/20'
                    : isOccupied 
                      ? 'bg-indigo-950/20 border-indigo-500/40 ring-1 ring-indigo-500/20'
                      : 'bg-slate-900 border-slate-800 hover:border-slate-700'
              }`}
            >
              <div>
                {/* Station Card Header */}
                <div className="flex justify-between items-start pb-3 border-b border-slate-800">
                  <div className="flex items-center gap-2">
                    <Laptop className="w-5 h-5 text-indigo-400" />
                    <div>
                      <h2 className="font-black text-white text-base leading-tight">{device.displayName}</h2>
                      <span className="text-xs font-mono text-slate-400">{device.deviceCode}</span>
                    </div>
                  </div>
                  <span className={`inline-flex items-center gap-1.5 px-2.5 py-0.5 rounded-full text-xs font-bold ${
                    device.isOnline ? 'bg-emerald-500/10 text-emerald-400 border border-emerald-500/20' : 'bg-slate-800 text-slate-400'
                  }`}>
                    <span className={`w-1.5 h-1.5 rounded-full ${device.isOnline ? 'bg-emerald-400 animate-pulse' : 'bg-slate-500'}`} />
                    {device.isOnline ? 'ONLINE' : 'OFFLINE'}
                  </span>
                </div>

                {/* Session Information */}
                {isOccupied ? (
                  <div className="py-4 space-y-3">
                    <div className="flex items-center justify-between">
                      <div className="flex items-center gap-2 text-sm text-slate-300">
                        <UserIcon className="w-4 h-4 text-indigo-400" />
                        <span className="font-bold text-white">{session.customerName}</span>
                      </div>
                      <span className={`text-xs px-2 py-0.5 rounded font-black tracking-wide ${
                        isPaused ? 'bg-amber-500/20 text-amber-300 border border-amber-500/40' : 'bg-emerald-500/20 text-emerald-300'
                      }`}>
                        {session.sessionStatus}
                      </span>
                    </div>

                    {/* Remaining Timer Badge */}
                    <div className="bg-slate-950 border border-slate-800 rounded-xl p-3 text-center">
                      <div className="text-xs uppercase tracking-wider text-slate-400 font-bold mb-1">Time Remaining</div>
                      <div className={`text-3xl font-black font-mono tracking-tight ${
                        isPaused ? 'text-amber-400' : session.remainingSeconds < 300 ? 'text-red-400 animate-pulse' : 'text-emerald-400'
                      }`}>
                        {formatTimeRemaining(session.remainingSeconds)}
                      </div>
                      <div className="text-xs text-slate-400 mt-1">
                        Allocated: {session.allocatedDurationMinutes}m | Paid: ₹{session.totalAmount}
                      </div>
                    </div>
                  </div>
                ) : (
                  <div className="py-8 text-center">
                    <CheckCircle2 className="w-10 h-10 text-emerald-500/40 mx-auto mb-2" />
                    <p className="text-sm font-semibold text-slate-400">Station Available</p>
                    <p className="text-xs text-slate-400 mt-0.5">Ready for new gaming session</p>
                  </div>
                )}
              </div>

              {/* Action Buttons */}
              <div className="pt-3 border-t border-slate-800/80">
                {isOccupied ? (
                  <div className="grid grid-cols-3 gap-2">
                    {isPaused ? (
                      <button 
                        onClick={() => handleResumeSession(session.id)}
                        className="flex items-center justify-center gap-1.5 py-2 px-2 bg-emerald-600 hover:bg-emerald-500 text-white rounded-xl text-xs font-bold transition shadow"
                        title="Resume Session & Unlock PC"
                      >
                        <PlayCircle className="w-3.5 h-3.5" /> Resume
                      </button>
                    ) : (
                      <button 
                        onClick={() => handlePauseSession(session.id)}
                        className="flex items-center justify-center gap-1.5 py-2 px-2 bg-amber-600 hover:bg-amber-500 text-white rounded-xl text-xs font-bold transition shadow"
                        title="Pause Session & Lock PC"
                      >
                        <Pause className="w-3.5 h-3.5" /> Pause
                      </button>
                    )}
                    <button 
                      onClick={() => { setExtendSessionTarget(session); setIsExtendModalOpen(true); }}
                      className="flex items-center justify-center gap-1.5 py-2 px-2 bg-indigo-600 hover:bg-indigo-500 text-white rounded-xl text-xs font-bold transition shadow"
                      title="Add Duration"
                    >
                      <PlusCircle className="w-3.5 h-3.5" /> Extend
                    </button>
                    <button 
                      onClick={() => handleEndSession(session.id)}
                      className="flex items-center justify-center gap-1.5 py-2 px-2 bg-red-600/80 hover:bg-red-600 text-white rounded-xl text-xs font-bold transition shadow"
                      title="End Session & Release PC"
                    >
                      <XCircle className="w-3.5 h-3.5" /> End
                    </button>
                  </div>
                ) : (
                  <button 
                    disabled={!device.isOnline}
                    onClick={() => { setSelectedDevice(device); setIsStartModalOpen(true); }}
                    className={`w-full py-2.5 px-4 rounded-xl text-xs font-bold flex items-center justify-center gap-2 transition shadow ${
                      device.isOnline 
                        ? 'bg-indigo-600 hover:bg-indigo-500 text-white cursor-pointer' 
                        : 'bg-slate-800 text-slate-400 cursor-not-allowed'
                    }`}
                  >
                    <Play className="w-3.5 h-3.5" /> Start Session
                  </button>
                )}
              </div>
            </div>
          );
        })}
      </div>

      {/* Start Session Modal */}
      {isStartModalOpen && selectedDevice && (
        <div className="fixed inset-0 z-50 flex items-center justify-center bg-black/75 backdrop-blur-sm p-4">
          <div className="bg-slate-900 border border-slate-800 rounded-2xl max-w-lg w-full p-6 shadow-2xl">
            <h2 className="text-xl font-bold text-white mb-1 flex items-center gap-2">
              <Play className="w-5 h-5 text-indigo-400" /> Start Gaming Session
            </h2>
            <p className="text-sm text-slate-400 mb-5">
              Station: <span className="font-bold text-white">{selectedDevice.displayName}</span> ({selectedDevice.deviceCode})
            </p>

            <form onSubmit={handleStartSession} className="space-y-4">
              {customer && (
                <div className="flex justify-between gap-3">
                  <span>Customer profile · {customer.name}</span>
                  <button type="button" className="underline" onClick={() => setCustomer(null)}>Use a guest</button>
                </div>
              )}
              {!customer && <div>
                <label className="block text-xs font-bold text-slate-300 mb-1">Customer Name *</label>
                <input 
                  type="text" 
                  required
                  value={customerName}
                  onChange={e => setCustomerName(e.target.value)}
                  placeholder="e.g. Rahul Sharma"
                  className="w-full bg-slate-950 border border-slate-800 rounded-xl px-3 py-2 text-white text-sm focus:outline-none focus:border-indigo-500"
                />
              </div>}

              {!customer && <div>
                <label className="block text-xs font-bold text-slate-300 mb-1">Customer Phone (Optional)</label>
                <input 
                  type="text" 
                  value={customerPhone}
                  onChange={e => setCustomerPhone(e.target.value)}
                  placeholder="e.g. +91 9876543210"
                  className="w-full bg-slate-950 border border-slate-800 rounded-xl px-3 py-2 text-white text-sm focus:outline-none focus:border-indigo-500"
                />
              </div>}

              <div className="grid grid-cols-2 gap-3">
                <div>
                  <label className="block text-xs font-bold text-slate-300 mb-1">Pricing Scheme</label>
                  <select 
                    value={pricingType}
                    onChange={e => setPricingType(e.target.value as any)}
                    className="w-full bg-slate-950 border border-slate-800 rounded-xl px-3 py-2 text-white text-sm focus:outline-none focus:border-indigo-500"
                  >
                    <option value="HOURLY">Hourly Billing</option>
                    <option value="PACKAGE">Prepaid Package</option>
                  </select>
                </div>

                {pricingType === 'PACKAGE' ? (
                  <div>
                    <label className="block text-xs font-bold text-slate-300 mb-1">Select Package</label>
                    <select 
                      value={selectedPackageId}
                      onChange={e => setSelectedPackageId(e.target.value)}
                      className="w-full bg-slate-950 border border-slate-800 rounded-xl px-3 py-2 text-white text-sm focus:outline-none focus:border-indigo-500"
                    >
                      <option value="">Choose Package...</option>
                      {packages.map(p => (
                        <option key={p.id} value={p.id}>{p.name} ({p.durationMinutes}m - ₹{p.price})</option>
                      ))}
                    </select>
                  </div>
                ) : (
                  <div>
                    <label className="block text-xs font-bold text-slate-300 mb-1">Duration (Minutes)</label>
                    <input 
                      type="number"
                      min="15"
                      step="15"
                      value={durationMinutes}
                      onChange={e => setDurationMinutes(Number(e.target.value))}
                      className="w-full bg-slate-950 border border-slate-800 rounded-xl px-3 py-2 text-white text-sm focus:outline-none focus:border-indigo-500"
                    />
                  </div>
                )}
              </div>

              <div className="grid grid-cols-2 gap-3">
                <div>
                  <label className="block text-xs font-bold text-slate-300 mb-1">Discount (₹)</label>
                  <input 
                    type="number"
                    min="0"
                    value={discountAmount}
                    onChange={e => setDiscountAmount(Number(e.target.value))}
                    className="w-full bg-slate-950 border border-slate-800 rounded-xl px-3 py-2 text-white text-sm focus:outline-none focus:border-indigo-500"
                  />
                </div>
                <p className="text-xs text-slate-400">Starting creates an unpaid invoice. Confirm cash receipt separately in Billing.</p>
              </div>

              {/* Total Calculation Display */}
              <div className="bg-slate-950 border border-slate-800 rounded-xl p-3 flex justify-between items-center">
                <span className="text-sm font-semibold text-slate-400">Total Payable Amount:</span>
                <span className="text-emerald-400" role="status">{calculatedPrice === null
                  ? quoteError ? 'Price unavailable' : 'Awaiting quote'
                  : `₹${calculatedPrice.toFixed(2)}`}</span>
              </div>

              <div className="flex justify-end gap-3 pt-3">
                <button 
                  type="button"
                  onClick={() => setIsStartModalOpen(false)}
                  className="px-4 py-2 bg-slate-800 hover:bg-slate-700 text-white rounded-xl text-sm font-bold"
                >
                  Cancel
                </button>
                <button 
                  type="submit"
                  disabled={calculatedPrice === null}
                  className="px-5 py-2 bg-indigo-600 hover:bg-indigo-500 text-white rounded-xl text-sm font-bold"
                >
                  Confirm & Start Session
                </button>
              </div>
            </form>
          </div>
        </div>
      )}

      {/* Manual Extend Modal */}
      {isExtendModalOpen && extendSessionTarget && (
        <div className="fixed inset-0 z-50 flex items-center justify-center bg-black/75 backdrop-blur-sm p-4">
          <div className="bg-slate-900 border border-slate-800 rounded-2xl max-w-sm w-full p-6 shadow-2xl">
            <h2 className="text-xl font-bold text-white mb-2 flex items-center gap-2">
              <PlusCircle className="w-5 h-5 text-indigo-400" /> Extend Session
            </h2>
            <p className="text-sm text-slate-400 mb-4">
              Adding time for <span className="font-bold text-white">{extendSessionTarget.customerName}</span> ({extendSessionTarget.deviceCode})
            </p>

            <form onSubmit={handleManualExtend} className="space-y-4">
              <div>
                <label className="block text-xs font-bold text-slate-300 mb-1">Additional Minutes</label>
                <select 
                  value={extendMinutes}
                  onChange={e => setExtendMinutes(Number(e.target.value))}
                  className="w-full bg-slate-950 border border-slate-800 rounded-xl px-3 py-2 text-white text-sm focus:outline-none focus:border-indigo-500"
                >
                  <option value={15}>15 Minutes</option>
                  <option value={30}>30 Minutes</option>
                  <option value={60}>60 Minutes</option>
                  <option value={120}>120 Minutes</option>
                </select>
                <p className="text-xs text-slate-400 mt-2">
                  {extendQuoteError ? 'Price unavailable. Check the configured rate.' :
                    extendQuote === null ? 'Calculating price…' : `Estimated charge: ₹${extendQuote.toFixed(2)}. Approval creates an unpaid invoice; the charge is recalculated on confirmation.`}
                </p>
              </div>

              <div className="flex justify-end gap-3 pt-3">
                <button 
                  type="button"
                  onClick={() => setIsExtendModalOpen(false)}
                  className="px-4 py-2 bg-slate-800 hover:bg-slate-700 text-white rounded-xl text-sm font-bold"
                >
                  Cancel
                </button>
                <button 
                  type="submit"
                  disabled={extendQuote === null}
                  className="px-5 py-2 bg-indigo-600 hover:bg-indigo-500 text-white rounded-xl text-sm font-bold"
                >
                  Confirm & Extend
                </button>
              </div>
            </form>
          </div>
        </div>
      )}
    </div>
  );
};
