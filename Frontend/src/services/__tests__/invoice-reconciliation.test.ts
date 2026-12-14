// A03.02: the figures the Billing screen, the customer page and the receipt show for an invoice. The invoices below are
// shaped exactly like the Backend's invoice API answers (see Backend InvoiceReconciliationTests, which proves the Backend
// side of the same five states). With the server's own paid and remaining figures, or with only the payment rows, the
// screen must arrive at the same numbers.
import { describe, expect, it } from 'vitest';
import { resolveInvoicePaidAmount, resolveInvoiceRemainingBalance, toInvoiceReceipt } from '../session-billing-api';
import type { InvoiceDetail, InvoicePayment } from '../../types';

const payment = (id: string, amount: number, paymentStatus: string, paymentType = 'SESSION_PAYMENT'): InvoicePayment => ({
  id, amount, paymentStatus, paymentType, paymentMethod: 'CASH', paymentReference: null, paidAt: '2026-12-11T09:00:00Z',
  recordedByUsername: 'cashier',
} as unknown as InvoicePayment);

function invoice(status: string, payments: InvoicePayment[], server: { paid: number; remaining: number }): InvoiceDetail {
  return {
    id: 'inv-1', invoiceNumber: 'INV-2026-0001', sessionId: 'ses-1', subtotal: 150, discountAmount: 0, taxAmount: 22.88,
    taxPercentageSnapshot: 18, totalAmount: 150, paidAmount: server.paid, remainingBalance: server.remaining, currency: 'INR',
    invoiceStatus: status, createdAtUtc: '2026-12-11T08:00:00Z', customerName: 'Reconcile Player', deviceCode: 'PC-01',
    appliedRateName: 'Standard', allocatedDurationMinutes: 60, payments,
  } as InvoiceDetail;
}

// [state, payment rows, what the Backend reports as paid and remaining]
const states: [string, InvoicePayment[], { paid: number; remaining: number }][] = [
  ['ISSUED', [], { paid: 0, remaining: 150 }],
  ['PARTIALLY_PAID', [payment('p1', 60, 'PAID')], { paid: 60, remaining: 90 }],
  ['PAID', [payment('p1', 60, 'PAID'), payment('p2', 90, 'PAID')], { paid: 150, remaining: 0 }],
  ['REFUNDED', [payment('p1', 150, 'PAID'), payment('p2', -150, 'REFUNDED', 'REFUND')], { paid: 0, remaining: 0 }],
  ['CANCELLED', [], { paid: 0, remaining: 0 }],
];

describe('invoice figures: server values and payment-row fallback agree', () => {
  it.each(states)('%s', (status, rows, server) => {
    const withServerFigures = invoice(status, rows, server);
    const rowsOnly = { ...withServerFigures, paidAmount: undefined, remainingBalance: undefined } as InvoiceDetail;

    for (const shown of [withServerFigures, rowsOnly]) {
      expect(resolveInvoicePaidAmount(shown)).toBe(server.paid);
      expect(resolveInvoiceRemainingBalance(shown)).toBe(server.remaining);
    }
  });

  it.each(states)('%s: the receipt shows the same total, paid and balance', (status, rows, server) => {
    const receipt = toInvoiceReceipt(invoice(status, rows, server));
    expect(receipt.total).toBe(150);
    expect(receipt.paidAmount).toBe(server.paid);
    expect(receipt.remainingBalance).toBe(server.remaining);
    expect(receipt.invoiceStatus).toBe(status);
  });

  it('never reports a negative balance or an overpayment as money owed', () => {
    const overpaid = invoice('PAID', [payment('p1', 160, 'PAID')], { paid: 160, remaining: 0 });
    expect(resolveInvoiceRemainingBalance({ ...overpaid, remainingBalance: undefined })).toBe(0);
  });

  it('ignores failed and pending payment rows', () => {
    const rows = [payment('p1', 50, 'PAID'), payment('p2', 100, 'FAILED'), payment('p3', 100, 'PENDING')];
    const partial = { ...invoice('PARTIALLY_PAID', rows, { paid: 50, remaining: 100 }), paidAmount: undefined, remainingBalance: undefined } as InvoiceDetail;
    expect(resolveInvoicePaidAmount(partial)).toBe(50);
    expect(resolveInvoiceRemainingBalance(partial)).toBe(100);
  });
});

describe('legacy discount rows', () => {
  // A negative PAID adjustment is a discount from before discounts had their own field: it lowers what is owed and is
  // not money collected. 100 owed, 20 legacy discount, 60 collected -> paid 60, remaining 20 (never "paid 40").
  const rows = [payment('d1', -20, 'PAID', 'ADJUSTMENT'), payment('p1', 60, 'PAID')];
  const legacy = { ...invoice('PARTIALLY_PAID', rows, { paid: 60, remaining: 20 }), totalAmount: 100, subtotal: 100 };

  it('is not counted as money collected and lowers the balance, with or without the server figures', () => {
    const rowsOnly = { ...legacy, paidAmount: undefined, remainingBalance: undefined } as InvoiceDetail;
    for (const shown of [legacy, rowsOnly]) {
      expect(resolveInvoicePaidAmount(shown)).toBe(60);
      expect(resolveInvoiceRemainingBalance(shown)).toBe(20);
    }
  });

  it('settles at zero once the discounted amount is collected', () => {
    const settled = { ...legacy, paidAmount: undefined, remainingBalance: undefined, payments: [rows[0], payment('p1', 80, 'PAID')] } as InvoiceDetail;
    expect(resolveInvoicePaidAmount(settled)).toBe(80);
    expect(resolveInvoiceRemainingBalance(settled)).toBe(0);
  });

  it('does not treat a negative row that is not a PAID adjustment as a discount', () => {
    const refundOnly = { ...legacy, paidAmount: undefined, remainingBalance: undefined, payments: [payment('p1', 100, 'PAID'), payment('r1', -30, 'REFUNDED', 'REFUND')] } as InvoiceDetail;
    expect(resolveInvoicePaidAmount(refundOnly)).toBe(70);
    expect(resolveInvoiceRemainingBalance(refundOnly)).toBe(30);
  });
});

describe('invoice tax wording', () => {
  const base = invoice('PAID', [payment('p1', 118, 'PAID')], { paid: 118, remaining: 0 });

  it('says tax is added when the invoice was issued with exclusive tax, and included otherwise', () => {
    const exclusive = toInvoiceReceipt({ ...base, subtotal: 100, taxAmount: 18, totalAmount: 118, taxMethod: 'EXCLUSIVE' });
    expect(exclusive.taxPolicy).toBe('Tax added (18%)');
    expect(toInvoiceReceipt({ ...base, taxMethod: 'INCLUSIVE' }).taxPolicy).toBe('Tax inclusive (18%)');
    // Servers (and older invoices) that do not say are treated as inclusive, as the Backend does.
    expect(toInvoiceReceipt({ ...base, taxMethod: undefined }).taxPolicy).toBe('Tax inclusive (18%)');
  });
});
