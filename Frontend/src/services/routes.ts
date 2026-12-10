const device = (id: string) => '/devices/' + encodeURIComponent(id);
const commandHistory = (id: string) => '/devices/commands/' + encodeURIComponent(id);
const approval = (id: string) => '/devices/approvals/' + encodeURIComponent(id);

// HTTP paths are relative to apiClient's /api base. SignalR uses the origin.
export const routes = {
  listDevices: '/devices',
  getDevice: device,
  registerDevice: '/devices/register',
  pendingDevices: '/devices/approvals/pending',
  approveDevice: (id: string) => approval(id) + '/approve',
  rejectDevice: (id: string) => approval(id) + '/reject',
  revokeDevice: (id: string) => approval(id) + '/revoke',
  authorizeReenrollment: (id: string) => approval(id) + '/authorize-reenroll',
  renameDevice: (id: string) => device(id) + '/display-name',
  stations: '/stations',
  assignStation: (stationId: string) => '/stations/' + encodeURIComponent(stationId) + '/device',
  deleteDevice: null,
  deviceStatus: '/devices/status/poll',
  dispatchCommand: '/devices/commands/dispatch',
  bulkCommand: '/devices/commands/dispatch-bulk',
  commandHistory,
  cancelCommand: null,
  acknowledgeCommand: '/devices/commands/ack',
  deviceHub: '/hubs/agent',
  auditLog: '/devices/logs/audit',
  securityEvents: '/devices/logs/security',
} as const;

export class NotImplementedError extends Error {
  constructor(readonly capability: keyof typeof routes) {
    super('Not available on the server yet');
    this.name = 'NotImplementedError';
  }
}
