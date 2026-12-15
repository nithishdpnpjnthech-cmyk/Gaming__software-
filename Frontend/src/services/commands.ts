import type { DeviceCommand } from '../types';
import { apiClient } from './api';
import { NotImplementedError, routes } from './routes';

interface DispatchRequest {
  deviceId: string;
  commandType: string;
  reason?: string;
  expirySeconds?: number;
  payloadJson?: string;
}

type DispatchResult = Pick<DeviceCommand, 'deviceId' | 'commandType' | 'commandStatus' | 'requestedAt' | 'expiresAt'> & {
  commandId: string;
  errorMessage?: string | null;
};

export const commands = {
  async dispatch(request: DispatchRequest) {
    return (await apiClient.post<DispatchResult>(routes.dispatchCommand, request)).data;
  },
  async dispatchBulk(request: Omit<DispatchRequest, 'deviceId'> & { deviceIds: string[] }) {
    return (await apiClient.post<Array<{ deviceId: string; commandId: string | null; commandStatus: string | null; message: string | null; expiresAt?: string | null }>>(
      routes.bulkCommand, request,
    )).data;
  },
  async history(deviceId: string, limit?: number) {
    return (await apiClient.get<DeviceCommand[]>(routes.commandHistory(deviceId), { params: { limit } })).data;
  },
  async cancel() { throw new NotImplementedError('cancelCommand'); },
};
