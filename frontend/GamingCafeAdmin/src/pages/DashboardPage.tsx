import React, { useEffect, useState } from 'react';
import { apiClient } from '../services/api';
import { getSignalRConnection, startSignalR } from '../services/signalr';
import { DashboardSummary } from '../types';
import { Monitor, CheckCircle, Wifi, AlertTriangle, Shield, RefreshCw } from 'lucide-react';

export const DashboardPage: React.FC = () => {
  const [data, setData] = useState<DashboardSummary | null>(null);
  const [isLoading, setIsLoading] = useState(true);

  const [hasError, setHasError] = useState(false);

  const fetchSummary = async () => {
    setIsLoading(true);
    try {
      const res = await apiClient.get<DashboardSummary>('/dashboard');
      setData(res.data);
      setHasError(false);
    } catch {
      setHasError(true);
    } finally {
      setIsLoading(false);
    }
  };

  useEffect(() => {
    fetchSummary();

    // Start SignalR
    startSignalR();
    const hub = getSignalRConnection();

    const refresh = () => { void fetchSummary(); };
    hub.on('DeviceConnected', refresh);
    hub.on('DeviceDisconnected', refresh);
    hub.on('DeviceStatusChanged', refresh);
    hub.on('HeartbeatReceived', refresh);

    const interval = setInterval(fetchSummary, 5000);

    return () => {
      clearInterval(interval);
      hub.off('DeviceConnected', refresh);
      hub.off('DeviceDisconnected', refresh);
      hub.off('DeviceStatusChanged', refresh);
      hub.off('HeartbeatReceived', refresh);
    };
  }, []);

  return (
    <div className="space-y-8">
      {/* Top Banner */}
      <div className="flex items-center justify-between">
        <div>
          <h1 className="text-2xl font-bold text-white tracking-tight">LAN Operations Overview</h1>
          <p className="text-sm text-slate-400 mt-1">
            Real-time status calculated from 5-second agent heartbeats and cryptographic enrollment.
          </p>
        </div>
        <button
          onClick={fetchSummary}
          className="flex items-center gap-2 px-3.5 py-2 rounded-lg bg-slate-900 border border-slate-800 hover:bg-slate-800 text-xs font-semibold text-slate-300 transition-colors"
        >
          <RefreshCw className={`w-3.5 h-3.5 ${isLoading ? 'animate-spin' : ''}`} />
          Refresh Metrics
        </button>
      </div>

      {hasError && (
        <p role="alert" className="text-sm text-rose-400">
          Dashboard metrics could not be refreshed. Use Refresh Metrics to retry.
        </p>
      )}
      {!data && isLoading && <p role="status" className="text-sm text-slate-400">Loading dashboard metrics…</p>}
      {data && <>
      <div className="grid grid-cols-1 md:grid-cols-4 gap-5">
        <div className="bg-slate-900 border border-slate-800 rounded-xl p-5 shadow-sm">
          <div className="flex items-center justify-between text-slate-400 mb-3">
            <span className="text-xs font-semibold uppercase tracking-wider">Total Gaming PCs</span>
            <Monitor className="w-5 h-5 text-sky-400" />
          </div>
          <div className="text-3xl font-extrabold text-white">{data?.totalDevices ?? 0}</div>
          <div className="text-xs text-slate-500 mt-2">Enrolled in system</div>
        </div>

        <div className="bg-slate-900 border border-slate-800 rounded-xl p-5 shadow-sm">
          <div className="flex items-center justify-between text-slate-400 mb-3">
            <span className="text-xs font-semibold uppercase tracking-wider">Online PCs</span>
            <Wifi className="w-5 h-5 text-emerald-400" />
          </div>
          <div className="text-3xl font-extrabold text-emerald-400">{data?.onlineDevices ?? 0}</div>
          <div className="text-xs text-emerald-500/80 mt-2">Active heartbeats received</div>
        </div>

        <div className="bg-slate-900 border border-slate-800 rounded-xl p-5 shadow-sm">
          <div className="flex items-center justify-between text-slate-400 mb-3">
            <span className="text-xs font-semibold uppercase tracking-wider">Offline</span>
            <AlertTriangle className="w-5 h-5 text-slate-500" />
          </div>
          <div className="text-3xl font-extrabold text-slate-300">{data?.offlineDevices ?? 0}</div>
          <div className="text-xs text-slate-500 mt-2">Powered down or unreachable</div>
        </div>

        <div className="bg-slate-900 border border-slate-800 rounded-xl p-5 shadow-sm">
          <div className="flex items-center justify-between text-slate-400 mb-3">
            <span className="text-xs font-semibold uppercase tracking-wider">Pending Approvals</span>
            <CheckCircle className="w-5 h-5 text-amber-400" />
          </div>
          <div className="text-3xl font-extrabold text-amber-400">{data?.pendingApprovals ?? 0}</div>
          <div className="text-xs text-amber-500/80 mt-2">Requires admin verification</div>
        </div>
      </div>

      <div className="bg-slate-900 border border-slate-800 rounded-xl p-5">
        <span className="text-xs font-semibold uppercase tracking-wider text-slate-400">Active gaming sessions</span>
        <div className="text-3xl font-extrabold text-white">{data.activeSessions}</div>
      </div>

      {/* Live Station Matrix */}
      <div className="bg-slate-900 border border-slate-800 rounded-xl p-6">
        <div className="flex items-center justify-between mb-6">
          <h2 className="text-base font-bold text-white">Live Station Status Grid</h2>
          <span className="text-xs text-slate-400">Target Interval: 5s</span>
        </div>

        {data?.devices && data.devices.length > 0 ? (
          <div className="grid grid-cols-1 md:grid-cols-3 lg:grid-cols-4 gap-4">
            {data.devices.map((device) => (
              <div
                key={device.id}
                className={`p-4 rounded-xl border transition-all ${
                  device.isOnline
                    ? 'bg-slate-950 border-emerald-500/40 shadow-lg shadow-emerald-950/20'
                    : 'bg-slate-950 border-slate-800 opacity-75'
                }`}
              >
                <div className="flex items-center justify-between mb-3">
                  <span className="font-bold text-white text-sm">{device.deviceCode}</span>
                  <span
                    className={`inline-flex items-center px-2 py-0.5 rounded-full text-xs font-bold ${
                      device.isInMaintenance
                        ? 'bg-amber-500/10 text-amber-300 border border-amber-500/30'
                        : device.isOnline
                        ? 'bg-emerald-500/10 text-emerald-400 border border-emerald-500/20'
                        : 'bg-slate-800 text-slate-400 border border-slate-700'
                    }`}
                  >
                    {device.isInMaintenance ? 'MAINTENANCE' : device.isOnline ? 'ONLINE' : 'OFFLINE'}
                  </span>
                </div>
                <div className="text-xs text-slate-400 font-medium mb-1 truncate">{device.displayName}</div>
                <div className="text-xs font-mono text-slate-500 mb-3">{device.lastIpAddress || 'No IP recorded'}</div>
                <div className="text-[11px] text-slate-500 flex justify-between pt-2 border-t border-slate-800">
                  <span>{device.agentVersion ? 'Agent ' + device.agentVersion : 'Version unknown'}</span>
                  <span>{device.reportedPowerState || 'UNKNOWN'}</span>
                </div>
              </div>
            ))}
          </div>
        ) : (
          <div className="py-12 text-center text-sm text-slate-500">
            No gaming PCs registered yet. Download and run GamingCafeAgentSetup-x64.exe on a gaming station.
          </div>
        )}
      </div>

      {/* Recent Security Events */}
      <div className="bg-slate-900 border border-slate-800 rounded-xl p-6">
        <div className="flex items-center gap-2 mb-4">
          <Shield className="w-4 h-4 text-emerald-400" />
          <h2 className="text-base font-bold text-white">Recent Security &amp; Authentication Events</h2>
        </div>
        <div className="overflow-x-auto">
          <table className="w-full text-left text-xs">
            <thead className="text-slate-400 border-b border-slate-800 font-semibold uppercase">
              <tr>
                <th className="pb-3">Event Type</th>
                <th className="pb-3">Outcome</th>
                <th className="pb-3">Details</th>
                <th className="pb-3 text-right">Timestamp</th>
              </tr>
            </thead>
            <tbody className="divide-y divide-slate-800/60 font-mono text-slate-300">
              {data?.recentSecurityEvents && data.recentSecurityEvents.length > 0 ? (
                data.recentSecurityEvents.map((evt) => (
                  <tr key={evt.id} className="hover:bg-slate-800/30">
                    <td className="py-3 font-semibold text-white">{evt.eventType}</td>
                    <td className="py-3">
                      <span
                        className={`px-2 py-0.5 rounded text-[11px] font-bold ${
                          evt.outcome === 'SUCCESS'
                            ? 'bg-emerald-500/10 text-emerald-400'
                            : 'bg-rose-500/10 text-rose-400'
                        }`}
                      >
                        {evt.outcome}
                      </span>
                    </td>
                    <td className="py-3 text-slate-400 max-w-md truncate">{evt.details}</td>
                    <td className="py-3 text-right text-slate-500">
                      {new Date(evt.occurredAt).toLocaleTimeString()}
                    </td>
                  </tr>
                ))
              ) : (
                <tr>
                  <td colSpan={4} className="py-6 text-center text-slate-500">
                    No security events recorded.
                  </td>
                </tr>
              )}
            </tbody>
          </table>
        </div>
      </div>
      </>}
    </div>
  );
};
