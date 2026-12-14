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
export interface ArenaStation extends Station {
  zone?: FloorZone;
  session?: Session;
  member?: Member;
  reservation?: Booking;
  game?: string;
  remaining: number;
  progress: number;
  /** Online, but the agent has missed at least two heartbeats. */
  late?: boolean;
}
/**
 * Agents send a heartbeat every 5 s and the server marks a PC offline after 15 s
 * without one. Two missed heartbeats (10 s) is the earliest sign that a PC is
 * dropping, so the floor shows it before the server's offline timeout.
 */
export const HEARTBEAT_LATE_MS = 10_000;
export const heartbeatLate = (station: Station, now: number) =>
  station.status !== "Offline" &&
  station.connection?.online === true &&
  station.connection.lastHeartbeat !== undefined &&
  now - station.connection.lastHeartbeat > HEARTBEAT_LATE_MS;
// Show the station name exactly as it is set on the server.
export const stationLabel = (station: Station) => station.name;
export const initials = (name: string) =>
  name
    .trim()
    .split(/\s+/)
    .slice(0, 2)
    .map((part) => part[0])
    .join("")
    .toUpperCase();
// Hardware specifications are not provided by the device API.
export const specs = (_station: ArenaStation) => "Equipment details unavailable";
export const roomSpan = (zone: FloorZone) => zone.arenaWidth ?? 6;
export const bookingTime = (booking: Booking) =>
  Date.parse(booking.date + "T" + booking.time);

/** Agent link to the server, kept apart from the session on the PC. */
export type Connectivity = "Online" | "Heartbeat late" | "Offline";
export const connectivity = (item: ArenaStation): Connectivity =>
  item.connection?.online !== true ? "Offline" : item.late ? "Heartbeat late" : "Online";
/** Session on the PC from the sessions API. */
export type SessionState = "Active" | "Paused" | "No session";
export const sessionState = (item: ArenaStation): SessionState =>
  !item.session || item.session.state === "Ended"
    ? "No session"
    : item.session.state === "Paused" ? "Paused" : "Active";
