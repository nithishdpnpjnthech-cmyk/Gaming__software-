import type { Cafe, Invoice, Session } from "../types";
import type { PaymentMode } from "../../../shared-ui/src/types";
export const minute = 60000;
export const round = (n: number) =>
  Math.round((n + Number.EPSILON) * 100) / 100;
export const payments: PaymentMode[] = ["Cash", "UPI", "Card", "Wallet"];
export interface EndPayload {
  payment: PaymentMode;
  extra: Invoice["lines"];
  coupon: string;
  discount: number;
  maintenance: boolean;
}
export function usage(s: Session, now = Date.now()) {
  if (s.state === "Ended") return s.usedMs ?? Math.max(0, s.ends - s.started);
  if (s.state === "Paused")
    return s.usedMs ?? Math.max(0, s.ends - s.started - (s.remaining ?? 0));
  return (
    (s.usedMs ?? 0) +
    Math.max(
      0,
      (s.mode === "Prepaid" ? Math.min(now, s.ends) : now) -
        (s.billingStarted ?? s.started),
    )
  );
}
export function hourly(s: Session) {
  return (
    s.rate ??
    round(
      (s.amount * 60) /
        Math.max(1, (s.plannedMs ?? s.ends - s.started) / minute),
    )
  );
}
export function duration(ms: number) {
  const mins = Math.floor(ms / minute);
  const hours = Math.floor(mins / 60);
  return hours
    ? hours + "h " + (mins % 60) + "m"
    : mins + "m " + (Math.floor(ms / 1000) % 60) + "s";
}
export function quote(
  data: Cafe,
  session: Session,
  payload: EndPayload,
  now = Date.now(),
) {
  const used = usage(session, now);
  const rate = hourly(session);
  const sessionCharge = round(((used / minute) * rate) / 60);
  const food = data.orders
    .filter(
      (o) =>
        !o.invoiceId &&
        (o.sessionId === session.id ||
          (o.sessionId === undefined && o.station === session.station)),
    )
    .map((order) => ({
      id: order.id,
      label: order.item,
      amount:
        order.price ?? data.menu.find((m) => m.name === order.item)?.price ?? 0,
    }));
  const lines = [
    { label: session.id, amount: sessionCharge },
    ...food.map(({ label, amount }) => ({ label, amount })),
    ...payload.extra,
  ];
  const subtotal = round(lines.reduce((sum, line) => sum + line.amount, 0));
  const couponValid =
    !!payload.coupon.trim() &&
    payload.coupon.trim().toUpperCase() ===
      data.settings.coupon.trim().toUpperCase();
  const discount = Math.min(
    subtotal,
    round(
      couponValid
        ? (subtotal * data.settings.discount) / 100
        : payload.discount,
    ),
  );
  const tax = round(((subtotal - discount) * data.settings.tax) / 100);
  const total = round(subtotal - discount + tax);
  const credit = session.mode === "Prepaid" ? session.amount : 0;
  return {
    used,
    rate,
    sessionCharge,
    food,
    lines,
    subtotal,
    couponValid,
    discount,
    tax,
    total,
    credit,
    balance: round(total - credit),
  };
}
