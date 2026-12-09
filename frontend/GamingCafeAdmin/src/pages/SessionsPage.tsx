import React, { useState, useEffect, useRef } from 'react';
import { ModalFrame } from '../components/ModalFrame';
import { useLocation } from 'react-router-dom';
import { useIsFetching, useMutation, useMutationState, useQuery, useQueryClient } from '@tanstack/react-query';
import { useAuth } from '../contexts/AuthContext';
import { readApiError, sessionActionError } from '../services/api-error';
import { apiClient } from '../services/api';
import { devices as deviceService } from '../services/devices';
import { getSignalRConnection, paymentEvents, startSignalR, subscribeSignalRState } from '../services/signalr';
import { SessionTimer, Tabs, useClock } from '../../shared-ui/src/ui';
import { formatSessionTime, SessionHistory, sessionHistoryKey } from './SessionHistory';
import { canActOnSession, verifySessionAction } from '../services/session-actions';
import { readActiveSessions, useStartSessionCheck } from '../services/operational-state';
import { mergeActiveSessions, type TimedSession } from '../services/session-clock';
import { Device, GamingSession, SessionPackage, SessionExtensionRequest } from '../types';
import { 
  Play, Pause, PlayCircle, Clock, PlusCircle, XCircle, 
  RefreshCw, CheckCircle2, ShieldAlert,
  Laptop, User as UserIcon
} from 'lucide-react';

const managerKey = ['session-manager'] as const;
const devicesKey = [...managerKey, 'devices'] as const;
const activeKey = [...managerKey, 'active'] as const;
const extensionsKey = [...managerKey, 'extensions'] as const;
const manualExtendKey = [...managerKey, 'manual-extend'] as const;

