import { apiClient } from "../../../src/services/api";
import type { FloorZone } from "../../../shared-ui/src/floor";

type HttpFailure = { isAxiosError?: boolean; response?: { status?: number; data?: unknown } };

/**
 * Explains why the server rejected a layout write. 409 responses carry a
 * specific reason (stale revision, duplicate name, overlap, PC already mapped).
 */
export function layoutSaveError(error: unknown): { message: string; conflict: boolean } {
  const response = (error as HttpFailure | null)?.response;
  const status = response?.status;
  const data = response?.data as { message?: unknown } | undefined;
  const serverMessage = typeof data?.message === "string" && data.message.trim() ? data.message.trim() : "";
  if (status === 409) return {
    conflict: true,
    message: `${serverMessage || "The layout changed on the server."} The latest saved layout has been reloaded; review it before retrying.`,
  };
  if (status === 401 || status === 403) return { conflict: false, message: "You are not allowed to change the floor layout. Nothing was saved." };
  if (status === 404) return { conflict: true, message: "This layout or station no longer exists on the server. The latest saved layout has been reloaded." };
  if (status === 400) return { conflict: false, message: "The server rejected these values. Check the name, position and size, then retry." };
  return { conflict: false, message: "The server could not save this change. Nothing was saved; check the connection and retry." };
}

export type LayoutSummary = { id: string; name: string; revision: number };
export type LayoutStation = { id: string; name: string; x: number; y: number; width: number; height: number; deviceId: string | null; deviceCode?: string | null };
export type LayoutDetails = LayoutSummary & { stations: LayoutStation[] };
export type AvailableDevice = { id: string; displayName: string; deviceCode: string; isOnline: boolean };
export type StationWrite = { name: string; x: number; y: number; width: number; height: number; revision: number };

export const layoutsApi = {
  list: async () => (await apiClient.get<LayoutSummary[]>("/layouts")).data,
  get: async (id: string) => (await apiClient.get<LayoutDetails>(`/layouts/${id}`)).data,
  available: async (id: string) => (await apiClient.get<AvailableDevice[]>(`/layouts/${id}/available-devices`)).data,
  create: async (name: string) => (await apiClient.post<{ id: string }>("/layouts", { name })).data,
  addStation: async (id: string, value: StationWrite) => (await apiClient.post<{ id: string }>(`/layouts/${id}/stations`, value)).data,
  updateStation: async (id: string, station: string, value: StationWrite) => { await apiClient.put(`/layouts/${id}/stations/${station}`, value); },
  deleteStation: async (id: string, station: string, revision: number) => { await apiClient.delete(`/layouts/${id}/stations/${station}`, { params: { revision } }); },
  assign: async (id: string, station: string, deviceId: string, revision: number) => { await apiClient.put(`/layouts/${id}/stations/${station}/device`, { deviceId, revision }); },
  unassign: async (id: string, station: string, revision: number) => { await apiClient.delete(`/layouts/${id}/stations/${station}/device`, { params: { revision } }); },
};

// The current floor uses rows rather than absolute coordinates. Preserve the
// server's vertical and horizontal ordering and keep unassigned PCs visible.
export function layoutRows(layout: LayoutDetails, deviceIds: string[]): FloorZone[] {
  const known = new Set(deviceIds);
  const rows = new Map<number, LayoutStation[]>();
  for (const station of layout.stations) {
    if (!station.deviceId || !known.has(station.deviceId)) continue;
    rows.set(station.y, [...(rows.get(station.y) ?? []), station]);
  }
  const placed = new Set(layout.stations.flatMap(s => s.deviceId && known.has(s.deviceId) ? [s.deviceId] : []));
  const result = [...rows.entries()].sort(([a], [b]) => a - b).map(([y, stations]) => ({
    id: `server-${y}`, seats: stations.sort((a, b) => a.x - b.x || a.name.localeCompare(b.name)).map(s => s.deviceId),
  }));
  const unassigned = deviceIds.filter(id => !placed.has(id));
  for (let i = 0; i < unassigned.length; i += 6) result.push({ id: `unassigned-${i}`, seats: unassigned.slice(i, i + 6) });
  return [{ id: "server-arena", title: layout.name, rate: 0, rows: result }];
}
