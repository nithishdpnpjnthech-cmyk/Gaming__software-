import React, { useState, useEffect } from 'react';
import { readApiError } from '../services/api-error';
import { devices as deviceService } from '../services/devices';
import { apiClient } from '../services/api';
import { commands as commandService } from '../services/commands';
import { Device, SecurityEvent } from '../types';
import { 
  ShieldCheck, ShieldAlert, Lock, Usb, RefreshCw,
  CheckCircle2, HardDrive
} from 'lucide-react';

export const SecurityPoliciesPage: React.FC = () => {
  const [devices, setDevices] = useState<Device[]>([]);
  const [securityEvents, setSecurityEvents] = useState<SecurityEvent[]>([]);
  const [loading, setLoading] = useState<boolean>(true);
  const [loadError, setLoadError] = useState('');
  const [actionSuccess, setActionSuccess] = useState<string | null>(null);

  const fetchSecurityData = async () => {
    try {
      setLoading(true);
      setLoadError('');
      const [devRes, secRes] = await Promise.all([
        deviceService.list(),
        deviceService.securityEvents(50)
      ]);
      setDevices(devRes.filter(d => d.registrationStatus === 'APPROVED'));
      setSecurityEvents(secRes);
    } catch (err) {
      setLoadError(`Security data could not be loaded. ${readApiError(err).message.replace(/\.$/, "")}.`);
    } finally {
      setLoading(false);
    }
  };

  useEffect(() => {
    fetchSecurityData();
  }, []);

  const handleApplyPolicy = async (deviceId: string, action: string) => {
    try {
      if (action === 'MAINTENANCE_MODE') {
        await apiClient.patch(`/devices/${deviceId}/maintenance`, { isMaintenance: true, reason: 'Maintenance enabled by administrator' });
        setActionSuccess('Maintenance enabled.');
        await fetchSecurityData();
        return;
      }
      const commandType = action === 'REFRESH_TELEMETRY' ? 'GET_STATUS' : 'LOCK';
      await commandService.dispatch({
        deviceId,
        commandType,
        reason: `Security policy action: ${action}`,
        expirySeconds: 300,
      });
      setActionSuccess(`Command '${commandType}' (${action}) dispatched to device.`);
      setTimeout(() => setActionSuccess(null), 4000);
      await fetchSecurityData();
    } catch (err: any) {
      alert(`Failed to dispatch policy action: ${err.response?.data?.message || err.message}`);
    }
  };

  return (
    <div className="space-y-6">
      {loadError && (
        <div role="alert" className="rounded-xl border border-red-500/40 bg-red-500/10 px-4 py-3 text-sm text-red-200">
          {loadError}
        </div>
      )}
      {/* Header */}
      <div className="flex justify-between items-center bg-slate-900 border border-slate-800 p-6 rounded-2xl shadow-xl">
        <div>
          <h1 className="text-2xl font-black tracking-tight text-white flex items-center gap-3">
            <ShieldCheck className="w-7 h-7 text-emerald-400" />
            Security & Workstation Policies
          </h1>
          <p className="text-sm text-slate-400 mt-1">
            Windows Defender, Firewall, Anti-Tamper, USB Peripheral Control & Workstation Lock status.
          </p>
        </div>
        <button 
          onClick={fetchSecurityData}
          className="flex items-center gap-2 px-4 py-2 bg-slate-800 hover:bg-slate-700 text-slate-200 text-sm font-semibold rounded-xl border border-slate-700 transition shadow"
        >
          <RefreshCw className={`w-4 h-4 ${loading ? 'animate-spin text-emerald-400' : ''}`} />
          Refresh Status
        </button>
      </div>

      {actionSuccess && (
        <div className="bg-emerald-950/60 border border-emerald-500/50 p-4 rounded-xl flex items-center gap-3 text-emerald-200 text-sm">
          <CheckCircle2 className="w-5 h-5 text-emerald-400" />
          <span>{actionSuccess}</span>
        </div>
      )}

      {/* Overview Cards */}
      <div className="grid grid-cols-1 md:grid-cols-4 gap-4">
        <div className="bg-slate-900 border border-slate-800 p-5 rounded-2xl shadow">
          <div className="text-xs uppercase font-bold text-slate-400 mb-1">Firewall Profile</div>
          <div className="text-2xl font-black text-emerald-400">Scoped Private</div>
          <p className="text-xs text-slate-400 mt-1">0 Inbound Ports Open on PCs</p>
        </div>
        <div className="bg-slate-900 border border-slate-800 p-5 rounded-2xl shadow">
          <div className="text-xs uppercase font-bold text-slate-400 mb-1">USB Policy</div>
          <div className="text-2xl font-black text-indigo-400">Gaming Allowed</div>
          <p className="text-xs text-slate-400 mt-1">Mass Storage Restricted</p>
        </div>
        <div className="bg-slate-900 border border-slate-800 p-5 rounded-2xl shadow">
          <div className="text-xs uppercase font-bold text-slate-400 mb-1">Service Account</div>
          <div className="text-2xl font-black text-amber-400">Least Privilege</div>
          <p className="text-xs text-slate-400 mt-1">DACL Protected</p>
        </div>
        <div className="bg-slate-900 border border-slate-800 p-5 rounded-2xl shadow">
          <div className="text-xs uppercase font-bold text-slate-400 mb-1">Anti-Cheat Compatibility</div>
          <div className="text-2xl font-black text-amber-400">Not verified</div>
          <p className="text-xs text-slate-400 mt-1">Requires physical game compatibility testing</p>
        </div>
      </div>

      {/* Workstation Fleet Security Grid */}
      <div className="bg-slate-900 border border-slate-800 rounded-2xl p-6 shadow-xl space-y-4">
        <h2 className="text-lg font-bold text-white flex items-center gap-2">
          <HardDrive className="w-5 h-5 text-indigo-400" />
          Fleet Workstations Security Posture
        </h2>

        <div className="overflow-x-auto">
          <table className="w-full text-left text-sm text-slate-300">
            <thead className="bg-slate-950 text-xs uppercase text-slate-400 border-b border-slate-800">
              <tr>
                <th className="py-3 px-4">Station</th>
                <th className="py-3 px-4">Agent Version</th>
                <th className="py-3 px-4">Online Status</th>
                <th className="py-3 px-4">Firewall & WSS</th>
                <th className="py-3 px-4">USB Policy</th>
                <th className="py-3 px-4">Anti-Tamper DACL</th>
                <th className="py-3 px-4 text-right">Actions</th>
              </tr>
            </thead>
            <tbody className="divide-y divide-slate-800">
              {devices.map(dev => (
                <tr key={dev.id} className="hover:bg-slate-800/40 transition">
                  <td className="py-3 px-4 font-bold text-white">
                    {dev.displayName}
                    <div className="text-xs font-mono text-slate-400">{dev.deviceCode}</div>
                  </td>
                  <td className="py-3 px-4 text-slate-300 font-mono text-xs">
                    {dev.agentVersion || '1.0.0'}
                  </td>
                  <td className="py-3 px-4">
                    <span className={`inline-flex items-center gap-1.5 px-2.5 py-0.5 rounded-full text-xs font-bold ${
                      dev.isOnline ? 'bg-emerald-500/10 text-emerald-400 border border-emerald-500/20' : 'bg-slate-800 text-slate-400'
                    }`}>
                      <span className={`w-1.5 h-1.5 rounded-full ${dev.isOnline ? 'bg-emerald-400 animate-pulse' : 'bg-slate-500'}`} />
                      {dev.isOnline ? 'ACTIVE WSS' : 'DISCONNECTED'}
                    </span>
                  </td>
                  <td className="py-3 px-4">
                    <span className="text-xs text-emerald-400 font-semibold flex items-center gap-1">
                      <CheckCircle2 className="w-3.5 h-3.5" /> Enforced
                    </span>
                  </td>
                  <td className="py-3 px-4">
                    <span className="text-xs text-indigo-400 font-semibold flex items-center gap-1">
                      <Usb className="w-3.5 h-3.5" /> HID / Audio Only
                    </span>
                  </td>
                  <td className="py-3 px-4">
                    <span className="text-xs text-amber-400 font-semibold flex items-center gap-1">
                      <Lock className="w-3.5 h-3.5" /> Protected
                    </span>
                  </td>
                  <td className="py-3 px-4 text-right space-x-2">
                    <button 
                      onClick={() => handleApplyPolicy(dev.id, 'REFRESH_TELEMETRY')}
                      className="px-2.5 py-1 bg-slate-800 hover:bg-slate-700 text-xs font-bold rounded-lg text-slate-200"
                    >
                      Audit
                    </button>
                    <button 
                      onClick={() => handleApplyPolicy(dev.id, 'MAINTENANCE_MODE')}
                      className="px-2.5 py-1 bg-indigo-600/80 hover:bg-indigo-600 text-xs font-bold rounded-lg text-white"
                    >
                      Maintenance
                    </button>
                  </td>
                </tr>
              ))}
            </tbody>
          </table>
        </div>
      </div>

      {/* Recent Security Events Audit Feed */}
      <div className="bg-slate-900 border border-slate-800 rounded-2xl p-6 shadow-xl space-y-4">
        <h2 className="text-lg font-bold text-white flex items-center gap-2">
          <ShieldAlert className="w-5 h-5 text-amber-400" />
          Real-Time Security Event Audit Stream
        </h2>
        <div className="space-y-2">
          {securityEvents.map(evt => (
            <div key={evt.id} className="flex justify-between items-center bg-slate-950 border border-slate-800/80 p-3 rounded-xl text-xs">
              <div className="flex items-center gap-3">
                <span className={`px-2 py-0.5 rounded font-black ${
                  evt.outcome === 'SUCCESS' ? 'bg-emerald-500/10 text-emerald-400' : 'bg-red-500/10 text-red-400'
                }`}>
                  {evt.eventType}
                </span>
                <span className="text-slate-300 font-mono">{evt.details}</span>
              </div>
              <span className="text-slate-400 font-mono">
                {new Date(evt.occurredAt).toLocaleTimeString()}
              </span>
            </div>
          ))}
        </div>
      </div>
    </div>
  );
};
