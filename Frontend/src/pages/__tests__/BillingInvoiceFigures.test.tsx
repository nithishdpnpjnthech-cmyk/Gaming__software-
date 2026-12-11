// A03.02: what the Billing screen prints for an invoice must match what the server computed: the tax wording follows the
// tax method the invoice was issued with, and a closed (voided or refunded) invoice shows nothing owed.
import { afterEach, beforeEach, describe, expect, it, vi } from 'vitest';
import { cleanup, fireEvent, render, screen, waitFor } from '@testing-library/react';
import { BillingPage } from '../BillingPage';
import { apiClient } from '../../services/api';

vi.mock('../../services/api', () => ({ apiClient: { get: vi.fn(), post: vi.fn() } }));
vi.mock('../../contexts/AuthContext', () => ({
  AuthProvider: ({ children }: { children: React.ReactNode }) => children,
  useAuth: () => ({ user: { id: 'admin-1', username: 'admin', roles: ['ADMIN'] }, isLoading: false }),
}));
vi.mock('../../services/signalr', () => ({
  getSignalRConnection: () => ({ on: vi.fn(), off: vi.fn() }),
  startSignalR: vi.fn().mockResolvedValue(undefined),
  stopSignalR: vi.fn().mockResolvedValue(undefined),
  subscribeSignalRState: () => () => {},
  paymentEvents: ['PaymentConfirmed', 'PaymentFailed', 'RefundConfirmed'],
}));

const invoice = (over: Record<string, unknown>) => ({
  id: 'inv', invoiceNumber: 'INV-1', sessionId: 'ses', customerName: 'Kiran Nair', deviceCode: 'PC-09', createdAtUtc: '2026-12-08T08:00:00Z',
  currency: 'INR', subtotal: 100, discountAmount: 0, taxAmount: 18, taxPercentageSnapshot: 18, totalAmount: 118, paidAmount: 0,
  remainingBalance: 118, invoiceStatus: 'ISSUED', payments: [], ...over,
});

async function open(inv: ReturnType<typeof invoice>) {
  (apiClient.get as any).mockImplementation((url: string) =>
    Promise.resolve({ data: url === `/billing/invoices/${inv.id}` ? inv : [inv] }));
  render(<BillingPage />);
  fireEvent.click(await screen.findByText('Details'));
  await waitFor(() => expect(screen.getByText(/Total: INR/)).toBeInTheDocument());
}

describe('Billing screen figures', () => {
  beforeEach(() => { vi.clearAllMocks(); });
  afterEach(() => cleanup());

  it('says "Tax added" when the invoice was issued with exclusive tax', async () => {
    await open(invoice({ id: 'ex', taxMethod: 'EXCLUSIVE' }));
    expect(screen.getByText(/Tax added: 18\.00 \(18%\)/)).toBeInTheDocument();
    expect(screen.getByText(/Total: INR 118\.00 · Paid: 0\.00 · Balance: 118\.00/)).toBeInTheDocument();
  });

  it.each([['INCLUSIVE'], [undefined]])('says "Tax included" for inclusive tax (%s)', async (taxMethod) => {
    await open(invoice({ id: 'in', taxMethod, totalAmount: 100 }));
    expect(screen.getByText(/Tax included: 18\.00 \(18%\)/)).toBeInTheDocument();
  });

  it.each([['CANCELLED', 0, 0], ['REFUNDED', 0, 0]])('shows nothing owed on a %s invoice', async (status, paid, owed) => {
    await open(invoice({ id: 'closed', invoiceStatus: status, paidAmount: paid, remainingBalance: owed }));
    expect(screen.getByText(new RegExp(`Balance: ${owed.toFixed(2)} · ${status}`))).toBeInTheDocument();
  });
});
