import type { Station } from "./types";
export interface FloorRow {
  id: string;
  seats: (string | null)[];
}
export interface FloorZone {
  id: string;
  title: string;
  rate: number;
  rows: FloorRow[];
  arenaWidth?: number;
  arenaHeight?: number;
}
export interface FloorSeat extends Station {
  player?: string;
  remaining?: number;
  sessionDuration?: number;
}
export interface FloorSelection {
  ids: string[];
  labels: string[];
  hours: number;
  slot: string;
  subtotal: number;
  seatPrices: Record<string, number>;
  total: number;
}
export const floorTax = 18;
export const hour = 3_600_000;
export const overlaps = (
  a: number,
  aHours: number,
  b: number,
  bHours: number,
) => a < b + bHours * hour && b < a + aHours * hour;
// Default layout when no server layout is chosen: every registered PC in rows of 6.
// No zone prices are invented here; the session rate comes from the server.
export function floorLayout(stations: Station[]): FloorZone[] {
  return [{
    id: "pcs",
    title: "Gaming PCs",
    rate: 0,
    rows: Array.from({ length: Math.ceil(stations.length / 6) }, (_, i) => ({
      id: "pcs-" + i,
      seats: stations.slice(i * 6, i * 6 + 6).map((s) => s.id),
    })),
  }];
}
export function rowLabel(index: number): string {
  return index < 26
    ? String.fromCharCode(65 + index)
    : rowLabel(Math.floor(index / 26) - 1) + rowLabel(index % 26);
}
