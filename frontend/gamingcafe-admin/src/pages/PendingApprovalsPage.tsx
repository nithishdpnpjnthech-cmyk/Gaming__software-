import React, { useEffect, useState } from 'react';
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
  const [devices, setDevices] = useState<PendingDevice[]>([]);
  const [isLoading, setIsLoading] = useState(true);
  const [message, setMessage] = useState('');

  const fetchPending = async () => {
    setIsLoading(true);
    try {
      const res = await apiClient.get<PendingDevice[]>('/devices/approvals/pending');
      setDevices(res.data);
    } catch (err) {
      console.error(err);
    } finally {
      setIsLoading(false);
    }
  };

  useEffect(() => {
    fetchPending();
    const interval = setInterval(fetchPending, 5000);
    return () => clearInterval(interval);
  }, []);

  const handleApprove = async (id: string) => {
    try {
      await apiClient.post(`/devices/approvals/${id}/approve`);
      setMessage('Device approved successfully! Cryptographic credentials activated.');
      fetchPending();
    } catch (err: any) {
      setMessage(`Approval failed: ${err.response?.data?.message || err.message}`);
    }
  };

  const handleReject = async (id: string) => {
    if (!window.confirm('Are you sure you want to REJECT this device enrollment?')) return;
    try {
      await apiClient.post(`/devices/approvals/${id}/reject`);
      setMessage('Device rejected.');
      fetchPending();
    } catch (err: any) {
      setMessage(`Rejection failed: ${err.response?.data?.message || err.message}`);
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
          onClick={fetchPending}
          className="flex items-center gap-2 px-3.5 py-2 rounded-lg bg-slate-900 border border-slate-800 hover:bg-slate-800 text-xs font-semibold text-slate-300"
        >
          <RefreshCw className={`w-3.5 h-3.5 ${isLoading ? 'animate-spin' : ''}`} />
          Refresh
        </button>
      </div>

      {message && (
        <div className="p-3.5 rounded-lg bg-emerald-500/10 border border-emerald-500/30 text-emerald-400 text-xs">
          {message}
        </div>
      )}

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
                    {device.networkInterfaces?.[0]?.macAddress || '—'}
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

              <div className="flex gap-3 pt-2">
                <button
                  onClick={() => handleApprove(device.id)}
                  className="flex-1 py-2.5 rounded-lg bg-emerald-600 hover:bg-emerald-500 text-white font-semibold text-xs transition-colors flex items-center justify-center gap-2 shadow-lg shadow-emerald-950/40"
                >
                  <ShieldCheck className="w-4 h-4" />
                  Approve PC
                </button>
                <button
                  onClick={() => handleReject(device.id)}
                  className="px-4 py-2.5 rounded-lg bg-slate-800 hover:bg-rose-950/60 text-slate-300 hover:text-rose-400 font-semibold text-xs transition-colors flex items-center justify-center gap-2 border border-slate-700"
                >
                  <XCircle className="w-4 h-4" />
                  Reject
                </button>
              </div>
            </div>
          ))}
        </div>
      ) : (
        <div className="bg-slate-900 border border-slate-800 rounded-xl p-12 text-center">
          <CheckCircle className="w-12 h-12 text-emerald-500/40 mx-auto mb-3" />
          <h3 className="text-base font-bold text-white mb-1">All Devices Approved</h3>
          <p className="text-xs text-slate-400">
            There are currently no devices waiting in the approval queue.
          </p>
        </div>
      )}
    </div>
  );
};
