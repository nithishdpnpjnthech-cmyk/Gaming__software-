import { describe, it, expect, vi, beforeEach } from 'vitest';
import { render, screen, fireEvent, waitFor } from '@testing-library/react';
import { MemoryRouter } from 'react-router-dom';
import { BillingPage } from '../BillingPage';
import { SessionsPage } from '../SessionsPage';
import { apiClient } from '../../services/api';

vi.mock('../../services/api', () => ({
  apiClient: {
    get: vi.fn(),
    post: vi.fn(),
  },
}));

vi.mock('../../contexts/AuthContext', () => ({
  useAuth: () => ({ user: { id: 'admin-1', username: 'admin', roles: ['ADMIN'] } }),
}));

const hubHandlers = new Map<string, () => void>();
vi.mock('../../services/signalr', () => ({
  getSignalRConnection: () => ({ on: vi.fn((event: string, handler: () => void) => hubHandlers.set(event, handler)), off: vi.fn() }),
  startSignalR: vi.fn().mockResolvedValue(undefined),
  paymentEvents: ['PaymentConfirmed', 'PaymentFailed', 'RefundConfirmed'],
}));

describe('BillingPage & SessionsPage', () => {
  beforeEach(() => {
    vi.clearAllMocks();
    vi.spyOn(window, 'confirm').mockReturnValue(true);
    vi.spyOn(window, 'prompt').mockReturnValue('Customer short on cash');
  });

  it('BillingPage reloads invoices when a payment event arrives', async () => {
    (apiClient.get as any).mockResolvedValue({ data: [] });
    render(<BillingPage />);
    await waitFor(() => expect(apiClient.get).toHaveBeenCalledTimes(1));
    expect([...hubHandlers.keys()]).toEqual(expect.arrayContaining(['PaymentConfirmed', 'PaymentFailed', 'RefundConfirmed']));
    hubHandlers.get('PaymentConfirmed')!();
    await waitFor(() => expect(apiClient.get).toHaveBeenCalledTimes(2), { timeout: 2000 });
  });

  it('BillingPage supports partial cash confirmation and payment failure recording', async () => {
    const invoice = {
      id: 'inv-1',
      invoiceNumber: 'INV-2026-001',
      createdAtUtc: '2026-12-02T00:00:00Z',
      currency: 'INR',
      subtotal: 100,
      discountAmount: 0,
      taxAmount: 0,
      taxPercentageSnapshot: 0,
      totalAmount: 100,
      invoiceStatus: 'ISSUED',
      payments: [],
    };

    (apiClient.get as any).mockImplementation((url: string) => {
      if (url.startsWith('/billing/invoices/inv-1')) return Promise.resolve({ data: invoice });
      return Promise.resolve({ data: [invoice] });
    });
    (apiClient.post as any).mockResolvedValue({ data: {} });

    render(<BillingPage />);

    expect(await screen.findByText('INV-2026-001')).toBeInTheDocument();
    fireEvent.click(screen.getByText('Details'));

    const amountInput = await screen.findByLabelText('Cash payment amount');
    fireEvent.change(amountInput, { target: { value: '40' } });
    fireEvent.click(screen.getByText('Confirm cash received'));

    await waitFor(() => {
      expect(apiClient.post).toHaveBeenCalledWith(
        '/billing/invoices/inv-1/cash-confirmations',
        expect.objectContaining({ amount: 40, allowPartial: true })
      );
    });

    fireEvent.click(screen.getByText('Record payment failure'));
    await waitFor(() => {
      expect(apiClient.post).toHaveBeenCalledWith(
        '/billing/invoices/inv-1/payment-failures',
        expect.objectContaining({ amount: 100, reason: 'Customer short on cash' })
      );
    });
  });

  it('SessionsPage renders approved stations and active sessions', async () => {
    (apiClient.get as any).mockImplementation((url: string) => {
      if (url === '/devices') {
        return Promise.resolve({
          data: [
            {
              id: 'dev-1',
              deviceCode: 'PC-01',
              displayName: 'Station 1',
              registrationStatus: 'APPROVED',
              isOnline: true,
              isMaintenance: false,
            },
          ],
        });
      }
      if (url === '/sessions/active') {
        return Promise.resolve({
          data: [
            {
              id: 'sess-1',
              deviceId: 'dev-1',
              customerName: 'Aarav',
              sessionStatus: 'ACTIVE',
              paymentStatus: 'PENDING',
              allocatedDurationMinutes: 60,
              remainingSeconds: 3500,
              totalAmount: 100,
            },
          ],
        });
      }
      return Promise.resolve({ data: [] });
    });

    render(
      <MemoryRouter>
        <SessionsPage />
      </MemoryRouter>
    );

    expect(await screen.findByText(/Aarav/i)).toBeInTheDocument();
  });
});
