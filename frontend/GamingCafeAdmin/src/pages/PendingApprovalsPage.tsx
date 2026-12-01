import React, { useCallback, useEffect, useRef, useState } from 'react';
import { isAxiosError } from 'axios';
import { useAuth } from '../contexts/AuthContext';
import { apiClient } from '../services/api';
import { CheckCircle, XCircle, ShieldCheck, AlertCircle, RefreshCw } from 'lucide-react';

interface PendingDevice {
  id: string;
  deviceCode: string;
  displayName: string;
  hostname?: string;
  hardwareFingerprintHash?: string;
  agentVersion?: string;
  createdAt: string;
  thumbprint?: string;
  networkInterfaces?: Array<{
    interfaceName?: string;
    macAddress: string;
    ipAddress?: string;
    isPrimary: boolean;
  }>;
}

export const PendingApprovalsPage: React.FC = () => {
  const { user } = useAuth();
  const canReview = user?.roles?.some(role => role === 'SUPER_ADMIN' || role === 'ADMIN');
  const [devices, setDevices] = useState<PendingDevice[]>([]);
  const [isLoading, setIsLoading] = useState(true);
  const [loadError, setLoadError] = useState('');
  const [notice, setNotice] = useState<{ text: string; error?: boolean }>();
  const [activeAction, setActiveAction] = useState<{ id: string; decision: 'approve' | 'reject' }>();
  const request = useRef<AbortController>();
  const actionInProgress = useRef(false);

  const fetchPending = useCallback(async (showLoading = false) => {
    if (request.current || actionInProgress.current) return;
    const controller = new AbortController();
    request.current = controller;
    if (showLoading) setIsLoading(true);
    try {
      const res = await apiClient.get<PendingDevice[]>('/devices/approvals/pending', {
        signal: controller.signal,
        timeout: 10000,
      });
      if (controller.signal.aborted) return;
      setDevices(res.data);
      setLoadError('');
    } catch (err) {
      if (!controller.signal.aborted) {
        setLoadError(isAxiosError(err) && err.response?.status === 403
          ? 'You do not have permission to view pending devices.'
          : 'Could not load pending devices. Refresh to try again.');
      }
    } finally {
      if (request.current === controller) {
        request.current = undefined;
        setIsLoading(false);
      }
    }
  }, []);

  useEffect(() => {
    void fetchPending(true);
    const interval = setInterval(() => void fetchPending(), 5000);
    return () => {
      clearInterval(interval);
      request.current?.abort();
      request.current = undefined;
    };
  }, [fetchPending]);

  const handleDecision = async (device: PendingDevice, decision: 'approve' | 'reject') => {
    if (!canReview || isLoading || loadError || actionInProgress.current) return;
    const label = decision === 'approve' ? 'Approve' : 'Reject';
    if (!window.confirm(`${label} ${device.displayName} (${device.deviceCode})?`)) return;
    actionInProgress.current = true;
    setActiveAction({ id: device.id, decision });
    setNotice(undefined);
    request.current?.abort();
    request.current = undefined;
    try {
      await apiClient.post(`/devices/approvals/${device.id}/${decision}`, undefined, { timeout: 10000 });
      setDevices(current => current.filter(item => item.id !== device.id));
      setNotice({ text: `${device.displayName} was ${decision === 'approve' ? 'approved' : 'rejected'}.` });
    } catch (err) {
      const status = isAxiosError(err) ? err.response?.status : undefined;
      const text = status === 403
        ? 'You do not have permission to review devices.'
        : status === 404
          ? 'The server could not find this device for review. The queue is being refreshed.'
          : `Could not confirm the result for ${device.displayName}. Check the refreshed queue before retrying.`;
      setNotice({ text, error: true });
    } finally {
      actionInProgress.current = false;
      await fetchPending(true);
      setActiveAction(undefined);
    }
  };

  return (
    <div className="space-y-6">
      <div className="flex items-center justify-between">
        <div>
          <h1 className="text-2xl font-bold text-white tracking-tight">Pending Device Approvals</h1>
          <p className="text-sm text-slate-400 mt-1">
            Review newly installed Client Agents awaiting authorization to access the LAN network.
          </p>
        </div>
        <button
          onClick={() => void fetchPending(true)}
          disabled={isLoading || !!activeAction}
          className="flex items-center gap-2 px-3.5 py-2 rounded-lg bg-slate-900 border border-slate-800 hover:bg-slate-800 text-xs font-semibold text-slate-300"
        >
          <RefreshCw className={`w-3.5 h-3.5 ${isLoading ? 'animate-spin' : ''}`} />
          Refresh
        </button>
      </div>

      {notice && <div role={notice.error ? 'alert' : 'status'} className={`rounded-lg border p-3.5 text-xs ${notice.error ? 'border-rose-500/30 bg-rose-500/10 text-rose-300' : 'border-emerald-500/30 bg-emerald-500/10 text-emerald-400'}`}>{notice.text}</div>}
      {loadError && <div role="alert" className="rounded-lg border border-rose-500/30 bg-rose-500/10 p-3.5 text-sm text-rose-300">{loadError}</div>}

      {devices.length > 0 ? (
        <div className="grid grid-cols-1 md:grid-cols-2 gap-5">
          {devices.map((device) => (
            <div
              key={device.id}
              className="bg-slate-900 border border-slate-800 rounded-xl p-6 space-y-4 shadow-sm"
            >
              <div className="flex items-center justify-between">
                <div className="flex items-center gap-3">
                  <div className="w-10 h-10 rounded-xl bg-amber-500/10 border border-amber-500/30 flex items-center justify-center text-amber-400 font-bold text-sm">
                    PC
                  </div>
                  <div>
                    <h3 className="font-bold text-base text-white">{device.displayName}</h3>
                    <div className="font-mono text-xs text-amber-400 font-semibold">{device.deviceCode}</div>
                  </div>
                </div>
                <span className="px-2.5 py-1 rounded-full text-[11px] font-bold bg-amber-500/10 text-amber-400 border border-amber-500/20">
                  PENDING REVIEW
                </span>
              </div>

              <div className="space-y-2 text-xs bg-slate-950 p-4 rounded-lg border border-slate-800/80">
                <div className="flex justify-between">
                  <span className="text-slate-500">Hostname:</span>
                  <span className="text-slate-200 font-medium">{device.hostname || '—'}</span>
                </div>
                <div className="flex justify-between">
                  <span className="text-slate-500">MAC Address:</span>
                  <span className="text-slate-200 font-mono">
                    {device.networkInterfaces?.find(nic => nic.isPrimary)?.macAddress || device.networkInterfaces?.[0]?.macAddress || '—'}
                  </span>
                </div>
                <div className="flex justify-between">
                  <span className="text-slate-500">X.509 Certificate Thumbprint:</span>
                  <span className="text-purple-400 font-mono truncate max-w-[200px]" title={device.thumbprint}>
                    {device.thumbprint || '—'}
                  </span>
                </div>
                <div className="flex justify-between">
                  <span className="text-slate-500">Agent Version:</span>
                  <span className="text-emerald-400 font-mono">v{device.agentVersion || '1.0.0'}</span>
                </div>
                <div className="flex justify-between">
                  <span className="text-slate-500">Enrolled At:</span>
                  <span className="text-slate-400">{new Date(device.createdAt).toLocaleString()}</span>
                </div>
              </div>

              {canReview && <div className="flex gap-3 pt-2">
                <button
                  onClick={() => void handleDecision(device, 'approve')}
                  disabled={isLoading || !!activeAction || !!loadError}
                  className="flex-1 py-2.5 rounded-lg bg-emerald-600 hover:bg-emerald-500 text-white font-semibold text-xs transition-colors flex items-center justify-center gap-2 shadow-lg shadow-emerald-950/40"
                >
                  <ShieldCheck className="w-4 h-4" />
                  {activeAction?.id === device.id && activeAction.decision === 'approve' ? 'Approving…' : 'Approve PC'}
                </button>
                <button
                  onClick={() => void handleDecision(device, 'reject')}
                  disabled={isLoading || !!activeAction || !!loadError}
                  className="px-4 py-2.5 rounded-lg bg-slate-800 hover:bg-rose-950/60 text-slate-300 hover:text-rose-400 font-semibold text-xs transition-colors flex items-center justify-center gap-2 border border-slate-700"
                >
                  <XCircle className="w-4 h-4" />
                  {activeAction?.id === device.id && activeAction.decision === 'reject' ? 'Rejecting…' : 'Reject'}
                </button>
              </div>}
            </div>
          ))}
        </div>
      ) : isLoading ? (
        <p role="status" className="text-sm text-slate-400">Loading pending devices…</p>
      ) : !loadError && (
        <div className="bg-slate-900 border border-slate-800 rounded-xl p-12 text-center">
          <CheckCircle className="w-12 h-12 text-emerald-500/40 mx-auto mb-3" />
          <h3 className="text-base font-bold text-white mb-1">No Pending Devices</h3>
          <p className="text-xs text-slate-400">
            There are currently no devices waiting in the approval queue.
          </p>
        </div>
      )}
    </div>
  );
};
