import type { Station, StationType } from "./types";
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
export function floorLayout(stations: Station[]): FloorZone[] {
  const zone = (
    id: string,
    title: string,
    rate: number,
    items: Station[],
  ): FloorZone => ({
    id,
    title,
    rate,
    rows: Array.from({ length: Math.ceil(items.length / 6) }, (_, i) => ({
      id: id + "-" + i,
      seats: items.slice(i * 6, i * 6 + 6).map((s) => s.id),
    })),
  });
  const pcs = stations.filter((s) => s.type === "PC");
  return [
    zone(
      "vip",
      "VIP rooms",
      200,
      stations.filter((s) => s.type === "VIP room"),
    ),
    zone(
      "ps5",
      "PS5 lounge",
      150,
      stations.filter((s) => s.type === "PS5"),
    ),
    zone(
      "xbox",
      "Xbox lounge",
      150,
      stations.filter((s) => s.type === "Xbox"),
    ),
    zone("premium", "High-end PCs", 120, pcs.slice(0, 10)),
    zone("standard", "Standard PCs", 80, pcs.slice(10)),
  ];
}
export function demoFloor(): Station[] {
  const groups: [StationType, number][] = [
    ["PC", 20],
    ["PS5", 4],
    ["Xbox", 4],
    ["VIP room", 2],
  ];
  return groups.flatMap(([type, count], group) =>
    Array.from({ length: count }, (_, i) => ({
      id: "seat-" + group + "-" + (i + 1),
      name: type + " " + String(i + 1).padStart(2, "0"),
      type,
      status: i === 2 ? "Maintenance" : i === 4 ? "Offline" : "Available",
    })),
  );
}
export function rowLabel(index: number): string {
  return index < 26
    ? String.fromCharCode(65 + index)
    : rowLabel(Math.floor(index / 26) - 1) + rowLabel(index % 26);
}
