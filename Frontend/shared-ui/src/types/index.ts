export const roles = ["Owner", "Manager", "Cashier"] as const;
export type Role = (typeof roles)[number];
// The floor only shows Windows PCs registered through the client agent.
// Console and room station types that may still exist in the database are shown as PCs.
export const stationTypes = ["PC"] as const;
export type StationType = (typeof stationTypes)[number];
export type Status =
  "Available" | "In Use" | "Reserved" | "Maintenance" | "Offline";
export interface Station {
  id: string;
  name: string;
  type: StationType;
  status: Status;
  locked?: boolean;
  notes?: string;
  /** A power command the server is still holding this PC for; no session can start until it ends. */
  heldByCommand?: string;
  /** An administrator lock is in force; starting a session does not lift it. */
  adminLocked?: boolean;
  /** Live agent link from /api/devices; absent for demo stations. Times are epoch ms. */
  connection?: StationConnection;
}
export interface StationConnection {
  online: boolean;
  lastHeartbeat?: number;
  ipAddress?: string;
  powerState?: string;
  powerStateSince?: number;
  agentVersion?: string;
}
export type PaymentMode = "Cash" | "UPI" | "Card" | "Wallet";
export interface Session {
  usedMs?: number;
  billingStarted?: number;
  plannedMs?: number;
  rate?: number;
  payment?: PaymentMode;
  invoiceId?: string;
  awaitingCheckout?: boolean;
  id: string;
  station: string;
  member: string;
  started: number;
  ends: number;
  mode: "Prepaid" | "Postpaid";
  state: "Active" | "Paused" | "Ended";
  remaining?: number;
  amount: number;
}
export interface Member {
  birthday?: string;
  id: string;
  name: string;
  phone: string;
  wallet: number;
  points: number;
  tier: string;
  banned: boolean;
  joined: number;
}
export interface MenuItem {
  id: string;
  name: string;
  category: string;
  price: number;
  stock: number;
}
export interface Booking {
  hours?: number;
  id: string;
  station: string;
  member: string;
  date: string;
  time: string;
  state: "Confirmed" | "Cancelled" | "Checked in";
}
export interface Staff {
  id: string;
  name: string;
  role: Role;
  shift: string;
  present: boolean;
}
export interface Tournament {
  id: string;
  name: string;
  game: string;
  date: string;
  prize: number;
  players: string[];
  results?: string[];
}
export interface Order {
  sessionId?: string;
  invoiceId?: string;
  price?: number;
  id: string;
  item: string;
  station: string;
  state: "Pending" | "Preparing" | "Delivered";
}
export interface Game {
  id: string;
  name: string;
  category: string;
  platform: string;
  status: string;
  color: string;
}
export interface Notice {
  id: string;
  title: string;
  detail: string;
  read: boolean;
}
export interface Plan {
  id: string;
  name: string;
  minutes: number;
  price: number;
}
export interface Settings {
  business: string;
  hours: string;
  tax: number;
  coupon: string;
  discount: number;
  stationGroups: string;
  alerts: boolean;
}
