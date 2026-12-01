import type { FloorZone } from "../../../../../shared-ui/src/floor";
import type { Booking, Member, Session, Station, Status } from "../../../types";
export const statuses: Status[] = [
  "Available",
  "In Use",
  "Reserved",
  "Maintenance",
  "Offline",
];
export const durations = [
  { label: "30m", value: 0.5 },
  { label: "1h", value: 1 },
  { label: "2h", value: 2 },
  { label: "3h", value: 3 },
  { label: "Night", value: 8 },
];
export const roomNames: Record<string, string> = {
  vip: "VIP Suites",
  ps5: "PS5 Lounge",
  xbox: "Xbox Zone",
  premium: "High-End PC Arena",
  standard: "Standard PC Zone",
};
export interface ArenaStation extends Station {
  zone?: FloorZone;
  session?: Session;
  member?: Member;
  reservation?: Booking;
  game?: string;
  remaining: number;
  progress: number;
}
export const stationLabel = (station: Station) =>
  station.name.replace(/\s+(\d+)$/, "-$1");
export const initials = (name: string) =>
  name
    .trim()
    .split(/\s+/)
    .slice(0, 2)
    .map((part) => part[0])
    .join("")
    .toUpperCase();
export const specs = (station: ArenaStation) =>
  station.type === "VIP room"
    ? "RTX 4080 · 240 Hz"
    : station.type !== "PC"
      ? "4K display · 120 Hz"
      : station.zone?.id === "premium"
        ? "RTX 4070 · 240 Hz"
        : "RTX 3060 · 144 Hz";
export const roomSpan = (zone: FloorZone) =>
  zone.arenaWidth ?? (["vip", "ps5", "xbox"].includes(zone.id) ? 4 : 6);
export const bookingTime = (booking: Booking) =>
  Date.parse(booking.date + "T" + booking.time);
