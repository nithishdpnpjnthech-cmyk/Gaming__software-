import { useAuth } from "../../../shared-ui/src/store";
import { roles, type Role } from "../../../shared-ui/src/types";
import type { Cafe, Session, Invoice } from "../types";
import {
  minute,
  hourly,
  quote,
  round,
  payments,
  usage,
  type EndPayload,
} from "./session-billing";
export { minute };

export function hasLiveSessionTime(session: Session, now = Date.now()) {
  return !session.awaitingCheckout && (session.state === "Paused"
    ? Number.isFinite(session.remaining) && (session.remaining ?? 0) > 0
    : session.state === "Active" && Number.isFinite(session.ends) && session.ends > now);
}
export const activeFor = (data: Cafe, station: string) =>
  data.sessions.find((s) => s.station === station && s.state !== "Ended");
export const mayStartSession = (role?: Role) => role === "Owner" || role === "Manager";
export const mayManageSessions = () => {
  const role = useAuth.getState().user?.role;
  return !!role && roles.includes(role);
};
function managed(data: Cafe, id: string) {
  if (!mayManageSessions())
    throw new Error("Sign in as authorized staff to manage sessions.");
  const session = data.sessions.find((s) => s.id === id && s.state !== "Ended");
  if (!session) throw new Error("This session has already ended.");
  return session;
}
export function start(
  data: Cafe,
  station: string,
  member: string,
  duration: number,
  mode: Session["mode"],
  amount = Math.round(duration * 2),
) {
  const target = data.stations.find((item) => item.id === station);
  if (
    !target ||
    ["Maintenance", "Offline"].includes(target.status) ||
    activeFor(data, station)
  )
    throw new Error("Choose an available station.");
  if (!Number.isFinite(duration) || duration < 1 || duration > 720)
    throw new Error("Enter a duration from 1 to 720 minutes.");
  if (
    member !== "Guest" &&
    !data.members.some((item) => item.id === member && !item.banned)
  )
    throw new Error("Choose an eligible member.");
  const now = Date.now();
  data.sessions.unshift({
    id: "SES-" + crypto.randomUUID().slice(0, 8),
    station,
    member,
    started: now,
    ends: now + duration * minute,
    billingStarted: now,
    plannedMs: duration * minute,
    rate: round((amount * 60) / duration),
    state: "Active",
    mode,
    amount,
  });
  target.status = "In Use";
}
function setTiming(s: Session) {
  s.rate = hourly(s);
  s.plannedMs ??= Math.max(minute, s.ends - s.started);
}
export function pauseSession(data: Cafe, id: string, now = Date.now()) {
  const s = managed(data, id);
  if (
    s.state !== "Active" ||
    s.awaitingCheckout ||
    (s.mode === "Prepaid" && s.ends <= now)
  )
    throw new Error("This session cannot be paused.");
  setTiming(s);
  s.usedMs = usage(s, now);
  s.remaining = Math.max(0, s.ends - now);
  s.state = "Paused";
}
export function resumeSession(data: Cafe, id: string, now = Date.now()) {
  const s = managed(data, id);
  if (s.state !== "Paused") throw new Error("This session is not paused.");
  setTiming(s);
  s.usedMs = usage(s, now);
  s.billingStarted = now;
  s.ends = now + (s.remaining ?? 0);
  s.remaining = undefined;
  s.state = "Active";
}
export function extendSession(
  data: Cafe,
  id: string,
  extra: number,
  now = Date.now(),
) {
  const s = managed(data, id);
  if (!Number.isInteger(extra) || extra < 1 || extra > 720)
    throw new Error("Enter 1 to 720 additional minutes.");
  setTiming(s);
  if (s.state === "Paused") {
    s.usedMs = usage(s, now);
    s.remaining = (s.remaining ?? 0) + extra * minute;
  } else {
    if (s.mode === "Prepaid" && s.ends <= now) {
      s.usedMs = usage(s, now);
      s.billingStarted = now;
    }
    s.ends = Math.max(s.ends, now) + extra * minute;
  }
  s.plannedMs = (s.plannedMs ?? 0) + extra * minute;
  s.amount = round(s.amount + (hourly(s) * extra) / 60);
  if (s.awaitingCheckout) {
    const station = data.stations.find((station) => station.id === s.station);
    if (station) station.locked = false;
    s.awaitingCheckout = false;
  }
}
export function endSession(
  data: Cafe,
  id: string,
  payload: EndPayload,
  now = Date.now(),
): Invoice {
  const s = managed(data, id);
  if (
    !payments.includes(payload.payment) ||
    !Number.isFinite(payload.discount) ||
    payload.discount < 0 ||
    payload.extra.some(
      (line) =>
        !line.label.trim() || !Number.isFinite(line.amount) || line.amount <= 0,
    )
  )
    throw new Error("Check the payment and charge details.");
  const bill = quote(data, s, payload, now);
  if (payload.coupon.trim() && !bill.couponValid)
    throw new Error("Enter a valid coupon or remove it.");
  const member = data.members.find((m) => m.id === s.member);
  if (payload.payment === "Wallet" && (!member || member.wallet < bill.balance))
    throw new Error(
      member
        ? "This wallet has insufficient funds."
        : "Guest sessions cannot use Wallet.",
    );
  const settlement = [
    ...(bill.credit ? [{ method: "Prepaid credit", amount: bill.credit }] : []),
    ...(bill.balance || !bill.credit
      ? [{ method: payload.payment, amount: bill.balance }]
      : []),
  ];
  const invoice: Invoice = {
    id: "INV-" + crypto.randomUUID().slice(0, 8).toUpperCase(),
    name: member?.name ?? s.member,
    station:
      data.stations.find((station) => station.id === s.station)?.name ??
      s.station,
    lines: bill.lines,
    subtotal: bill.subtotal,
    tax: bill.tax,
    discount: bill.discount,
    total: bill.total,
    payments: settlement,
    time: now,
  };
  if (member) {
    if (payload.payment === "Wallet")
      member.wallet = round(member.wallet - bill.balance);
    member.points += Math.floor(bill.total / 10);
  }
  for (const order of data.orders)
    if (bill.food.some((o) => o.id === order.id)) {
      order.invoiceId = invoice.id;
      order.sessionId = s.id;
    }
  s.usedMs = bill.used;
  s.ends = now;
  s.state = "Ended";
  s.amount = bill.total;
  s.payment = payload.payment;
  s.invoiceId = invoice.id;
  s.remaining = undefined;
  s.awaitingCheckout = false;
  const station = data.stations.find((item) => item.id === s.station);
  if (station) {
    station.status = payload.maintenance ? "Maintenance" : "Available";
    station.locked = false;
    station.notes = payload.maintenance
      ? "Cleaning or maintenance requested at checkout."
      : undefined;
  }
  data.invoices.unshift(invoice);
  return invoice;
}
export function cleanExpired(data: Cafe, now = Date.now()) {
  for (const s of data.sessions) {
    if (
      s.state !== "Active" ||
      s.mode !== "Prepaid" ||
      s.ends > now ||
      s.awaitingCheckout
    )
      continue;
    s.awaitingCheckout = true;
    const station = data.stations.find((item) => item.id === s.station);
    if (station) station.locked = true;
  }
}
