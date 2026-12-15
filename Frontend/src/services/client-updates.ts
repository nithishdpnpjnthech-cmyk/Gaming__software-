import { apiClient } from './api';

/** A Client Setup release stored on the server. Only an eligible one can be sent to a PC. */
export interface ClientUpdatePackage {
  version: string;
  fileName: string;
  sha256: string;
  sizeBytes: number;
  signed: boolean;
  signerSubject?: string | null;
  approvedSigner: boolean;
  eligible: boolean;
  blocker?: string | null;
  uploadedAtUtc: string;
  uploadedBy?: string | null;
}

export const clientUpdates = {
  async list(signal?: AbortSignal) {
    return (await apiClient.get<ClientUpdatePackage[]>('/client-updates/packages', { signal })).data;
  },
  /** The file is sent as the raw body; the server reads the version, hash and publisher from the file itself. */
  async upload(file: File) {
    return (await apiClient.post<ClientUpdatePackage>('/client-updates/packages', file, {
      headers: { 'Content-Type': 'application/octet-stream' },
      timeout: 10 * 60 * 1000,
      maxBodyLength: Infinity,
    })).data;
  },
};

export function formatPackageSize(bytes: number) {
  return bytes >= 1024 * 1024 ? `${(bytes / (1024 * 1024)).toFixed(1)} MB` : `${Math.max(1, Math.round(bytes / 1024))} KB`;
}
