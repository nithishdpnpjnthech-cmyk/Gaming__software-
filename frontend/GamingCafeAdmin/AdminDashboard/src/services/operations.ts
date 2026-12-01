import type { Cafe } from "../types";

export interface Expense {
  id: string;
  time: number;
  category: string;
  description: string;
  amount: number;
}
export interface Shift {
  cashier: string;
  started: number;
  opening: number;
  movements: { time: number; amount: number; note: string }[];
  closed?: { time: number; counted: number; expected: number; note: string };
}
export interface AuditEntry {
  action: string;
  staff: string;
  time: number;
}
export function amount(value: FormDataEntryValue | undefined, minimum = 0) {
  const number = Number(value);
  if (
    value == null ||
    String(value).trim() === "" ||
    !Number.isFinite(number) ||
    number < minimum
  ) {
    throw new Error("Enter a valid amount.");
  }
  return Math.round(number * 100) / 100;
}
export function expectedCash(data: Cafe, shift: Shift) {
  const invoices = data.invoices.filter(
    (invoice) => invoice.time >= shift.started,
  );
  const payments = invoices.flatMap((invoice) => invoice.payments);
  return (
    Math.round(
      100 *
        (shift.opening +
          shift.movements.reduce((sum, movement) => sum + movement.amount, 0) +
          payments
            .filter((payment) => payment.method === "Cash")
            .reduce((sum, payment) => sum + payment.amount, 0)),
    ) / 100
  );
}
export function cafeRevenue(data: Cafe) {
  const invoiceIds = new Set(data.invoices.map((invoice) => invoice.id));
  return (
    data.invoices.reduce((sum, invoice) => sum + invoice.total, 0) +
    data.sessions
      .filter(
        (session) =>
          session.state === "Ended" && !invoiceIds.has(session.invoiceId ?? ""),
      )
      .reduce((sum, session) => sum + session.amount, 0)
  );
}
