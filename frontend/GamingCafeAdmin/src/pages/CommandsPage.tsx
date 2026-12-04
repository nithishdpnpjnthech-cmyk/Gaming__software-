import { useAuth } from '../contexts/AuthContext';
import { NotImplementedError, routes } from '../services/routes';
import React, { useEffect, useState } from 'react';
import { devices as deviceService } from '../services/devices';
import { commands as commandService } from '../services/commands';
import { Device, DeviceCommand } from '../types';
import { Terminal, Send, RefreshCw, CheckCircle, Clock, AlertTriangle } from 'lucide-react';

export const CommandsPage: React.FC = () => {
  const { user } = useAuth();
  const canDispatch = user?.roles.some(role => role === 'ADMIN' || role === 'SUPER_ADMIN');
  const [bulk, setBulk] = useState(false);
  const [bulkIds, setBulkIds] = useState<string[]>([]);
  const [bulkResults, setBulkResults] = useState<Awaited<ReturnType<typeof commandService.dispatchBulk>>>([]);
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
      const available = await deviceService.list('APPROVED');
      setDevices(available);
      if (available.length > 0 && !selectedDeviceId) {
        setSelectedDeviceId(available[0].id);
      }
    } catch (err) {
      console.error(err);
    }
  };

  const fetchHistory = async () => {
    if (!selectedDeviceId) return;
    try {
      setCommands(await commandService.history(selectedDeviceId));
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
    if (!canDispatch || (bulk ? bulkIds.length < 1 || bulkIds.length > 50 : !selectedDeviceId)) return;

    setIsSubmitting(true);
    setStatusMessage('');
    setBulkResults([]);

    try {
      if (bulk) {
        setBulkResults(await commandService.dispatchBulk({ deviceIds: bulkIds, commandType, reason, expirySeconds: 300 }));
        void fetchHistory();
        return;
      }
      await commandService.dispatch({
        deviceId: selectedDeviceId,
        commandType,
        reason,
        expirySeconds: 300,
      });
      setStatusMessage(`Command ${commandType} dispatched successfully!`);
      fetchHistory();
    } catch (err: any) {
      setStatusMessage(err.response?.data?.message || (bulk
        ? 'The batch result could not be confirmed. Check command history before retrying.'
        : 'Dispatch could not be confirmed. Check command history before retrying.'));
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

      {canDispatch && routes.cancelCommand === null && (
        <p className="text-xs text-slate-400">Cancel command: {new NotImplementedError('cancelCommand').message}</p>
      )}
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

          {bulkResults.length > 0 && (
            <ul aria-label="Bulk dispatch results" className="space-y-1 text-xs text-slate-300">
              {bulkResults.map(result => (
                <li key={result.deviceId}>
                  {devices.find(device => device.id === result.deviceId)?.displayName ?? result.deviceId}
                  {' / '}{result.message ?? result.commandStatus}
                </li>
              ))}
            </ul>
          )}
          <form onSubmit={handleDispatch} className="space-y-4 text-xs">
            {canDispatch && (
              <label className="flex gap-2 text-slate-300">
                <input type="checkbox" checked={bulk} disabled={isSubmitting}
                  onChange={event => setBulk(event.target.checked)} />
                Dispatch to multiple stations
              </label>
            )}
            {bulk && (
              <label className="block text-slate-300">
                Target stations (up to 50)
                <select multiple value={bulkIds} disabled={isSubmitting}
                  onChange={event => setBulkIds(Array.from(event.currentTarget.selectedOptions, option => option.value))}
                  className="mt-2 w-full rounded bg-slate-950 p-2 text-white">
                  {devices.map(device => <option key={device.id} value={device.id}>{device.displayName}</option>)}
                </select>
              </label>
            )}
            <div>
              <label className="block text-slate-400 font-semibold uppercase mb-1.5">{bulk ? 'Station for command history' : 'Target gaming station'}</label>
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
              disabled={!canDispatch || isSubmitting || (bulk ? bulkIds.length < 1 || bulkIds.length > 50 : !selectedDeviceId)}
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
                          {cmd.errorMessage || (cmd.resultPayload ? 'Device observation recorded' : cmd.commandStatus === 'SUCCEEDED' ? 'Agent reported success' : cmd.commandStatus === 'PENDING' ? 'Queued' : cmd.commandStatus === 'DISPATCHED' ? 'Awaiting acknowledgement' : 'Result unavailable')}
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
