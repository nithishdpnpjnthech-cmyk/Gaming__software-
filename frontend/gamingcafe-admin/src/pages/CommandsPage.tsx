import React, { useEffect, useState } from 'react';
import { apiClient } from '../services/api';
import { Device, DeviceCommand } from '../types';
import { Terminal, Send, RefreshCw, CheckCircle, Clock, AlertTriangle } from 'lucide-react';

export const CommandsPage: React.FC = () => {
  const [devices, setDevices] = useState<Device[]>([]);
  const [selectedDeviceId, setSelectedDeviceId] = useState<string>('');
  const [commandType, setCommandType] = useState<string>('GET_STATUS');
  const [reason, setReason] = useState<string>('Routine health verification');
  const [commands, setCommands] = useState<DeviceCommand[]>([]);
  const [isSubmitting, setIsSubmitting] = useState(false);
  const [statusMessage, setStatusMessage] = useState('');

  const allowedCommands = [
    { type: 'GET_STATUS', label: 'Refresh Status & Telemetry', desc: 'Queries live CPU, RAM, GPU, and process metrics' },
    { type: 'LOCK', label: 'Lock Workstation', desc: 'Immediately locks the Windows desktop kiosk' },
    { type: 'RESTART', label: 'Restart Station', desc: 'Performs graceful OS reboot with 5-second notice' },
    { type: 'SHUTDOWN', label: 'Shutdown Station', desc: 'Performs graceful OS shutdown with 5-second notice' },
    { type: 'SLEEP', label: 'Sleep Mode', desc: 'Puts station into low-power sleep state' },
    { type: 'HIBERNATE', label: 'Hibernate Mode', desc: 'Puts station into hibernate state' },
    { type: 'WAKE', label: 'Wake-on-LAN', desc: 'Sends magic packet to configured MAC address' },
  ];

  const fetchDevices = async () => {
    try {
      const res = await apiClient.get<Device[]>('/devices?status=APPROVED');
      setDevices(res.data);
      if (res.data.length > 0 && !selectedDeviceId) {
        setSelectedDeviceId(res.data[0].id);
      }
    } catch (err) {
      console.error(err);
    }
  };

  const fetchHistory = async () => {
    if (!selectedDeviceId) return;
    try {
      const res = await apiClient.get<DeviceCommand[]>(`/devices/commands/${selectedDeviceId}`);
      setCommands(res.data);
    } catch (err) {
      console.error(err);
    }
  };

  useEffect(() => {
    fetchDevices();
  }, []);

  useEffect(() => {
    if (selectedDeviceId) {
      fetchHistory();
      const interval = setInterval(fetchHistory, 4000);
      return () => clearInterval(interval);
    }
  }, [selectedDeviceId]);

  const handleDispatch = async (e: React.FormEvent) => {
    e.preventDefault();
    if (!selectedDeviceId) return;

    setIsSubmitting(true);
    setStatusMessage('');

    try {
      await apiClient.post('/devices/commands/dispatch', {
        deviceId: selectedDeviceId,
        commandType,
        reason,
        expirySeconds: 300,
      });
      setStatusMessage(`Command ${commandType} dispatched successfully!`);
      fetchHistory();
    } catch (err: any) {
      setStatusMessage(`Dispatch failed: ${err.response?.data?.message || err.message}`);
    } finally {
      setIsSubmitting(false);
    }
  };

  return (
    <div className="space-y-6">
      <div>
        <h1 className="text-2xl font-bold text-white tracking-tight">Remote Device Commands</h1>
        <p className="text-sm text-slate-400 mt-1">
          Issue authorized, audited operational commands to client gaming stations over SignalR.
        </p>
      </div>

      <div className="grid grid-cols-1 lg:grid-cols-3 gap-6">
        {/* Command Form */}
        <div className="bg-slate-900 border border-slate-800 rounded-xl p-6 space-y-5">
          <div className="flex items-center gap-2 text-white font-bold text-base pb-3 border-b border-slate-800">
            <Terminal className="w-5 h-5 text-emerald-400" />
            <span>Dispatch Command</span>
          </div>

          {statusMessage && (
            <div className="p-3 rounded-lg bg-emerald-500/10 border border-emerald-500/30 text-emerald-400 text-xs">
              {statusMessage}
            </div>
          )}

          <form onSubmit={handleDispatch} className="space-y-4 text-xs">
            <div>
              <label className="block text-slate-400 font-semibold uppercase mb-1.5">Target Gaming Station</label>
              <select
                value={selectedDeviceId}
                onChange={(e) => setSelectedDeviceId(e.target.value)}
                className="w-full px-3 py-2.5 bg-slate-950 border border-slate-700 rounded-lg text-white focus:outline-none focus:border-emerald-500"
              >
                {devices.map((d) => (
                  <option key={d.id} value={d.id}>
                    {d.deviceCode} - {d.displayName}
                  </option>
                ))}
              </select>
            </div>

            <div>
              <label className="block text-slate-400 font-semibold uppercase mb-1.5">Permitted Command Type</label>
              <div className="space-y-2">
                {allowedCommands.map((cmd) => (
                  <label
                    key={cmd.type}
                    className={`flex items-start gap-3 p-3 rounded-lg border cursor-pointer transition-colors ${
                      commandType === cmd.type
                        ? 'bg-emerald-950/20 border-emerald-500/50 text-white'
                        : 'bg-slate-950/60 border-slate-800 text-slate-400 hover:border-slate-700'
                    }`}
                  >
                    <input
                      type="radio"
                      name="commandType"
                      value={cmd.type}
                      checked={commandType === cmd.type}
                      onChange={(e) => setCommandType(e.target.value)}
                      className="mt-0.5 accent-emerald-500"
                    />
                    <div>
                      <div className="font-semibold text-white">{cmd.label}</div>
                      <div className="text-[11px] text-slate-500">{cmd.desc}</div>
                    </div>
                  </label>
                ))}
              </div>
            </div>

            <div>
              <label className="block text-slate-400 font-semibold uppercase mb-1.5">Audit Reason / Justification</label>
              <input
                type="text"
                value={reason}
                onChange={(e) => setReason(e.target.value)}
                placeholder="Reason for audit log..."
                className="w-full px-3 py-2.5 bg-slate-950 border border-slate-700 rounded-lg text-white focus:outline-none focus:border-emerald-500"
              />
            </div>

            <button
              type="submit"
              disabled={isSubmitting || !selectedDeviceId}
              className="w-full py-3 rounded-lg bg-emerald-600 hover:bg-emerald-500 text-white font-semibold flex items-center justify-center gap-2 shadow-lg shadow-emerald-950/40 disabled:opacity-50"
            >
              <Send className="w-4 h-4" />
              {isSubmitting ? 'Dispatching...' : 'Dispatch Remote Command'}
            </button>
          </form>
        </div>

        {/* Command History Table */}
        <div className="lg:col-span-2 bg-slate-900 border border-slate-800 rounded-xl p-6 flex flex-col justify-between">
          <div>
            <div className="flex items-center justify-between pb-4 border-b border-slate-800 mb-4">
              <h2 className="text-base font-bold text-white">Command Execution History &amp; Acknowledgment</h2>
              <span className="text-xs text-slate-400">Target Station Log</span>
            </div>

            <div className="overflow-x-auto">
              <table className="w-full text-left text-xs">
                <thead className="bg-slate-950/50 text-slate-400 border-b border-slate-800 uppercase font-semibold">
                  <tr>
                    <th className="px-4 py-3">Command</th>
                    <th className="px-4 py-3">Status</th>
                    <th className="px-4 py-3">Requested By</th>
                    <th className="px-4 py-3">Requested At</th>
                    <th className="px-4 py-3">Execution Result</th>
                  </tr>
                </thead>
                <tbody className="divide-y divide-slate-800/60 font-mono text-slate-300">
                  {commands.length > 0 ? (
                    commands.map((cmd) => (
                      <tr key={cmd.id} className="hover:bg-slate-800/20">
                        <td className="px-4 py-3.5 font-bold text-white">{cmd.commandType}</td>
                        <td className="px-4 py-3.5">
                          <span
                            className={`inline-flex items-center gap-1 px-2 py-0.5 rounded text-[11px] font-bold ${
                              cmd.commandStatus === 'SUCCEEDED'
                                ? 'bg-emerald-500/10 text-emerald-400'
                                : cmd.commandStatus === 'DISPATCHED' || cmd.commandStatus === 'PENDING'
                                ? 'bg-amber-500/10 text-amber-400'
                                : 'bg-rose-500/10 text-rose-400'
                            }`}
                          >
                            {cmd.commandStatus}
                          </span>
                        </td>
                        <td className="px-4 py-3.5 text-slate-400">{cmd.requestedByUsername || 'Admin'}</td>
                        <td className="px-4 py-3.5 text-slate-400">
                          {new Date(cmd.requestedAt).toLocaleTimeString()}
                        </td>
                        <td className="px-4 py-3.5 text-slate-400 max-w-xs truncate">
                          {cmd.errorMessage || (cmd.completedAt ? 'Completed successfully' : 'Dispatched over SignalR')}
                        </td>
                      </tr>
                    ))
                  ) : (
                    <tr>
                      <td colSpan={5} className="py-12 text-center text-slate-500 font-sans">
                        No commands dispatched to this station yet.
                      </td>
                    </tr>
                  )}
                </tbody>
              </table>
            </div>
          </div>
        </div>
      </div>
    </div>
  );
};
