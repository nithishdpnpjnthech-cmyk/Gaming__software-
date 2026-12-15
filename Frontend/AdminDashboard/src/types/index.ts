import type { AuditEntry, Expense, Shift } from "../services/operations";
export * from "../../../shared-ui/src/types";
import type {
  Station,
  Session,
  Member,
  MenuItem,
  Booking,
  Staff,
  Tournament,
  Order,
  Game,
  Notice,
  Plan,
  Settings,
} from "../../../shared-ui/src/types";
import type { FloorZone } from "../../../shared-ui/src/floor";
export interface Cafe {
  liveSummary?: import("../../../src/types").DashboardSummary;
  sessionPayments?: { time: number; amount: number }[];
  /** Live mode: whether billing.tax_percent is set. Sessions cannot be priced without it. */
  taxRateSet?: boolean;
  /** The live optional module request failed; an empty list is otherwise a real server result. */
  bookingsUnavailable?: boolean;
  gamesUnavailable?: boolean;
  audit?: AuditEntry[];
  expenses?: Expense[];
  shifts?: Shift[];
  lastBackup?: number;
  floorLayout?: FloorZone[];
  stations: Station[];
  sessions: Session[];
  members: Member[];
  menu: MenuItem[];
  bookings: Booking[];
  staff: Staff[];
  tournaments: Tournament[];
  orders: Order[];
  games: Game[];
  notices: Notice[];
  plans: Plan[];
  settings: Settings;
  activity: string[];
  activityTimes?: (number | null)[];
  invoices: Invoice[];
}
export interface Invoice {
  station?: string;
  id: string;
  name: string;
  lines: { label: string; amount: number }[];
  subtotal: number;
  tax: number;
  discount: number;
  total: number;
  payments: { method: string; amount: number }[];
  time: number;
}
