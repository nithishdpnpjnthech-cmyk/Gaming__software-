import { apiClient } from "../../../src/services/api";
import type { FloorZone } from "../../../shared-ui/src/floor";

export type LayoutSummary = { id: string; name: string; revision: number };
export type LayoutStation = { id: string; name: string; x: number; y: number; width: number; height: number; deviceId: string | null };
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
