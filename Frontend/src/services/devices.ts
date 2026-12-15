import type { AuditLog, Device, NetworkInterface, SecurityEvent } from '../types';
import { apiClient } from './api';
import { NotImplementedError, routes } from './routes';

export interface PendingDevice {
  id: string;
  enrollmentRevision: number;
  awaitingClientReenrollment?: boolean;
  deviceCode: string;
  displayName: string;
  hostname: string | null;
  hardwareFingerprintHash: string | null;
  agentVersion: string | null;
  createdAt: string;
  thumbprint: string | null;
  networkInterfaces: Array<Pick<NetworkInterface, 'macAddress' | 'isPrimary'> & {
    interfaceName: string | null;
    ipAddress: string | null;
  }>;
}

export interface StationAssignment {
  id: string;
  branchId: string;
  code: string;
  displayName: string;
  isActive: boolean;
  deviceId: string | null;
}

interface DeviceDetail extends Device {
  credentials: Array<{
    id: string;
    certificateThumbprint: string;
    certificateSerialNumber: string | null;
    certificateSubject: string | null;
    credentialStatus: string;
    issuedAt: string | null;
    expiresAt: string | null;
    revokedAt: string | null;
  }>;
}

export const devices = {
  async list(status?: Device['registrationStatus']) {
    return (await apiClient.get<Device[]>(routes.listDevices, { params: { status } })).data;
  },
  async get(id: string) {
    return (await apiClient.get<DeviceDetail>(routes.getDevice(id))).data;
  },
  async pending(signal?: AbortSignal) {
    return (await apiClient.get<PendingDevice[]>(routes.pendingDevices, { signal, timeout: 10000 })).data;
  },
  async review(id: string, decision: 'approve' | 'reject', enrollmentRevision?: number) {
    const path = decision === 'approve' ? routes.approveDevice(id) : routes.rejectDevice(id);
    const params = enrollmentRevision === undefined ? undefined : { enrollmentRevision };
    return (await apiClient.post(path, undefined, { timeout: 10000, params })).data;
  },
  async revoke(id: string) {
    return (await apiClient.post(routes.revokeDevice(id))).data;
  },
  async authorizeReenrollment(id: string) {
    return (await apiClient.post<{
      deviceId: string;
      deviceCode: string;
      registrationStatus: string;
      enrollmentRevision: number;
      message: string;
    }>(routes.authorizeReenrollment(id))).data;
  },
  async rename(id: string, displayName: string) {
    return (await apiClient.patch<{ id: string; displayName: string }>(
      routes.renameDevice(id), JSON.stringify(displayName),
    )).data;
  },
  async stations() {
    return (await apiClient.get<StationAssignment[]>(routes.stations)).data;
  },
  async assignStation(stationId: string, deviceId: string | null) {
    return (await apiClient.put<StationAssignment>(routes.assignStation(stationId), { deviceId })).data;
  },
  async auditLog(
    limitOrParams:
      | number
      | {
          offset?: number;
          limit?: number;
          action?: string;
          targetType?: string;
          search?: string;
          fromUtc?: string;
          toUtc?: string;
        } = 100,
  ) {
    const params =
      typeof limitOrParams === 'number'
        ? { limit: limitOrParams }
        : {
            offset: limitOrParams.offset ?? 0,
            limit: limitOrParams.limit ?? 50,
            action: limitOrParams.action || undefined,
            targetType: limitOrParams.targetType || undefined,
            search: limitOrParams.search || undefined,
            fromUtc: limitOrParams.fromUtc || undefined,
            toUtc: limitOrParams.toUtc || undefined,
          };
    const data = (await apiClient.get<AuditLog[]>(routes.auditLog, { params, allBranches: true })).data;
    return Array.isArray(data) ? data : [];
  },
  async securityEvents(limit: number) {
    return (await apiClient.get<SecurityEvent[]>(routes.securityEvents, { params: { limit } })).data;
  },
  async delete() { throw new NotImplementedError('deleteDevice'); },
};
