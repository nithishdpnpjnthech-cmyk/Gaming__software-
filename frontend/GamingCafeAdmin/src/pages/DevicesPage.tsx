import { useAuth } from '../contexts/AuthContext';
import { apiMessage, type ApiErrorLike } from '../services/api-error';
import React, { useEffect, useState } from 'react';
import { devices as deviceService, type StationAssignment } from '../services/devices';
import { apiClient } from '../services/api';
import { commands as commandService } from '../services/commands';
import { Device } from '../types';
import {
  Monitor,
  Search,
  Lock,
  RotateCw,
  Power,
  ShieldBan,
  Activity,
  Eye,
  X
} from 'lucide-react';

export const DevicesPage: React.FC = () => {
  const { user } = useAuth();
  const canManage = user?.roles.some(role => role === 'ADMIN' || role === 'SUPER_ADMIN');
  const [devices, setDevices] = useState<Device[]>([]);
  const [stations, setStations] = useState<StationAssignment[]>([]);
  const [search, setSearch] = useState('');
  const [selectedDevice, setSelectedDevice] = useState<Device | null>(null);
  const [isActionLoading, setIsActionLoading] = useState(false);
  const [message, setMessage] = useState('');
  const [loadError, setLoadError] = useState('');
  const [isLoading, setIsLoading] = useState(true);

  const fetchDevices = async () => {
    try {
      const [loadedDevices, loadedStations] = await Promise.all([deviceService.list(), deviceService.stations()]);
      setDevices(loadedDevices);
      setStations(loadedStations);
      setLoadError('');
    } catch {
      setLoadError('Could not refresh devices. Previously loaded status may be stale.');
    } finally {
      setIsLoading(false);
    }
  };

  useEffect(() => {
    fetchDevices();
    const interval = setInterval(fetchDevices, 5000);
    return () => clearInterval(interval);
  }, []);

  const handleSendCommand = async (deviceId: string, commandType: string) => {
    setIsActionLoading(true);
    setMessage('');
    try {
      await commandService.dispatch({
        deviceId,
        commandType,
        reason: 'Manual administrative trigger from Admin Dashboard',
        expirySeconds: 300,
      });
      setMessage(`Command ${commandType} dispatched successfully.`);
      fetchDevices();
    } catch (err) {
      setMessage(`Failed to dispatch command: ${apiMessage(err)}`);
    } finally {
      setIsActionLoading(false);
    }
  };

  const handleRevoke = async (deviceId: string) => {
    if (!window.confirm('Revoke this device? It will be denied authentication.'))
      return;

    setIsActionLoading(true);
    try {
      await deviceService.revoke(deviceId);
      setMessage('Device credentials revoked successfully.');
      fetchDevices();
      setSelectedDevice(null);
    } catch (err) {
      setMessage(`Failed to revoke device: ${apiMessage(err)}`);
    } finally {
      setIsActionLoading(false);
    }
  };

  const handleAuthorizeReenrollment = async (device: Device) => {
    if (!window.confirm(`Authorize controlled re-enrollment for ${device.deviceCode}? The Client Agent must submit a replacement certificate before this device can be approved again.`)) return;

    setIsActionLoading(true);
    setMessage('');
    try {
      const result = await deviceService.authorizeReenrollment(device.id);
      setMessage(result.message);
      await fetchDevices();
      await openDetails(device.id);
    } catch (caught) {
      const err = caught as ApiErrorLike;
      setMessage(`Could not authorize re-enrollment: ${err.response?.data?.message || err.message}`);
    } finally {
      setIsActionLoading(false);
    }
  };

  const handleApprovePendingEnrollment = async (device: Device) => {
    if (!window.confirm(`Approve the pending enrollment for ${device.deviceCode}?`)) return;

    setIsActionLoading(true);
    setMessage('');
    try {
      await deviceService.review(device.id, 'approve', device.enrollmentRevision);
      setMessage('Device approved. Its recorded station will be restored only if it is still unassigned.');
      await fetchDevices();
      await openDetails(device.id);
    } catch (caught) {
      const err = caught as ApiErrorLike;
      setMessage(`Could not approve enrollment: ${err.response?.data?.message || err.message}`);
    } finally {
      setIsActionLoading(false);
    }
  };

  const handleToggleMaintenance = async (device: Device) => {
    const nextState = !device.isMaintenance;
    const reason = nextState ? window.prompt('Enter maintenance reason:', device.maintenanceReason || 'Scheduled hardware maintenance') : null;
    if (nextState && reason === null) return;

    setIsActionLoading(true);
    setMessage('');
    try {
      await apiClient.patch(`/devices/${device.id}/maintenance`, {
        isMaintenance: nextState,
        reason: reason || null
      });
      setMessage(`Maintenance mode ${nextState ? 'enabled' : 'disabled'} for ${device.deviceCode}.`);
      fetchDevices();
    } catch (err) {
      setMessage(`Failed to update maintenance mode: ${apiMessage(err)}`);
    } finally {
      setIsActionLoading(false);
    }
  };

  const openDetails = async (id: string) => {
    setIsActionLoading(true);
    setMessage('');
    try {
      setSelectedDevice(await deviceService.get(id));
    } catch {
      setMessage('Could not load device details.');
    } finally {
      setIsActionLoading(false);
    }
  };

  const rename = async (device: Device) => {
    const displayName = window.prompt('Device display name', device.displayName)?.trim();
    if (!displayName || displayName === device.displayName) return;
    setIsActionLoading(true);
    setMessage('');
    try {
      const updated = await deviceService.rename(device.id, displayName);
      setSelectedDevice(current => current?.id === updated.id ? { ...current, ...updated } : current);
      await fetchDevices();
    } catch (err) {
      setMessage(apiMessage(err, 'Could not rename device.'));
    } finally {
      setIsActionLoading(false);
    }
  };

  const assignedStation = (deviceId: string) => stations.find(station => station.deviceId === deviceId) ?? null;

  const changeStationAssignment = async (device: Device, stationId: string) => {
    const current = assignedStation(device.id);
    if (current?.id === stationId) return;
    if (current) {
      setMessage(`Unassign ${current.displayName} (${current.code}) before assigning a different station. This prevents a failed reassignment from losing the existing association.`);
      return;
    }
    setIsActionLoading(true);
    setMessage('');
    try {
      await deviceService.assignStation(stationId, device.id);
      setMessage('Station assignment updated. Refresh the session page before starting a session.');
      await fetchDevices();
      setSelectedDevice(currentDevice => currentDevice?.id === device.id ? { ...currentDevice } : currentDevice);
    } catch (caught) {
      const err = caught as ApiErrorLike;
      setMessage(`Station assignment was not changed: ${err.response?.data?.message || err.message}`);
    } finally {
      setIsActionLoading(false);
    }
  };

  const unlinkStationAssignment = async (device: Device) => {
    const current = assignedStation(device.id);
    if (!current) return;
    if (!window.confirm(`Unassign ${device.deviceCode} from ${current.displayName} (${current.code})? The device will not be ready for gaming sessions until another active station is assigned.`)) return;

    setIsActionLoading(true);
    setMessage('');
    try {
      await deviceService.assignStation(current.id, null);
      setMessage('Station assignment removed. Choose a new unassigned station to complete the reassignment.');
      await fetchDevices();
    } catch (caught) {
      const err = caught as ApiErrorLike;
      setMessage(`Station assignment was not changed: ${err.response?.data?.message || err.message}`);
    } finally {
      setIsActionLoading(false);
    }
  };

  const restoreStationAssignment = async (device: Device) => {
    const candidate = stations.find(station => station.branchId === device.branchId && station.deviceId === null && station.code === device.deviceCode);
    if (!candidate) {
      setMessage('No safe prior-station candidate was found. Choose an unassigned station explicitly.');
      return;
    }
    if (!window.confirm(`Restore ${device.deviceCode} to station ${candidate.displayName} (${candidate.code})?`)) return;
    await changeStationAssignment(device, candidate.id);
  };

  const filtered = devices.filter(
    (d) =>
      d.deviceCode.toLowerCase().includes(search.toLowerCase()) ||
      d.id.toLowerCase().includes(search.toLowerCase()) ||
      d.displayName.toLowerCase().includes(search.toLowerCase()) ||
      (d.status?.lastIpAddress && d.status.lastIpAddress.includes(search))
  );

  return (
    <div className="space-y-6">
      {/* Header & Search */}
      <div className="flex flex-col md:flex-row md:items-center justify-between gap-4">
        <div>
          <h1 className="text-2xl font-bold text-white tracking-tight">Gaming PC Inventory</h1>
          <p className="text-sm text-slate-400 mt-1">
            Manage gaming PCs, view cryptographic credentials, and send remote power/kiosk commands.
          </p>
        </div>

        <div className="relative w-full md:w-72">
          <Search className="w-4 h-4 text-slate-500 absolute left-3.5 top-3" />
          <input
            type="text"
            value={search}
            onChange={(e) => setSearch(e.target.value)}
            placeholder="Search by code, ID, name, or IP..."
            className="w-full pl-10 pr-4 py-2 bg-slate-900 border border-slate-800 rounded-lg text-xs text-white placeholder-slate-500 focus:outline-none focus:border-emerald-500"
          />
        </div>
        <button type="button" onClick={() => void fetchDevices()} className="px-3 py-2 rounded-lg border border-slate-700 text-xs">
          Refresh devices
        </button>
      </div>

      {loadError && <p role="alert" className="text-sm text-rose-400">{loadError}</p>}
      {message && (
        <div className="p-3.5 rounded-lg bg-emerald-500/10 border border-emerald-500/30 text-emerald-400 text-xs">
          {message}
        </div>
      )}

      {/* Device Table */}
      <div className="bg-slate-900 border border-slate-800 rounded-xl overflow-hidden shadow-sm">
        <div className="overflow-x-auto">
          <table className="w-full text-left text-xs">
            <thead className="bg-slate-950/50 text-slate-400 border-b border-slate-800 font-semibold uppercase tracking-wider">
              <tr>
                <th className="px-5 py-3.5">Device Code</th>
                <th className="px-5 py-3.5">Station Name</th>
                <th className="px-5 py-3.5">LAN IP Address</th>
                <th className="px-5 py-3.5">Enrollment Status</th>
                <th className="px-5 py-3.5">Connectivity</th>
                <th className="px-5 py-3.5">Last Seen</th>
                <th className="px-5 py-3.5 text-right">Quick Commands</th>
              </tr>
            </thead>
            <tbody className="divide-y divide-slate-800/60 text-slate-300">
              {filtered.length > 0 ? (
                filtered.map((device) => {
                  const isOnline = device.isOnline === true;

                  return (
                    <tr key={device.id} className="hover:bg-slate-800/30 transition-colors">
                      <td className="px-5 py-4 font-mono font-bold text-white flex items-center gap-2">
                        <Monitor className="w-4 h-4 text-slate-400" />
                        <span>{device.deviceCode}<small className="block font-normal text-slate-400">{device.id}</small></span>
                      </td>
                      <td className="px-5 py-4 font-medium text-white">{assignedStation(device.id)?.displayName || 'Unassigned'}<small className="block font-mono text-slate-500">{assignedStation(device.id)?.code || 'Assign in device details'}</small></td>
                      <td className="px-5 py-4 font-mono text-slate-400">
                        {device.status?.lastIpAddress || '—'}
                      </td>
                      <td className="px-5 py-4">
                        <span
                          className={`inline-flex items-center px-2 py-0.5 rounded text-[11px] font-bold ${
                            device.registrationStatus === 'APPROVED'
                              ? 'bg-emerald-500/10 text-emerald-400 border border-emerald-500/20'
                              : device.registrationStatus === 'PENDING'
                              ? 'bg-amber-500/10 text-amber-400 border border-amber-500/20'
                              : 'bg-rose-500/10 text-rose-400 border border-rose-500/20'
                          }`}
                        >
                          {device.registrationStatus}
                        </span>
                      </td>
                      <td className="px-5 py-4">
                        <span
                          className={`inline-flex items-center gap-1.5 px-2 py-0.5 rounded-full text-[11px] font-bold ${
                            isOnline
                              ? 'bg-emerald-500/10 text-emerald-400'
                              : 'bg-slate-800 text-slate-400'
                          }`}
                        >
                          <span
                            className={`w-1.5 h-1.5 rounded-full ${
                              isOnline ? 'bg-emerald-400 animate-pulse' : 'bg-slate-500'
                            }`}
                          ></span>
                          {isOnline ? 'ONLINE' : 'OFFLINE'}
                        </span>
                        {device.isMaintenance && (
                          <span className="ml-1.5 inline-flex items-center px-2 py-0.5 rounded-full text-[11px] font-bold bg-amber-500/15 text-amber-400 border border-amber-500/30">
                            MAINTENANCE
                          </span>
                        )}
                        <div className="text-[10px] text-slate-500 mt-1">
                          Kiosk: {device.observedKioskState || 'UNKNOWN'} (desired: {device.desiredKioskState || 'LOCKED'})
                        </div>
                      </td>
                      <td className="px-5 py-4 text-slate-400">
                        {device.status?.lastSeenAt
                          ? new Date(device.status.lastSeenAt).toLocaleTimeString()
                          : 'Never'}
                      </td>
                      <td className="px-5 py-4 text-right">
                        <div className="flex items-center justify-end gap-1.5">
                          <button
                            title="View Details"
                            disabled={isActionLoading}
                            onClick={() => void openDetails(device.id)}
                            className="p-1.5 rounded bg-slate-800 hover:bg-slate-700 text-slate-300 transition-colors"
                          >
                            <Eye className="w-3.5 h-3.5" />
                          </button>
                          <button
                            title="Request Status Refresh"
                            disabled={isActionLoading || !isOnline}
                            onClick={() => handleSendCommand(device.id, 'GET_STATUS')}
                            className="p-1.5 rounded bg-slate-800 hover:bg-slate-700 text-sky-400 disabled:opacity-30 transition-colors"
                          >
                            <Activity className="w-3.5 h-3.5" />
                          </button>
                          <button
                            title="Lock Workstation"
                            disabled={isActionLoading || !isOnline}
                            onClick={() => handleSendCommand(device.id, 'LOCK')}
                            className="p-1.5 rounded bg-slate-800 hover:bg-slate-700 text-amber-400 disabled:opacity-30 transition-colors"
                          >
                            <Lock className="w-3.5 h-3.5" />
                          </button>
                          <button
                            title="Restart Station"
                            disabled={isActionLoading || !isOnline}
                            onClick={() => handleSendCommand(device.id, 'RESTART')}
                            className="p-1.5 rounded bg-slate-800 hover:bg-slate-700 text-orange-400 disabled:opacity-30 transition-colors"
                          >
                            <RotateCw className="w-3.5 h-3.5" />
                          </button>
                          <button
                            title="Shutdown Station"
                            disabled={isActionLoading || !isOnline}
                            onClick={() => handleSendCommand(device.id, 'SHUTDOWN')}
                            className="p-1.5 rounded bg-slate-800 hover:bg-slate-700 text-rose-400 disabled:opacity-30 transition-colors"
                          >
                            <Power className="w-3.5 h-3.5" />
                          </button>
                          {device.registrationStatus === 'APPROVED' && (
                            <button
                              title={device.isMaintenance ? 'Exit Maintenance Mode' : 'Mark Under Maintenance'}
                              disabled={isActionLoading}
                              onClick={() => handleToggleMaintenance(device)}
                              className={`px-2 py-1 rounded text-[11px] font-semibold transition-colors ${
                                device.isMaintenance
                                  ? 'bg-emerald-900/40 hover:bg-emerald-900/70 text-emerald-300'
                                  : 'bg-amber-900/40 hover:bg-amber-900/70 text-amber-300'
                              }`}
                            >
                              {device.isMaintenance ? 'End Maint' : 'Maint'}
                            </button>
                          )}
                          {device.registrationStatus === 'APPROVED' && (
                            <button
                              title="Revoke Credentials"
                              disabled={isActionLoading}
                              onClick={() => handleRevoke(device.id)}
                              className="p-1.5 rounded bg-slate-800 hover:bg-rose-950/60 text-rose-400 disabled:opacity-30 transition-colors"
                            >
                              <ShieldBan className="w-3.5 h-3.5" />
                            </button>
                          )}
                        </div>
                      </td>
                    </tr>
                  );
                })
              ) : (
                <tr>
                  <td colSpan={7} className="px-5 py-10 text-center text-slate-500">
                    {isLoading ? 'Loading devices…' : loadError ? 'Device list unavailable.' : search ? 'No devices match your search.' : 'No devices registered.'}
                  </td>
                </tr>
              )}
            </tbody>
          </table>
        </div>
      </div>

      {/* Details Modal */}
      {selectedDevice && (
        <div className="fixed inset-0 bg-slate-950/80 backdrop-blur-sm z-50 flex items-center justify-center p-4">
          <div className="bg-slate-900 border border-slate-800 rounded-2xl max-w-2xl w-full p-6 space-y-5 shadow-2xl">
            <div className="flex items-center justify-between pb-4 border-b border-slate-800">
              <div className="flex items-center gap-3">
                <div className="w-9 h-9 rounded-lg bg-emerald-500/20 border border-emerald-500/40 flex items-center justify-center text-emerald-400 font-bold">
                  PC
                </div>
                <div>
                  <h3 className="text-base font-bold text-white">{selectedDevice.displayName}</h3>
                  <div className="text-xs font-mono text-slate-400">{selectedDevice.deviceCode}</div>
                  {canManage && (
                    <button type="button" disabled={isActionLoading} onClick={() => void rename(selectedDevice)}
                      className="mt-2 text-xs text-emerald-400">Rename device</button>
                  )}
                </div>
              </div>
              <button
                onClick={() => setSelectedDevice(null)}
                className="p-2 rounded-lg text-slate-400 hover:text-white hover:bg-slate-800"
              >
                <X className="w-4 h-4" />
              </button>
            </div>

            <div className="grid grid-cols-2 gap-4 text-xs">
              <div className="bg-slate-950 p-3.5 rounded-lg border border-slate-800">
                <span className="text-slate-500 block mb-1">Backend Device UUID:</span>
                <span className="font-mono text-white select-all">{selectedDevice.id}</span>
              </div>
              <div className="bg-slate-950 p-3.5 rounded-lg border border-slate-800">
                <span className="text-slate-500 block mb-1">Hostname:</span>
                <span className="font-medium text-white">{selectedDevice.hostname || '—'}</span>
              </div>
              <div className="bg-slate-950 p-3.5 rounded-lg border border-slate-800">
                <span className="text-slate-500 block mb-1">Hardware Fingerprint Hash:</span>
                <span className="font-mono text-slate-300 truncate block">
                  {selectedDevice.hardwareFingerprintHash || '—'}
                </span>
              </div>
              <div className="bg-slate-950 p-3.5 rounded-lg border border-slate-800">
                <span className="text-slate-500 block mb-1">Agent Version:</span>
                <span className="font-mono text-emerald-400">{selectedDevice.agentVersion ? 'v' + selectedDevice.agentVersion : 'Unknown'}</span>
              </div>
            </div>

            <div className="bg-slate-950 p-3.5 rounded-lg border border-slate-800 space-y-3 text-xs">
              <h4 className="font-semibold text-white">Gaming session readiness</h4>
              {(() => {
                const station = assignedStation(selectedDevice.id);
                const ready = selectedDevice.registrationStatus === 'APPROVED' && selectedDevice.isOnline === true && !selectedDevice.isMaintenance && station?.isActive === true;
                return <>
                  <p>Agent connected: <strong className={selectedDevice.isOnline ? 'text-emerald-400' : 'text-rose-400'}>{selectedDevice.isOnline ? 'Yes' : 'No'}</strong></p>
                  <p>Device approved: <strong className={selectedDevice.registrationStatus === 'APPROVED' ? 'text-emerald-400' : 'text-rose-400'}>{selectedDevice.registrationStatus === 'APPROVED' ? 'Yes' : 'No'}</strong></p>
                  <p>Station assigned: <strong className={station ? 'text-emerald-400' : 'text-rose-400'}>{station ? `${station.displayName} (${station.code})` : 'No'}</strong></p>
                  <p>Station active: <strong className={station?.isActive ? 'text-emerald-400' : 'text-rose-400'}>{station?.isActive ? 'Yes' : 'No'}</strong></p>
                  <p>Ready for gaming sessions: <strong className={ready ? 'text-emerald-400' : 'text-amber-400'}>{ready ? 'Yes' : 'No — complete the failed checks above.'}</strong></p>
                </>;
              })()}
              {canManage && selectedDevice.registrationStatus === 'APPROVED' && (
                <div className="flex flex-wrap gap-2 pt-2">
                  <select aria-label="Station assignment" disabled={isActionLoading} value={assignedStation(selectedDevice.id)?.id || ''}
                    onChange={event => { if (event.target.value) void changeStationAssignment(selectedDevice, event.target.value); }}
                    className="bg-slate-900 border border-slate-700 rounded px-2 py-1 text-white">
                    <option value="">Choose an unassigned station…</option>
                    {stations.filter(station => station.branchId === selectedDevice.branchId && (station.deviceId === null || station.deviceId === selectedDevice.id))
                      .map(station => <option key={station.id} value={station.id}>{station.displayName} ({station.code}){station.isActive ? '' : ' — inactive'}</option>)}
                  </select>
                  {!assignedStation(selectedDevice.id) && <button type="button" disabled={isActionLoading} onClick={() => void restoreStationAssignment(selectedDevice)} className="rounded border border-emerald-600 px-2 py-1 text-emerald-300">Restore prior station</button>}
                  {assignedStation(selectedDevice.id) && <button type="button" disabled={isActionLoading} onClick={() => void unlinkStationAssignment(selectedDevice)} className="rounded border border-amber-600 px-2 py-1 text-amber-300">Unassign station</button>}
                </div>
              )}
              {canManage && (selectedDevice.registrationStatus === 'REVOKED' || selectedDevice.registrationStatus === 'REJECTED') && (
                <button type="button" disabled={isActionLoading} onClick={() => void handleAuthorizeReenrollment(selectedDevice)} className="mt-2 rounded border border-amber-600 px-2 py-1 text-xs text-amber-300">Authorize re-enrollment</button>
              )}
              {canManage && selectedDevice.registrationStatus === 'PENDING' && selectedDevice.hasPendingCredential && (
                <button type="button" disabled={isActionLoading} onClick={() => void handleApprovePendingEnrollment(selectedDevice)} className="mt-2 rounded border border-emerald-600 px-2 py-1 text-xs text-emerald-300">Approve pending enrollment</button>
              )}
            </div>

            {/* Network Interfaces */}
            <div>
              <h4 className="text-xs font-semibold uppercase text-slate-400 mb-2">Network Interfaces (NICs)</h4>
              <div className="bg-slate-950 rounded-lg border border-slate-800 p-3 space-y-2 text-xs">
                {selectedDevice.networkInterfaces && selectedDevice.networkInterfaces.length > 0 ? (
                  selectedDevice.networkInterfaces.map((nic, idx) => (
                    <div key={idx} className="flex justify-between items-center text-slate-300">
                      <span>{nic.interfaceName || `NIC ${idx + 1}`} ({nic.macAddress})</span>
                      <span className="font-mono text-emerald-400">{nic.ipAddress || '—'}</span>
                    </div>
                  ))
                ) : (
                  <span className="text-slate-500">No network interface data available.</span>
                )}
              </div>
            </div>

            <div className="pt-3 border-t border-slate-800 flex justify-end gap-3">
              <button
                onClick={() => setSelectedDevice(null)}
                className="px-4 py-2 rounded-lg bg-slate-800 text-white text-xs font-semibold hover:bg-slate-700"
              >
                Close
              </button>
            </div>
          </div>
        </div>
      )}
    </div>
  );
};