export const SessionsPage: React.FC = () => {
  const location = useLocation();
  const cache = useQueryClient();
  const now = useClock();
  const [stationFilter, setStationFilter] = useState('');
  const [sessionFilter, setSessionFilter] = useState('');
  const refreshing = useIsFetching({ queryKey: managerKey }) > 0;
  const { user } = useAuth();
  const canStartOrReview = !!user?.roles.some(role => role === 'SUPER_ADMIN' || role === 'ADMIN');
  const canManage = canStartOrReview || !!user?.roles.includes('STAFF');
  const [customer, setCustomer] = useState<{ id: string; name: string; phone: string | null } | null>(
    location.state?.customer ?? null,
  );
  const devicesQuery = useQuery({
    queryKey: devicesKey, queryFn: () => deviceService.list('APPROVED'), enabled: canManage, refetchInterval: 4000,
    select: devices => devices.filter(device => device.registrationStatus === 'APPROVED'),
  });
  const activeQuery = useQuery({
    queryKey: activeKey,
    // Timers count down from the server's remainingSeconds as received, not from endTimeUtc.
    queryFn: async () => mergeActiveSessions(cache.getQueryData<TimedSession[]>(activeKey), await readActiveSessions()).sessions,
    enabled: canManage, refetchInterval: 4000,
  });
  const packagesQuery = useQuery({
    queryKey: [...managerKey, 'packages'],
    queryFn: async () => (await apiClient.get<SessionPackage[]>('/sessions/packages')).data,
    enabled: canStartOrReview,
  });
  const extensionsQuery = useQuery({
    queryKey: extensionsKey,
    queryFn: async () => (await apiClient.get<SessionExtensionRequest[]>('/sessions/extension-requests/pending')).data,
    enabled: canManage, refetchInterval: 4000,
  });
  const devices = devicesQuery.data ?? [];
  const activeSessions = activeQuery.data ?? [];
  const packages = packagesQuery.data ?? [];
  const extensionRequests = extensionsQuery.data ?? [];
  const stations = new Map<string, { device?: Device; session?: TimedSession }>();
  devices.forEach(device => stations.set(device.id, { device }));
  activeSessions.forEach(session => stations.set(session.deviceId, { ...stations.get(session.deviceId), session }));
  const visibleStations = [...stations].filter(([, { device, session }]) => {
    const search = stationFilter.trim().toLowerCase();
    const matchesStation = [
      device?.displayName, device?.deviceCode, device?.id,
      session?.deviceDisplayName, session?.deviceCode, session?.id, session?.customerName,
    ].some(value => value?.toLowerCase().includes(search));
    const matchesStatus = !sessionFilter
      || (sessionFilter === 'IDLE' ? !session : session?.sessionStatus === sessionFilter);
    return (!search || matchesStation) && matchesStatus;
  });
  const [selectedDeviceId, setSelectedDeviceId] = useState('');
  const selectedDevice = devices.find(device => device.id === selectedDeviceId);
  const canStartOn = (device: Device) =>
    canStartOrReview && !devicesQuery.isError && activeQuery.isSuccess &&
    device.isOnline && !device.isMaintenance && !stations.get(device.id)?.session;
  const submitting = useRef(false);
  const [busy, setBusy] = useState(false);
  const [actionError, setActionError] = useState('');
  const { mutateAsync: extendSession } = useMutation({
    mutationKey: manualExtendKey,
    mutationFn: async ({ sessionId, additionalMinutes }: { sessionId: string; additionalMinutes: number }) => {
      await verifySessionAction(sessionId, 'extend');
      return apiClient.post('/sessions/' + sessionId + '/extend', { additionalMinutes });
    },
  });
  const pendingExtensions = useMutationState({
    filters: { mutationKey: manualExtendKey, exact: true, status: 'pending' },
    select: mutation => (mutation.state.variables as { sessionId: string } | undefined)?.sessionId,
  });

  // Start Session Modal State
  const [isStartModalOpen, setIsStartModalOpen] = useState(false);
  const startCheck = useStartSessionCheck(canStartOrReview && isStartModalOpen ? selectedDevice?.id ?? '' : '');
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

  useEffect(() => {
    if (!canManage) return;
    const hub = getSignalRConnection();
    const refreshDevices = () => { void cache.invalidateQueries({ queryKey: devicesKey }); };
    const refreshActive = () => { void cache.invalidateQueries({ queryKey: activeKey }); };
    const refreshHistory = () => { void cache.invalidateQueries({ queryKey: sessionHistoryKey }); };
    const refreshPayment = () => {
      refreshActive();
      refreshHistory();
    };
    const refreshExtensions = () => {
      void cache.invalidateQueries({ queryKey: extensionsKey });
      refreshActive();
    };
    const refreshReviewed = () => {
      refreshExtensions();
      refreshHistory();
    };
    // The server sends every active session every 2 s. Patch this page's list from it so
    // pause, resume, extend and end show at once; completed or expired sessions drop out.
    let previousSnapshot: TimedSession[] | undefined;
    const onActiveSessions = (sessions: GamingSession[]) => {
      if (!Array.isArray(sessions)) return;
      const receivedAt = Date.now();
      const cached = cache.getQueryData<TimedSession[]>(activeKey);
      const merged = mergeActiveSessions(cached, sessions, receivedAt);
      if (cached) cache.setQueryData(activeKey, merged.sessions);
      if (merged.changed) refreshActive();
      if (mergeActiveSessions(previousSnapshot, sessions, receivedAt).changed) refreshHistory();
      previousSnapshot = merged.sessions;
    };
    const deviceEvents = ['DeviceConnected', 'DeviceDisconnected', 'DeviceStatusChanged', 'DeviceMaintenanceChanged', 'DeviceEnrollmentChanged'];
    deviceEvents.forEach(event => hub.on(event, refreshDevices));
    hub.on('ExtensionRequestReceived', refreshExtensions);
    hub.on('ExtensionReviewed', refreshReviewed);
    paymentEvents.forEach(event => hub.on(event, refreshPayment));
    hub.on('ActiveSessionsUpdated', onActiveSessions);
    const unsubscribe = subscribeSignalRState(state => {
      if (state !== 'Connected') return;
      refreshActive();
      refreshHistory();
    });
    void startSignalR();
    return () => {
      deviceEvents.forEach(event => hub.off(event, refreshDevices));
      hub.off('ExtensionRequestReceived', refreshExtensions);
      hub.off('ExtensionReviewed', refreshReviewed);
      paymentEvents.forEach(event => hub.off(event, refreshPayment));
      hub.off('ActiveSessionsUpdated', onActiveSessions);
      unsubscribe();
    };
  }, [cache, canManage]);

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

  const runSessionAction = async (request: () => Promise<unknown>, onSuccess: (() => void) | undefined, path: string) => {
    if (!canManage || submitting.current) return;
    submitting.current = true;
    setBusy(true);
    setActionError('');
    try {
      await request();
      onSuccess?.();
      void cache.invalidateQueries({ queryKey: ['cafe'] });
      void cache.invalidateQueries({ queryKey: sessionHistoryKey });
      await Promise.all([
        cache.invalidateQueries({ queryKey: activeKey }),
        cache.invalidateQueries({ queryKey: extensionsKey }),
      ]);
    } catch (error) {
      // Name the action that failed; the timer keeps the last state the server confirmed.
      setActionError(sessionActionError(path, readApiError(error).message));
    } finally {
      submitting.current = false;
      setBusy(false);
    }
  };
  const submit = (path: string, body?: object, onSuccess?: () => void) =>
    runSessionAction(() => apiClient.post(path, body), onSuccess, path);

  const handleStartSession = (e: React.FormEvent) => {
    e.preventDefault();
    if (!selectedDevice || !canStartOn(selectedDevice) || calculatedPrice === null || startCheck.reason) return;
    const request = {
      deviceId: selectedDevice.id,
      customerId: customer?.id,
      customerName: customer?.name ?? customerName,
      customerPhone: customer ? customer.phone : customerPhone,
      pricingType,
      packageId: pricingType === 'PACKAGE' ? selectedPackageId : null,
      durationMinutes: pricingType === 'PACKAGE' ? (packages.find(p => p.id === selectedPackageId)?.durationMinutes ?? durationMinutes) : durationMinutes,
      discountAmount,
    };
    void runSessionAction(async () => {
      await startCheck.verify();
      return apiClient.post('/sessions/start', request);
    }, () => {
      setIsStartModalOpen(false);
      setCustomerName('');
      setCustomerPhone('');
      setCustomer(null);
      setSelectedDeviceId('');
    }, '/sessions/start');
  };

  const handleTransition = (session: GamingSession, action: 'pause' | 'resume') => {
    if (!activeQuery.isSuccess || !canActOnSession(session, action)) return;
    void runSessionAction(async () => {
      await verifySessionAction(session.id, action);
      return apiClient.post('/sessions/' + session.id + '/' + action, undefined);
    }, undefined, '/sessions/' + session.id + '/' + action);
  };

  const handleEndSession = (sessionId: string) => {
    if (!canManage || submitting.current || !activeQuery.isSuccess ||
      !canActOnSession(activeSessions.find(session => session.id === sessionId), 'end') ||
      !confirm('End this gaming session? The PC will be locked.')) return;
    void runSessionAction(async () => {
      await verifySessionAction(sessionId, 'end');
      return apiClient.post('/sessions/' + sessionId + '/end', undefined);
    }, undefined, '/sessions/' + sessionId + '/end');
  };

  const handleManualExtend = (e: React.FormEvent) => {
    e.preventDefault();
    if (!extendSessionTarget || extendQuote === null) return;
    const sessionId = extendSessionTarget.id;
    if (!activeQuery.isSuccess || !canActOnSession(activeSessions.find(session => session.id === sessionId), 'extend')) {
      setActionError('This session is no longer available to extend. Refresh session data and try again.');
      return;
    }
    // Read the shared cache at submission time, before React updates the buttons.
    if (cache.isMutating({
      mutationKey: manualExtendKey,
      exact: true,
      predicate: mutation => (mutation.state.variables as { sessionId: string } | undefined)?.sessionId === sessionId,
    })) return;
    void runSessionAction(() => extendSession({ sessionId, additionalMinutes: extendMinutes }), () => {
      setIsExtendModalOpen(false);
      setExtendSessionTarget(null);
    }, '/sessions/' + sessionId + '/extend');
  };

  if (!canManage) return <p role="alert">Session Manager is unavailable for your role.</p>;

  const queries = [
    { label: 'Approved devices', query: devicesQuery },
    { label: 'Active sessions', query: activeQuery },
    ...(canStartOrReview ? [{ label: 'Session packages', query: packagesQuery }] : []),
    { label: 'Extension requests', query: extensionsQuery },
  ];

  const activePanel = (
    <div className="space-y-6">
      {(devicesQuery.isPending || activeQuery.isPending) && <p role="status">Loading stations and active sessions...</p>}
      {queries.map(({ label, query }) => query.isError && (
        <div key={label} role="alert">
          {label} could not be loaded. {readApiError(query.error).message}{' '}
          <button type="button" disabled={query.isFetching} onClick={() => void query.refetch()}>Retry {label.toLowerCase()}</button>
        </div>
      ))}
      {actionError && !isStartModalOpen && !isExtendModalOpen && <p role="alert">{actionError}</p>}
      {activeQuery.isSuccess && !activeSessions.length && <p>No active sessions.</p>}
      {devicesQuery.isSuccess && !devices.length && <p>No approved devices.</p>}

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
                {canStartOrReview && <div className="flex gap-2">
                  <button 
                    disabled={busy}
                    onClick={() => void submit('/sessions/extension-requests/' + req.id + '/review', { approved: true, adminNotes: 'Approved by admin' })}
                    className="px-3 py-1 bg-emerald-600 hover:bg-emerald-500 text-white font-bold rounded-lg text-xs"
                  >
                    Approve & Extend
                  </button>
                  <button 
                    disabled={busy}
                    onClick={() => void submit('/sessions/extension-requests/' + req.id + '/review', { approved: false, adminNotes: 'Rejected by admin' })}
                    className="px-3 py-1 bg-red-600 hover:bg-red-500 text-white font-bold rounded-lg text-xs"
                  >
                    Reject
                  </button>
                </div>}
              </div>
            ))}
          </div>
        </div>
      )}

      <div className="row">
        <label>Find station <input type="search" placeholder="Station, customer, or session ID" value={stationFilter} onChange={event => setStationFilter(event.target.value)} /></label>
        <label>Session state{' '}
          <select value={sessionFilter} onChange={event => setSessionFilter(event.target.value)}>
            <option value="">All stations</option>
            <option value="ACTIVE">Active</option>
            <option value="PAUSED">Paused</option>
            <option value="IDLE">No active session</option>
          </select>
        </label>
        <button type="button" className="secondary" disabled={!stationFilter.trim() && !sessionFilter}
          onClick={() => { setStationFilter(''); setSessionFilter(''); }}>Reset filters</button>
      </div>
      {(stationFilter.trim() || sessionFilter) && stations.size > 0 && !visibleStations.length && <p>No stations match these filters.</p>}

      {/* Gaming Station Grid */}
      <div className="grid grid-cols-1 md:grid-cols-2 lg:grid-cols-3 xl:grid-cols-4 gap-5">
        {visibleStations.map(([id, { device, session }]) => {
          const isOccupied = !!session;
          const isPaused = session?.sessionStatus === 'PAUSED';
          const canResume = activeQuery.isSuccess && canActOnSession(session, 'resume');
          const canPause = activeQuery.isSuccess && canActOnSession(session, 'pause');
          const canExtend = activeQuery.isSuccess && canActOnSession(session, 'extend');
          const deadline = session?.deadline ?? NaN;
          const paused = isPaused && typeof session?.remainingSeconds === 'number' && Number.isFinite(session.remainingSeconds)
            ? session.remainingSeconds * 1000 : undefined;

          return (
            <div 
              key={id}
              className={`rounded-2xl border transition-all duration-300 p-5 flex flex-col justify-between shadow-xl ${
                !device?.isOnline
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
                      <h2 className="font-black text-white text-base leading-tight">{device?.displayName || session?.deviceDisplayName || device?.deviceCode || session?.deviceCode}</h2>
                      <span className="text-xs font-mono text-slate-400">{device?.deviceCode ?? session?.deviceCode}</span>
                    </div>
                  </div>
                  <span className={`inline-flex items-center gap-1.5 px-2.5 py-0.5 rounded-full text-xs font-bold ${
                    device?.isOnline && !device.isMaintenance ? 'bg-emerald-500/10 text-emerald-400 border border-emerald-500/20' : 'bg-slate-800 text-slate-400'
                  }`}>
                    <span className={`w-1.5 h-1.5 rounded-full ${device?.isOnline && !device.isMaintenance ? 'bg-emerald-400 animate-pulse' : 'bg-slate-500'}`} />
                    {device ? device.isMaintenance ? 'MAINTENANCE' : device.isOnline ? 'ONLINE' : 'OFFLINE' : 'PRESENCE UNAVAILABLE'}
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

                    <dl className="space-y-1 text-xs text-slate-300">
                      <div><dt className="inline font-semibold">Session ID: </dt><dd className="inline break-all">{session.id}</dd></div>
                      <div><dt className="inline font-semibold">Started: </dt><dd className="inline">{formatSessionTime(session.startTimeUtc)}</dd></div>
                      <div><dt className="inline font-semibold">Scheduled end: </dt><dd className="inline">{formatSessionTime(session.endTimeUtc)}</dd></div>
                    </dl>
                    {/* Remaining Timer Badge */}
                    <div className="bg-slate-950 border border-slate-800 rounded-xl p-3 text-center">
                      <div className="text-xs uppercase tracking-wider text-slate-400 font-bold mb-1">Time Remaining</div>
                      <div className={`text-3xl font-black font-mono tracking-tight ${
                        isPaused ? 'text-amber-400' : session.remainingSeconds < 300 ? 'text-red-400 animate-pulse' : 'text-emerald-400'
                      }`}>
                        {(isPaused ? paused !== undefined : Number.isFinite(deadline))
                          ? <SessionTimer ends={deadline} paused={paused} /> : 'Time unavailable'}
                      </div>
                      <div className="text-xs text-slate-400 mt-1">
                        Allocated: {session.allocatedDurationMinutes}m | Total: ₹{session.totalAmount}
                      <div>Payment status: {session.paymentStatus.replace(/_/g, ' ')}</div>
                      </div>
                    </div>
                  </div>
                ) : (
                  <div className="py-8 text-center">
                    <CheckCircle2 className="w-10 h-10 text-emerald-500/40 mx-auto mb-2" />
                    <p className="text-sm font-semibold text-slate-400">{!activeQuery.isSuccess ? 'Session status unavailable' : device?.isMaintenance ? 'Station in maintenance' : device?.isOnline ? 'Station available' : 'Station offline'}</p>
                  </div>
                )}
              </div>

              {/* Action Buttons */}
              <div className="pt-3 border-t border-slate-800/80">
                {isOccupied ? (
                  <div className="grid grid-cols-3 gap-2">
                    {isPaused ? (
                      <button 
                        disabled={busy || !canResume}
                        onClick={() => handleTransition(session, 'resume')}
                        className="flex items-center justify-center gap-1.5 py-2 px-2 bg-emerald-600 hover:bg-emerald-500 text-white rounded-xl text-xs font-bold transition shadow"
                        title="Resume Session & Unlock PC"
                      >
                        <PlayCircle className="w-3.5 h-3.5" /> Resume
                      </button>
                    ) : (
                      <button 
                        disabled={busy || !canPause}
                        onClick={() => handleTransition(session, 'pause')}
                        className="flex items-center justify-center gap-1.5 py-2 px-2 bg-amber-600 hover:bg-amber-500 text-white rounded-xl text-xs font-bold transition shadow"
                        title="Pause Session & Lock PC"
                      >
                        <Pause className="w-3.5 h-3.5" /> Pause
                      </button>
                    )}
                    <button 
                      disabled={busy || !canExtend || pendingExtensions.includes(session.id)}
                      onClick={() => { setActionError(''); setExtendSessionTarget(session); setIsExtendModalOpen(true); }}
                      className="flex items-center justify-center gap-1.5 py-2 px-2 bg-indigo-600 hover:bg-indigo-500 text-white rounded-xl text-xs font-bold transition shadow"
                      title="Add Duration"
                    >
                      <PlusCircle className="w-3.5 h-3.5" /> Extend
                    </button>
                    <button 
                      disabled={busy || !activeQuery.isSuccess || !canActOnSession(session, 'end')}
                      onClick={() => handleEndSession(session.id)}
                      className="flex items-center justify-center gap-1.5 py-2 px-2 bg-red-600/80 hover:bg-red-600 text-white rounded-xl text-xs font-bold transition shadow"
                      title="End Session & Release PC"
                    >
                      <XCircle className="w-3.5 h-3.5" /> End
                    </button>
                  </div>
                ) : canStartOrReview && device && (
                  <button
                    disabled={busy || !canStartOn(device)}
                    onClick={() => { setActionError(''); setSelectedDeviceId(device.id); setIsStartModalOpen(true); }}
                    className="w-full py-2.5 px-4 rounded-xl text-xs font-bold flex items-center justify-center gap-2 bg-indigo-600 text-white disabled:bg-slate-800 disabled:text-slate-400"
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
      {isStartModalOpen && canStartOrReview && (
        <ModalFrame titleId="start-session-title" onClose={() => setIsStartModalOpen(false)} className="bg-slate-900 border border-slate-800 rounded-2xl max-w-lg w-full p-6 shadow-2xl">
            <h2 className="text-xl font-bold text-white mb-1 flex items-center gap-2" id="start-session-title">
              <Play className="w-5 h-5 text-indigo-400" /> Start Gaming Session
            </h2>
            <p className="text-sm text-slate-400 mb-5">
              Station: <span className="font-bold text-white">{selectedDevice?.displayName ?? 'Unavailable'}</span> {selectedDevice?.deviceCode}
            </p>

            <form onSubmit={handleStartSession} className="space-y-4">
              {actionError && <p role="alert">{actionError}</p>}
              {(!selectedDevice || !canStartOn(selectedDevice)) && <p role="alert">This station is no longer available to start.</p>}
              {selectedDevice && startCheck.reason && <p role="status">
                {startCheck.reason}{' '}
                <button type="button" disabled={busy || startCheck.refreshing} onClick={() => void startCheck.refresh()}>Refresh station state</button>
              </p>}
              {customer && (
                <div className="flex justify-between gap-3">
                  <span>Customer profile · {customer.name}</span>
                  <button type="button" className="underline" onClick={() => setCustomer(null)}>Use a guest</button>
                </div>
              )}
              {!customer && <div>
                <label className="block text-xs font-bold text-slate-300 mb-1" htmlFor="start-session-title-field-1">Customer Name *</label>
                <input id="start-session-title-field-1" 
                  type="text" 
                  required
                  value={customerName}
                  onChange={e => setCustomerName(e.target.value)}
                  placeholder="e.g. Rahul Sharma"
                  className="w-full bg-slate-950 border border-slate-800 rounded-xl px-3 py-2 text-white text-sm focus:outline-none focus:border-indigo-500"
                />
              </div>}

              {!customer && <div>
                <label className="block text-xs font-bold text-slate-300 mb-1" htmlFor="start-session-title-field-2">Customer Phone (Optional)</label>
                <input id="start-session-title-field-2" 
                  type="text" 
                  value={customerPhone}
                  onChange={e => setCustomerPhone(e.target.value)}
                  placeholder="e.g. +91 9876543210"
                  className="w-full bg-slate-950 border border-slate-800 rounded-xl px-3 py-2 text-white text-sm focus:outline-none focus:border-indigo-500"
                />
              </div>}

              <div className="grid grid-cols-2 gap-3">
                <div>
                  <label className="block text-xs font-bold text-slate-300 mb-1" htmlFor="start-session-title-field-3">Pricing Scheme</label>
                  <select id="start-session-title-field-3" 
                    value={pricingType}
                    onChange={e => setPricingType(e.target.value as 'HOURLY' | 'PACKAGE')}
                    className="w-full bg-slate-950 border border-slate-800 rounded-xl px-3 py-2 text-white text-sm focus:outline-none focus:border-indigo-500"
                  >
                    <option value="HOURLY">Hourly Billing</option>
                    <option value="PACKAGE" disabled={!packages.length}>Prepaid Package</option>
                  </select>
                </div>

                {pricingType === 'PACKAGE' ? (
                  <div>
                    <label className="block text-xs font-bold text-slate-300 mb-1" htmlFor="start-session-title-field-4">Select Package</label>
                    <select id="start-session-title-field-4" 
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
                    <label className="block text-xs font-bold text-slate-300 mb-1" htmlFor="start-session-title-field-5">Duration (Minutes)</label>
                    <input id="start-session-title-field-5" 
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
                  <label className="block text-xs font-bold text-slate-300 mb-1" htmlFor="start-session-title-field-6">Discount (₹)</label>
                  <input id="start-session-title-field-6" 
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
                  disabled={busy}
                  onClick={() => setIsStartModalOpen(false)}
                  className="px-4 py-2 bg-slate-800 hover:bg-slate-700 text-white rounded-xl text-sm font-bold"
                >
                  Cancel
                </button>
                <button 
                  type="submit"
                  disabled={busy || calculatedPrice === null || !selectedDevice || !canStartOn(selectedDevice) || !!startCheck.reason}
                  className="px-5 py-2 bg-indigo-600 hover:bg-indigo-500 text-white rounded-xl text-sm font-bold"
                >
                  Confirm & Start Session
                </button>
              </div>
            </form>
        </ModalFrame>
      )}

      {/* Manual Extend Modal */}
      {isExtendModalOpen && extendSessionTarget && (
        <ModalFrame titleId="extend-session-title" onClose={() => setIsExtendModalOpen(false)} className="bg-slate-900 border border-slate-800 rounded-2xl max-w-sm w-full p-6 shadow-2xl">
            <h2 className="text-xl font-bold text-white mb-2 flex items-center gap-2" id="extend-session-title">
              <PlusCircle className="w-5 h-5 text-indigo-400" /> Extend Session
            </h2>
            <p className="text-sm text-slate-400 mb-4">
              Adding time for <span className="font-bold text-white">{extendSessionTarget.customerName}</span> ({extendSessionTarget.deviceCode})
            </p>

            <form onSubmit={handleManualExtend} className="space-y-4">
              {actionError && <p role="alert">{actionError}</p>}
              <div>
                <label className="block text-xs font-bold text-slate-300 mb-1" htmlFor="extend-session-title-field-1">Additional Minutes</label>
                <select id="extend-session-title-field-1" 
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
                  disabled={busy}
                  onClick={() => setIsExtendModalOpen(false)}
                  className="px-4 py-2 bg-slate-800 hover:bg-slate-700 text-white rounded-xl text-sm font-bold"
                >
                  Cancel
                </button>
                <button 
                  type="submit"
                  disabled={busy || extendQuote === null || !activeQuery.isSuccess ||
                    !canActOnSession(activeSessions.find(session => session.id === extendSessionTarget.id), 'extend', now) ||
                    pendingExtensions.includes(extendSessionTarget.id)}
                  className="px-5 py-2 bg-indigo-600 hover:bg-indigo-500 text-white rounded-xl text-sm font-bold"
                >
                  Confirm & Extend
                </button>
              </div>
            </form>
        </ModalFrame>
      )}
    </div>
  );

  return (
    <div className="space-y-6">
      {/* Header */}
      <div className="flex justify-between items-center bg-slate-900 border border-slate-800 p-6 rounded-2xl shadow-xl">
        <div>
          <h1 className="text-2xl font-black tracking-tight text-white flex items-center gap-3">
            <Clock className="w-7 h-7 text-indigo-400" />
            Session Manager
          </h1>
          <p className="text-sm text-slate-400 mt-1">
            Real-time station monitoring, billing, and timer synchronization.
          </p>
        </div>
        <button
          onClick={() => void cache.invalidateQueries({ queryKey: managerKey })}
          className="flex items-center gap-2 px-4 py-2 bg-slate-800 hover:bg-slate-700 text-slate-200 text-sm font-semibold rounded-xl border border-slate-700 transition-all shadow"
        >
          <RefreshCw className={`w-4 h-4 ${refreshing ? 'animate-spin text-indigo-400' : ''}`} />
          Refresh session data
        </button>
      </div>
      <Tabs items={[
        { label: 'Active sessions', content: activePanel },
        { label: 'History', content: <SessionHistory /> },
      ]} />
    </div>
  );
};
