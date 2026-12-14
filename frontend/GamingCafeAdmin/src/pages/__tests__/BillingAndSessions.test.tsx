import { describe, it, expect, vi, beforeEach, afterEach } from 'vitest';
import { render, screen, fireEvent, waitFor, within, act, cleanup } from '@testing-library/react';
import { MemoryRouter } from 'react-router-dom';
import { QueryClient, QueryClientProvider } from '@tanstack/react-query';
import { App } from '../../../AdminDashboard/src/App';
import { useAuth as useShellAuth } from '../../../shared-ui/src/store';
import { BillingPage } from '../BillingPage';
import { SessionsPage } from '../SessionsPage';
import { apiClient } from '../../services/api';
import { AxiosError } from 'axios';

vi.mock('../../../shared-ui/src/BrandLogo', () => ({ BrandLogo: () => null }));

vi.mock('../../services/api', () => ({
  apiClient: {
    get: vi.fn(),
    post: vi.fn(),
  },
}));

let roles = ['ADMIN'];
vi.mock('../../contexts/AuthContext', () => ({
  AuthProvider: ({ children }: { children: React.ReactNode }) => children,
  useAuth: () => ({ user: { id: 'admin-1', username: 'admin', roles }, isLoading: false }),
}));

const hubHandlers = new Map<string, (payload?: unknown) => void>();
vi.mock('../../services/signalr', () => ({
  getSignalRConnection: () => ({ on: vi.fn((event: string, handler: (payload?: unknown) => void) => hubHandlers.set(event, handler)), off: vi.fn() }),
  startSignalR: vi.fn().mockResolvedValue(undefined),
  stopSignalR: vi.fn().mockResolvedValue(undefined),
  subscribeSignalRState: () => () => {},
  paymentEvents: ['PaymentConfirmed', 'PaymentFailed', 'RefundConfirmed'],
}));

describe('BillingPage', () => {
  beforeEach(() => {
    vi.clearAllMocks();
    roles = ['ADMIN'];
    vi.spyOn(window, 'confirm').mockReturnValue(true);
    vi.spyOn(window, 'prompt').mockReturnValue('Customer short on cash');
  });

  afterEach(() => {
    cleanup();
    vi.restoreAllMocks();
  });

  it('distinguishes unavailable invoice and payment lists from successful empty results', async () => {
    vi.mocked(apiClient.get).mockImplementation(async (url) => {
      if (url === '/billing/invoices') throw new Error('Invoice service offline');
      return { data: null };
    });
    render(<BillingPage />);
    expect(await screen.findByText(/Invoices unavailable/)).toHaveAttribute('role', 'alert');
    expect(screen.queryByText('No invoices found.')).toBeNull();
    fireEvent.click(screen.getByRole('button', { name: 'Payment history' }));
    expect(await screen.findByText(/Payment history unavailable/)).toHaveAttribute('role', 'alert');
    expect(screen.queryByText('No payments found.')).toBeNull();
    expect(screen.queryByText(/Invoices unavailable/)).toBeNull();
  });

  it('reports an unavailable invoice wallet and disables wallet debit', async () => {
    const invoice = { id: 'inv-1', customerId: 'cust-1', invoiceNumber: 'INV-1', invoiceStatus: 'ISSUED',
      createdAtUtc: '2026-12-09T00:00:00Z', currency: 'INR', subtotal: 40, discountAmount: 0, taxAmount: 0, totalAmount: 40, payments: [] };
    vi.mocked(apiClient.get).mockImplementation(async (url) => {
      if (url.endsWith('/wallet')) throw new Error('Wallet is offline');
      return { data: url.endsWith('/inv-1') ? invoice : [invoice] };
    });
    render(<BillingPage />);
    fireEvent.click(await screen.findByRole('button', { name: 'Details' }));
    expect(await screen.findByText(/Wallet unavailable.*Wallet is offline/)).toBeVisible();
    expect(screen.getByRole('button', { name: /Pay with Prepaid Wallet/ })).toBeDisabled();
    expect(screen.getByRole('button', { name: /Confirm cash received/ })).toBeEnabled();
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

  it('BillingPage filters invoices, loads payment history tab, and restricts void/refund to ADMIN/SUPER_ADMIN', async () => {
    const issuedInv = {
      id: 'inv-issued',
      invoiceNumber: 'INV-2026-200',
      sessionId: 'sess-200',
      customerName: 'Kiran Nair',
      deviceCode: 'PC-09',
      createdAtUtc: '2026-12-08T08:00:00Z',
      currency: 'INR',
      subtotal: 120,
      discountAmount: 0,
      taxAmount: 18.31,
      taxPercentageSnapshot: 18,
      totalAmount: 120,
      paidAmount: 0,
      remainingBalance: 120,
      invoiceStatus: 'ISSUED',
      payments: [],
    };
    const paymentRow = {
      id: 'pay-200',
      invoiceId: issuedInv.id,
      invoiceNumber: 'INV-2026-200',
      sessionId: 'sess-200',
      customerName: 'Kiran Nair',
      deviceCode: 'PC-09',
      paymentType: 'ADJUSTMENT',
      paymentMethod: 'CASH',
      paymentReference: 'RCPT-200',
      amount: 120,
      currency: 'INR',
      paymentStatus: 'PAID',
      recordedByUsername: 'admin',
      paidAt: '2026-12-08T08:05:00Z',
      createdAt: '2026-12-08T08:05:00Z',
    };

    (apiClient.get as any).mockImplementation((url: string) => {
      if (url === '/billing/invoices/payments') return Promise.resolve({ data: [paymentRow] });
      if (url === `/billing/invoices/${issuedInv.id}`) return Promise.resolve({ data: issuedInv });
      return Promise.resolve({ data: [issuedInv] });
    });
    (apiClient.post as any).mockResolvedValue({ data: { ...issuedInv, invoiceStatus: 'CANCELLED' } });

    roles = ['STAFF'];
    const { unmount } = render(<BillingPage />);
    expect(await screen.findByText('INV-2026-200')).toBeInTheDocument();
    fireEvent.click(screen.getByText('Details'));
    await waitFor(() => expect(screen.getByText(/Total: INR 120.00/)).toBeInTheDocument());
    expect(screen.queryByRole('button', { name: 'Void invoice' })).not.toBeInTheDocument();

    fireEvent.click(screen.getByRole('button', { name: 'Payment history' }));
    expect(await screen.findByText('RCPT-200')).toBeInTheDocument();
    expect(apiClient.get).toHaveBeenCalledWith('/billing/invoices/payments', expect.any(Object));
    unmount();

    roles = ['ADMIN'];
    render(<BillingPage />);
    expect(await screen.findByText('INV-2026-200')).toBeInTheDocument();
    fireEvent.change(screen.getByLabelText('Invoice status'), { target: { value: 'ISSUED' } });
    fireEvent.click(screen.getByRole('button', { name: 'Apply filters' }));
    await waitFor(() => expect(apiClient.get).toHaveBeenCalledWith(
      '/billing/invoices',
      expect.objectContaining({ params: expect.objectContaining({ status: 'ISSUED' }) }),
    ));

    fireEvent.click(screen.getByText('Details'));
    const voidInput = await screen.findByLabelText('Void reason');
    fireEvent.change(voidInput, { target: { value: 'Duplicate booking' } });
    fireEvent.click(screen.getByRole('button', { name: 'Void invoice' }));
    await waitFor(() => expect(apiClient.post).toHaveBeenCalledWith(
      `/billing/invoices/${issuedInv.id}/void`,
      { reason: 'Duplicate booking' },
    ));
  });

  it('BillingPage opens persisted partial/full receipt dialog and triggers browser print', async () => {
    const printSpy = vi.spyOn(window, 'print').mockImplementation(() => {});
    const partialInv = {
      id: 'inv-rcpt',
      invoiceNumber: 'INV-2026-305',
      sessionId: 'sess-305',
      customerName: 'Vikram Singh',
      customerPhone: '9876509999',
      deviceCode: 'PC-11',
      deviceDisplayName: 'Station 11',
      appliedRateName: 'Pro Hourly',
      allocatedDurationMinutes: 60,
      createdAtUtc: '2026-12-08T09:00:00Z',
      currency: 'INR',
      subtotal: 150,
      discountAmount: 10,
      taxAmount: 21.36,
      taxPercentageSnapshot: 18,
      totalAmount: 140,
      paidAmount: 60,
      remainingBalance: 80,
      invoiceStatus: 'PARTIALLY_PAID',
      payments: [
        { id: 'p-1', paymentType: 'ADJUSTMENT', paymentMethod: 'CASH', paymentStatus: 'PAID', paymentReference: 'CASH-305-A', amount: 60, paidAt: '2026-12-08T09:05:00Z' },
      ],
    };
    const paidInv = {
      ...partialInv,
      paidAmount: 140,
      remainingBalance: 0,
      invoiceStatus: 'PAID',
      payments: [
        { id: 'p-2', paymentType: 'ADJUSTMENT', paymentMethod: 'CASH', paymentStatus: 'PAID', paymentReference: 'CASH-305-B', amount: 80, paidAt: '2026-12-08T09:20:00Z' },
        ...partialInv.payments,
      ],
    };

    let currentInv = partialInv;
    (apiClient.get as any).mockImplementation((url: string) => {
      if (url === `/billing/invoices/${partialInv.id}`) return Promise.resolve({ data: currentInv });
      return Promise.resolve({ data: [currentInv] });
    });

    render(<BillingPage />);
    expect(await screen.findByText('INV-2026-305')).toBeInTheDocument();
    fireEvent.click(screen.getByText('Details'));
    fireEvent.click(await screen.findByRole('button', { name: 'View / Print Receipt' }));

    const dialog = await screen.findByRole('dialog');
    expect(within(dialog).getByRole('heading', { name: /INV-2026-305/ })).toBeVisible();
    expect(within(dialog).getByText(/Vikram Singh · 9876509999 · Station 11/)).toBeVisible();
    expect(within(dialog).getByText(/Session: sess-305/)).toBeVisible();
    expect(within(dialog).getByText(/Tax \(Tax inclusive \(18%\)\)/)).toBeVisible();
    expect(within(dialog).getByText('Amount Paid')).toBeVisible();
    expect(within(dialog).getByText(/CASH \(PAID · Ref: CASH-305-A\)/)).toBeVisible();
    expect(within(dialog).getByText(/Remaining Balance Due/)).toBeVisible();

    fireEvent.click(within(dialog).getByRole('button', { name: 'Print' }));
    expect(printSpy).toHaveBeenCalledTimes(1);

    fireEvent.click(within(dialog).getByRole('button', { name: 'Skip' }));
    currentInv = paidInv;
    fireEvent.click(screen.getByText('Details'));
    await waitFor(() => expect(screen.getByText(/Paid: 140\.00 · Balance: 0\.00/)).toBeVisible());
    fireEvent.click(screen.getByRole('button', { name: 'View / Print Receipt' }));

    const paidDialog = await screen.findByRole('dialog');
    expect(within(paidDialog).getByText('Outstanding Balance')).toBeVisible();
    expect(within(paidDialog).getByText(/CASH \(PAID · Ref: CASH-305-B\)/)).toBeVisible();
  });

  it('BillingPage persists cash reference, distinguishes network/auth/conflict errors, and skips fake success on failure', async () => {
    const inv = {
      id: 'inv-err',
      invoiceNumber: 'INV-2026-409',
      sessionId: 'sess-409',
      customerName: 'Neha Rao',
      createdAtUtc: '2026-12-08T10:00:00Z',
      currency: 'INR',
      subtotal: 100,
      discountAmount: 0,
      taxAmount: 15.25,
      taxPercentageSnapshot: 18,
      totalAmount: 100,
      paidAmount: 0,
      remainingBalance: 100,
      invoiceStatus: 'ISSUED',
      payments: [],
    };
    const paidInv = {
      ...inv,
      paidAmount: 100,
      remainingBalance: 0,
      invoiceStatus: 'PAID',
      payments: [{ id: 'p-409', paymentType: 'ADJUSTMENT', paymentMethod: 'CASH', paymentStatus: 'PAID', paymentReference: 'RCPT-409', amount: 100, paidAt: '2026-12-08T10:05:00Z' }],
    };

    let settled = false;
    (apiClient.get as any).mockImplementation((url: string) => {
      if (url === `/billing/invoices/${inv.id}`) return Promise.resolve({ data: settled ? paidInv : inv });
      return Promise.resolve({ data: [settled ? paidInv : inv] });
    });

    const netErr = new AxiosError('Network Error');
    (apiClient.post as any).mockRejectedValueOnce(netErr);

    render(<BillingPage />);
    expect(await screen.findByText('INV-2026-409')).toBeInTheDocument();
    fireEvent.click(screen.getByText('Details'));

    const refInput = await screen.findByLabelText('Cash payment reference');
    fireEvent.change(refInput, { target: { value: 'RCPT-409' } });
    fireEvent.click(screen.getByText('Confirm cash received'));

    expect(await screen.findByRole('alert')).toHaveTextContent("Can't reach the server");
    expect(screen.queryByText('Cash payment confirmed.')).not.toBeInTheDocument();

    // Retry reuses the same idempotency key and forwards reference
    const firstKey = (apiClient.post as any).mock.calls[0][1].idempotencyKey;
    settled = true;
    (apiClient.post as any).mockResolvedValueOnce({ data: { id: 'p-409' } });
    fireEvent.click(screen.getByText('Confirm cash received'));

    await waitFor(() => expect(apiClient.post).toHaveBeenLastCalledWith(
      `/billing/invoices/${inv.id}/cash-confirmations`,
      { amount: 100, idempotencyKey: firstKey, allowPartial: false, reference: 'RCPT-409' },
    ));
    expect(await screen.findByRole('status')).toHaveTextContent('Cash payment confirmed.');
  });

  it('BillingPage supports prepaid wallet debit and wallet refund for registered customer invoices', async () => {
    const walletInvoice = {
      id: 'inv-wlt-1',
      sessionId: 'sess-wlt-1',
      invoiceNumber: 'INV-2026-WLT',
      customerId: 'cust-1',
      customerName: 'Alice Gamer',
      createdAtUtc: '2026-12-09T00:00:00Z',
      currency: 'INR',
      subtotal: 120,
      discountAmount: 0,
      taxAmount: 0,
      totalAmount: 120,
      paidAmount: 0,
      remainingBalance: 120,
      invoiceStatus: 'ISSUED',
      payments: [],
    };
    const paidWalletInvoice = {
      ...walletInvoice,
      paidAmount: 120,
      remainingBalance: 0,
      invoiceStatus: 'PAID',
      payments: [
        {
          id: 'pay-wlt-1',
          paymentType: 'INITIAL_PAYMENT',
          paymentMethod: 'WALLET',
          paymentStatus: 'PAID',
          amount: 120,
          paymentReference: 'WLT-REF-1',
          paidAt: '2026-12-09T01:00:00Z',
        },
      ],
    };

    let paid = false;
    (apiClient.get as any).mockImplementation((url: string) => {
      if (url === '/billing/invoices/inv-wlt-1') return Promise.resolve({ data: paid ? paidWalletInvoice : walletInvoice });
      if (url === '/customers/cust-1/wallet') {
        return Promise.resolve({
          data: {
            provisioned: true,
            walletId: 'wal-1',
            customerId: 'cust-1',
            customerCode: 'CUST-1',
            customerName: 'Alice Gamer',
            customerIsActive: true,
            currency: 'INR',
            balance: paid ? 180 : 300,
            status: 'ACTIVE',
          },
        });
      }
      return Promise.resolve({ data: [paid ? paidWalletInvoice : walletInvoice] });
    });
    (apiClient.post as any).mockImplementation((url: string) => {
      if (url.endsWith('/wallet-debits')) {
        paid = true;
        return Promise.resolve({
          data: {
            wallet: { provisioned: true, walletId: 'wal-1', customerId: 'cust-1', customerCode: 'CUST-1', customerName: 'Alice Gamer', customerIsActive: true, currency: 'INR', balance: 180, status: 'ACTIVE' },
          },
        });
      }
      return Promise.resolve({
        data: {
          wallet: { provisioned: true, walletId: 'wal-1', customerId: 'cust-1', customerCode: 'CUST-1', customerName: 'Alice Gamer', customerIsActive: true, currency: 'INR', balance: 300, status: 'ACTIVE' },
        },
      });
    });

    render(<BillingPage />);
    expect(await screen.findByText('INV-2026-WLT')).toBeInTheDocument();
    fireEvent.click(screen.getByText('Details'));

    const walletBtn = await screen.findByRole('button', { name: /Pay with Prepaid Wallet/i });
    fireEvent.click(walletBtn);
    await waitFor(() =>
      expect(apiClient.post).toHaveBeenCalledWith(
        '/billing/invoices/inv-wlt-1/wallet-debits',
        expect.objectContaining({ amount: 120, allowPartial: false }),
      )
    );

    const refundBtn = await screen.findByRole('button', { name: 'Refund to Prepaid Wallet' });
    fireEvent.change(screen.getByLabelText('Wallet refund reason'), { target: { value: 'Session cancelled early' } });
    fireEvent.click(refundBtn);
    await waitFor(() =>
      expect(apiClient.post).toHaveBeenCalledWith(
        '/billing/invoices/inv-wlt-1/wallet-refunds',
        expect.objectContaining({ amount: 120, reason: 'Session cancelled early' }),
      )
    );
  });

});

const station = { id: 'dev-1', deviceCode: 'PC-01', displayName: 'Station 1', registrationStatus: 'APPROVED', isOnline: true, isMaintenance: false };
const spare = { ...station, id: 'dev-2', deviceCode: 'PC-02', displayName: 'Station 2' };
const activeSession = {
  id: 'sess-1', deviceId: station.id, deviceCode: station.deviceCode, deviceDisplayName: station.displayName,
  customerName: 'Aarav', sessionStatus: 'ACTIVE', paymentStatus: 'PARTIALLY_PAID',
  allocatedDurationMinutes: 60, remainingSeconds: 3500, totalAmount: 100, endTimeUtc: new Date(Date.now() + 3_500_000).toISOString(),
};
const extension = {
  id: 'ext-1', deviceCode: station.deviceCode, customerName: 'Aarav', requestedDurationMinutes: 30, calculatedAmount: 50,
};
const selectedCustomer = { id: 'customer-1', name: 'Anika Rao', phone: '9876543210' };

function renderSessions({ app = false, customer = false, path = '/sessions/manage' } = {}) {
  const client = new QueryClient({ defaultOptions: { queries: { retry: false } } });
  render(
    <QueryClientProvider client={client}>
      <MemoryRouter initialEntries={[customer ? { pathname: path, state: { customer: selectedCustomer } } : path]}>
        {app ? <App /> : <SessionsPage />}
      </MemoryRouter>
    </QueryClientProvider>,
  );
  return client;
}

describe('Session Manager', () => {
  let responses: Record<string, unknown>;

  beforeEach(() => {
    vi.resetAllMocks();
    hubHandlers.clear();
    roles = ['ADMIN'];
    responses = {
      '/devices': [station, spare], '/sessions/active': [activeSession], '/sessions/packages': [],
      [`/devices/${spare.id}`]: spare, [`/devices/${station.id}`]: station,
      '/sessions/extension-requests/pending': [extension], '/sessions/calculate-price': { totalAmount: 50, quoteReference: 'GCMS-Q.fixture' },
    };
    vi.mocked(apiClient.get).mockImplementation(async (path: string) => {
      const current = Array.isArray(responses['/sessions/active']) ? responses['/sessions/active'] as Array<typeof activeSession> : [];
      const data = path in responses ? responses[path] :
        current.find(session => path === '/sessions/' + session.id) ?? [];
      if (data instanceof Error) throw data;
      return { data };
    });
    vi.spyOn(window, 'confirm').mockReturnValue(true);
  });

  afterEach(() => {
    cleanup();
    vi.useRealTimers();
    useShellAuth.getState().signOut();
    localStorage.removeItem('gcms_token');
    vi.restoreAllMocks();
  });

  it('loads a direct visit despite a failed cafe snapshot and shows only Session Manager for sessions in Operations', async () => {
    localStorage.setItem('gcms_token', 'test-token');
    useShellAuth.getState().signIn('admin', 'Manager');
    responses['/dashboard'] = new Error('Dashboard offline');
    const client = renderSessions({ app: true });
    expect(await screen.findByRole('heading', { name: 'Session Manager' })).toBeInTheDocument();
    expect(await screen.findByText('Payment status: PARTIALLY PAID')).toBeInTheDocument();
    expect(screen.getByText(/Total:.*100/)).toBeInTheDocument();
    expect(screen.queryByText(/\| Paid:/)).not.toBeInTheDocument();
    const navigation = within(screen.getByRole('navigation', { name: 'Main navigation' }));
    const operations = within(navigation.getByText('Operations', { exact: true }).parentElement!);
    expect(operations.getByRole('link', { name: 'Session manager' })).toHaveAttribute('href', '/sessions/manage');
    expect(operations.queryByRole('link', { name: 'Sessions' })).not.toBeInTheDocument();
    await waitFor(() => expect(client.getQueryCache().find({ queryKey: ['cafe'], exact: false })?.state.status).toBe('error'));
    expect(screen.getByRole('heading', { name: 'Session Manager' })).toBeInTheDocument();
    expect(apiClient.get).toHaveBeenCalledWith('/sessions/active');
  });

  it('preserves the selected customer and prevents duplicate Start form submissions', async () => {
    let finish!: () => void;
    vi.mocked(apiClient.post).mockImplementation(() => new Promise(resolve => { finish = () => resolve({ data: {} }); }));
    renderSessions({ customer: true });
    fireEvent.click(await screen.findByRole('button', { name: 'Start Session' }));
    expect(screen.getByText(/Customer profile.*Anika Rao/)).toBeVisible();
    const confirmStart = await screen.findByRole('button', { name: 'Confirm & Start Session' });
    await waitFor(() => expect(confirmStart).toBeEnabled());
    const form = confirmStart.closest('form')!;
    fireEvent.submit(form);
    fireEvent.submit(form);
    await waitFor(() => expect(apiClient.post).toHaveBeenCalledTimes(1));
    expect(apiClient.post).toHaveBeenCalledWith('/sessions/start', expect.objectContaining({
      deviceId: spare.id, customerId: selectedCustomer.id, customerName: selectedCustomer.name, customerPhone: selectedCustomer.phone,
    }));
    await act(async () => { finish(); });
    await waitFor(() => expect(confirmStart).not.toBeInTheDocument());
  });

  it.each(['PENDING', 'DISPATCHED', 'SCHEDULED'])('blocks Start when the server reports %s power work', async commandStatus => {
    responses[`/devices/commands/${spare.id}`] = [{ deviceId: spare.id, commandType: 'RESTART', commandStatus }];
    renderSessions();
    fireEvent.click(await screen.findByRole('button', { name: 'Start Session' }));
    expect(await screen.findByText(new RegExp(`RESTART command is ${commandStatus}`))).toBeVisible();
    expect(screen.getByRole('button', { name: 'Confirm & Start Session' })).toBeDisabled();
    expect(apiClient.post).not.toHaveBeenCalled();
  });

  it.each([null, new Error('Command history failed')])('blocks Start when reservation state is unavailable', async history => {
    responses[`/devices/commands/${spare.id}`] = history;
    renderSessions();
    fireEvent.click(await screen.findByRole('button', { name: 'Start Session' }));
    expect(await screen.findByText(/Start eligibility could not be verified/)).toBeVisible();
    expect(screen.getByRole('button', { name: 'Confirm & Start Session' })).toBeDisabled();
    expect(apiClient.post).not.toHaveBeenCalled();
  });

  it('disables the Start confirmation when verification becomes stale', async () => {
    vi.useFakeTimers();
    const advance = (ms: number) => act(async () => { await vi.advanceTimersByTimeAsync(ms); });
    const get = vi.mocked(apiClient.get).getMockImplementation()!;
    let holdRefresh = false;
    let finishRefresh!: () => void;
    vi.mocked(apiClient.get).mockImplementation((path, options) => path === `/devices/commands/${spare.id}` && holdRefresh
      ? new Promise(resolve => { finishRefresh = () => resolve({ data: [] }); }) : get(path, options));
    renderSessions({ customer: true });
    await advance(10);
    fireEvent.click(screen.getByRole('button', { name: 'Start Session' }));
    await advance(10);
    const confirmStart = screen.getByRole('button', { name: 'Confirm & Start Session' });
    expect(confirmStart).toBeEnabled();
    holdRefresh = true;
    await advance(12_100);
    expect(confirmStart).toBeDisabled();
    expect(screen.getByText(/Checking device, session, and power command state/)).toBeVisible();
    await act(async () => { finishRefresh(); });
    expect(apiClient.post).not.toHaveBeenCalled();
  });

  it('handles a power reservation winning the race after the Start preflight', async () => {
    const reason = 'A disruptive power command is reserved for this PC; wait for its terminal outcome before starting a session.';
    const conflict = new AxiosError('Request failed');
    Object.assign(conflict, { response: { status: 400, data: { message: reason } } });
    vi.mocked(apiClient.post).mockRejectedValueOnce(conflict);
    renderSessions({ customer: true });
    fireEvent.click(await screen.findByRole('button', { name: 'Start Session' }));
    const confirmStart = screen.getByRole('button', { name: 'Confirm & Start Session' });
    await waitFor(() => expect(confirmStart).toBeEnabled());
    fireEvent.click(confirmStart);
    expect(await screen.findByRole('alert')).toHaveTextContent(reason);
    expect(confirmStart).toBeInTheDocument();
    expect(screen.getByText('Aarav')).toBeInTheDocument();
    expect(apiClient.post).toHaveBeenCalledTimes(1);
  });

  it('rechecks Start eligibility at confirmation and skips the POST if a power reservation appeared', async () => {
    renderSessions({ customer: true });
    fireEvent.click(await screen.findByRole('button', { name: 'Start Session' }));
    const confirmStart = screen.getByRole('button', { name: 'Confirm & Start Session' });
    await waitFor(() => expect(confirmStart).toBeEnabled());
    responses[`/devices/commands/${spare.id}`] = [{ deviceId: spare.id, commandType: 'SHUTDOWN', commandStatus: 'SCHEDULED' }];
    fireEvent.click(confirmStart);
    expect(await screen.findByRole('alert')).toHaveTextContent('SHUTDOWN command is SCHEDULED');
    expect(confirmStart).toBeDisabled();
    expect(apiClient.post).not.toHaveBeenCalled();
  });

  it('shows the actual active session ID and timestamps returned by the API', async () => {
    const started = '2026-12-07T10:00:00Z';
    const session = { ...activeSession, startTimeUtc: started };
    responses['/sessions/active'] = [session];
    const format = new Intl.DateTimeFormat(undefined, { dateStyle: 'medium', timeStyle: 'medium' });
    renderSessions();
    expect(await screen.findByText(session.id)).toBeVisible();
    expect(screen.getByText(format.format(new Date(started)))).toBeVisible();
    expect(screen.getByText(format.format(new Date(session.endTimeUtc)))).toBeVisible();
    expect(screen.getByText(session.customerName)).toBeVisible();
    expect(screen.getByText('PARTIALLY PAID', { exact: false })).toBeVisible();
  });

  it('keeps active sessions visible through supporting failures and retries the failed request', async () => {
    responses['/sessions/packages'] = new Error('Pricing packages unavailable');
    responses['/sessions/extension-requests/pending'] = new Error('Extensions unavailable');
    renderSessions();
    expect(screen.getByRole('status')).toHaveTextContent('Loading stations and active sessions');
    expect(await screen.findByText('Payment status: PARTIALLY PAID')).toBeVisible();
    expect(await screen.findByText(/Session packages could not be loaded/)).toBeVisible();
    const retry = await screen.findByRole('button', { name: 'Retry extension requests' });
    responses['/sessions/extension-requests/pending'] = [extension];
    fireEvent.click(retry);
    expect(await screen.findByRole('button', { name: 'Approve & Extend' })).toBeVisible();
    expect(screen.queryByRole('button', { name: 'Retry extension requests' })).not.toBeInTheDocument();
  });

  it('reports active-session errors and enables Start only after a successful empty response', async () => {
    responses['/sessions/active'] = new Error('Active sessions unavailable');
    responses['/devices'] = [station];
    renderSessions();
    const retry = await screen.findByRole('button', { name: 'Retry active sessions' });
    expect(screen.getByRole('button', { name: 'Start Session' })).toBeDisabled();
    responses['/sessions/active'] = [];
    fireEvent.click(retry);
    expect(await screen.findByText('No active sessions.')).toBeVisible();
    expect(screen.getByRole('button', { name: 'Start Session' })).toBeEnabled();
  });

  it('lets Staff manage active sessions and hides Start and extension review', async () => {
    roles = ['STAFF'];
    responses['/sessions/active'] = [activeSession, { ...activeSession, id: 'sess-2', deviceId: spare.id, sessionStatus: 'PAUSED' }];
    responses['/devices'] = [station, spare, { ...spare, id: 'dev-3' }];
    renderSessions();
    expect(await screen.findByRole('button', { name: 'Pause' })).toBeEnabled();
    expect(screen.getByRole('button', { name: 'Resume' })).toBeEnabled();
    expect(screen.getAllByRole('button', { name: 'Extend' })).toHaveLength(2);
    expect(screen.getAllByRole('button', { name: 'End' })).toHaveLength(2);
    expect(await screen.findByText(/Pending Customer Extension Requests/)).toBeVisible();
    expect(screen.queryByRole('button', { name: 'Approve & Extend' })).not.toBeInTheDocument();
    expect(screen.queryByRole('button', { name: 'Reject' })).not.toBeInTheDocument();
    expect(screen.queryByRole('button', { name: 'Start Session' })).not.toBeInTheDocument();
  });

  it.each(['ADMIN', 'SUPER_ADMIN'])('allows %s to start and review, and blocks disallowed stations', async role => {
    roles = [role];
    responses['/devices'] = [station, spare,
      { ...spare, id: 'maintenance', displayName: 'Maintenance PC', isMaintenance: true },
      { ...spare, id: 'offline', displayName: 'Offline PC', isOnline: false },
      { ...spare, id: 'pending', displayName: 'Pending PC', registrationStatus: 'PENDING' },
    ];
    renderSessions();
    expect(await screen.findByRole('button', { name: 'Approve & Extend' })).toBeEnabled();
    await screen.findByText('Maintenance PC');
    await waitFor(() => {
      const starts = screen.getAllByRole('button', { name: 'Start Session' });
      expect(starts).toHaveLength(3);
      expect(starts.filter(button => !(button as HTMLButtonElement).disabled)).toHaveLength(1);
    });
    expect(screen.queryByText('Pending PC')).not.toBeInTheDocument();
    const maintenanceCard = screen.getByText('Maintenance PC').closest('.shadow-xl') as HTMLElement;
    expect(within(maintenanceCard).getByRole('button', { name: 'Start Session' })).toBeDisabled();
  });

  it.each([
    ['Pause', '/sessions/sess-1/pause'], ['Resume', '/sessions/sess-1/resume'], ['End', '/sessions/sess-1/end'],
    ['Extend', '/sessions/sess-1/extend'], ['Approve & Extend', '/sessions/extension-requests/ext-1/review'],
    ['Reject', '/sessions/extension-requests/ext-1/review'],
  ])('guards duplicate %s submissions and refreshes sessions on success', async (action, endpoint) => {
    if (action === 'Resume') responses['/sessions/active'] = [{ ...activeSession, sessionStatus: 'PAUSED' }];
    let finish!: () => void;
    vi.mocked(apiClient.post).mockImplementation(() => new Promise(resolve => { finish = () => resolve({ data: {} }); }));
    renderSessions();
    const button = await screen.findByRole('button', { name: action });
    fireEvent.click(button);
    if (action === 'Extend') {
      const confirmExtend = screen.getByRole('button', { name: 'Confirm & Extend' });
      await waitFor(() => expect(confirmExtend).toBeEnabled());
      fireEvent.submit(confirmExtend.closest('form')!);
      fireEvent.submit(confirmExtend.closest('form')!);
    } else {
      fireEvent.click(button);
      expect(button).toBeDisabled();
    }
    await waitFor(() => expect(apiClient.post).toHaveBeenCalledTimes(1));
    expect(vi.mocked(apiClient.post).mock.calls[0][0]).toBe(endpoint);
    if (action === 'Extend') expect(apiClient.post).toHaveBeenCalledWith(endpoint, { additionalMinutes: 30 });
    await act(async () => { finish(); });
    await waitFor(() => expect(vi.mocked(apiClient.get).mock.calls.filter(([path]) => path === '/sessions/active')).toHaveLength(2));
  });

  it.each(['succeeds', 'fails'])('blocks a second Extend after remount until the pending request %s', async outcome => {
    let settle!: () => void;
    vi.mocked(apiClient.post).mockImplementationOnce(() => new Promise((resolve, reject) => {
      settle = () => outcome === 'succeeds' ? resolve({ data: {} }) : reject(new Error('Extension failed'));
    })).mockResolvedValue({ data: {} });
    const client = new QueryClient({ defaultOptions: { queries: { retry: false } } });
    const view = (showPage: boolean) => (
      <QueryClientProvider client={client}>
        <MemoryRouter>{showPage && <SessionsPage />}</MemoryRouter>
      </QueryClientProvider>
    );
    const { rerender } = render(view(true));
    const submitExtension = async () => {
      fireEvent.click(await screen.findByRole('button', { name: 'Extend' }));
      const confirm = screen.getByRole('button', { name: 'Confirm & Extend' });
      await waitFor(() => expect(confirm).toBeEnabled());
      fireEvent.click(confirm);
    };

    await submitExtension();
    await waitFor(() => expect(apiClient.post).toHaveBeenCalledTimes(1));
    rerender(view(false));
    expect(screen.queryByRole('heading', { name: 'Session Manager' })).not.toBeInTheDocument();
    rerender(view(true));

    const extend = await screen.findByRole('button', { name: 'Extend' });
    expect(extend).toBeDisabled();
    fireEvent.click(extend);
    expect(screen.queryByRole('button', { name: 'Confirm & Extend' })).not.toBeInTheDocument();
    expect(apiClient.post).toHaveBeenCalledTimes(1);

    await act(async () => { settle(); });
    await waitFor(() => expect(extend).toBeEnabled());
    await submitExtension();
    await waitFor(() => expect(apiClient.post).toHaveBeenCalledTimes(2));
    expect(apiClient.post).toHaveBeenLastCalledWith('/sessions/sess-1/extend', { additionalMinutes: 30 });
    await waitFor(() => expect(screen.queryByRole('button', { name: 'Confirm & Extend' })).not.toBeInTheDocument());
  });

  it.each(['expired deadline', 'EXPIRED', 'COMPLETED', 'TERMINATED', 'refresh failure'])(
    'does not dispatch Extend when the confirmation snapshot reports %s',
    async outcome => {
      responses['/sessions/sess-1'] = outcome === 'refresh failure' ? new Error('Session refresh failed')
        : { ...activeSession, ...(outcome === 'expired deadline'
          ? { endTimeUtc: new Date(Date.now() - 1000).toISOString() }
          : { sessionStatus: outcome }) };
      renderSessions();
      fireEvent.click(await screen.findByRole('button', { name: /^Extend$/ }));
      const confirm = screen.getByRole('button', { name: 'Confirm & Extend' });
      await waitFor(() => expect(confirm).toBeEnabled());
      fireEvent.click(confirm);
      expect(await screen.findByRole('alert')).toHaveTextContent(
        outcome === 'refresh failure' ? 'Session refresh failed' : 'This session can no longer be changed',
      );
      expect(apiClient.post).not.toHaveBeenCalled();
    },
  );

  it.each(['PAUSED', 'COMPLETED', 'TERMINATED'])(
    'revalidates End against %s, including a paused session with no playable time',
    async sessionStatus => {
      responses['/sessions/sess-1'] = { ...activeSession, sessionStatus, remainingSeconds: 0 };
      renderSessions();
      fireEvent.click(await screen.findByRole('button', { name: 'End' }));
      if (sessionStatus === 'PAUSED') {
        await waitFor(() => expect(apiClient.post).toHaveBeenCalledWith('/sessions/sess-1/end', undefined));
      } else {
        expect(await screen.findByRole('alert')).toHaveTextContent('This session can no longer be changed');
        expect(apiClient.post).not.toHaveBeenCalled();
      }
    },
  );

  it('allows Extend when confirmation finds a paused session with remaining time', async () => {
    responses['/sessions/sess-1'] = { ...activeSession, sessionStatus: 'PAUSED', remainingSeconds: 10 };
    vi.mocked(apiClient.post).mockResolvedValue({ data: {} });
    renderSessions();
    fireEvent.click(await screen.findByRole('button', { name: /^Extend$/ }));
    const confirm = screen.getByRole('button', { name: 'Confirm & Extend' });
    await waitFor(() => expect(confirm).toBeEnabled());
    fireEvent.click(confirm);
    await waitFor(() => expect(apiClient.post).toHaveBeenCalledWith('/sessions/sess-1/extend', { additionalMinutes: 30 }));
  });

  it('prevents Pause if the session became paused since the displayed snapshot', async () => {
    responses['/sessions/sess-1'] = { ...activeSession, sessionStatus: 'PAUSED' };
    renderSessions();
    fireEvent.click(await screen.findByRole('button', { name: 'Pause' }));
    expect(await screen.findByRole('alert')).toHaveTextContent('This session can no longer be changed');
    expect(apiClient.post).not.toHaveBeenCalled();
  });

  it.each(['ACTIVE', 'COMPLETED', 'zero remaining', 'refresh failure'])(
    'does not dispatch Resume when the confirmation snapshot reports %s',
    async outcome => {
      responses['/sessions/active'] = [{ ...activeSession, sessionStatus: 'PAUSED', remainingSeconds: 120 }];
      responses['/sessions/sess-1'] = outcome === 'refresh failure'
        ? new Error('Session lookup failed')
        : {
            ...activeSession,
            sessionStatus: outcome === 'zero remaining' ? 'PAUSED' : outcome,
            remainingSeconds: outcome === 'zero remaining' ? 0 : 120,
          };
      renderSessions();
      fireEvent.click(await screen.findByRole('button', { name: 'Resume' }));
      expect(await screen.findByRole('alert')).toHaveTextContent(
        outcome === 'refresh failure' ? 'Session lookup failed' : 'This session can no longer be changed',
      );
      expect(apiClient.post).not.toHaveBeenCalled();
    },
  );

  it('disables Resume and Extend for a paused session with zero remaining time while leaving End enabled', async () => {
    responses['/sessions/active'] = [{ ...activeSession, sessionStatus: 'PAUSED', remainingSeconds: 0 }];
    renderSessions();
    expect(await screen.findByRole('button', { name: 'Resume' })).toBeDisabled();
    expect(screen.getByRole('button', { name: /^Extend$/ })).toBeDisabled();
    expect(screen.getByRole('button', { name: 'End' })).toBeEnabled();
  });

  it.each([
    [403, 'You don\'t have permission for this action'],
    [404, 'Session not found.'],
    [409, 'Session state conflict.'],
    [0, 'Can\'t reach the server'],
  ])('surfaces %s errors on Resume, End, and Extend without fake success', async (status, expectedMessage) => {
    const makeError = () => {
      const err = new AxiosError('Request failed');
      if (status > 0) Object.assign(err, { response: { status, data: { message: expectedMessage } } });
      return err;
    };

    // Resume failure
    responses['/sessions/active'] = [{ ...activeSession, sessionStatus: 'PAUSED', remainingSeconds: 120 }];
    responses['/sessions/sess-1'] = { ...activeSession, sessionStatus: 'PAUSED', remainingSeconds: 120 };
    vi.mocked(apiClient.post).mockRejectedValueOnce(makeError());
    renderSessions();
    fireEvent.click(await screen.findByRole('button', { name: 'Resume' }));
    expect(await screen.findByRole('alert')).toHaveTextContent(expectedMessage);
    expect(screen.getByText('PAUSED')).toBeVisible();
    cleanup();

    // End failure
    responses['/sessions/active'] = [activeSession];
    responses['/sessions/sess-1'] = activeSession;
    vi.mocked(apiClient.post).mockRejectedValueOnce(makeError());
    renderSessions();
    fireEvent.click(await screen.findByRole('button', { name: 'End' }));
    expect(await screen.findByRole('alert')).toHaveTextContent(expectedMessage);
    expect(screen.getByText('ACTIVE')).toBeVisible();
    cleanup();

    // Extend failure keeps modal open and shows error
    vi.mocked(apiClient.post).mockRejectedValueOnce(makeError());
    renderSessions();
    fireEvent.click(await screen.findByRole('button', { name: /^Extend$/ }));
    const confirm = screen.getByRole('button', { name: 'Confirm & Extend' });
    await waitFor(() => expect(confirm).toBeEnabled());
    fireEvent.click(confirm);
    expect(await screen.findByRole('alert')).toHaveTextContent(expectedMessage);
    expect(confirm).toBeInTheDocument();
  });

  it('counts down to the server deadline, freezes when paused, resumes, extends, and expires', async () => {
    vi.useFakeTimers();
    vi.setSystemTime(new Date('2026-12-05T12:00:00Z'));
    const advance = (ms: number) => act(async () => { await vi.advanceTimersByTimeAsync(ms); });
    const timed = { ...activeSession, remainingSeconds: 10, endTimeUtc: new Date(Date.now() + 10_000).toISOString() };
    responses['/sessions/active'] = [timed];
    renderSessions();
    await advance(10);
    expect(screen.getByText('00:00:10')).toBeVisible();
    await advance(2000);
    expect(screen.getByText('00:00:08')).toBeVisible();

    const paused = { ...timed, sessionStatus: 'PAUSED', remainingSeconds: 8 };
    responses['/sessions/active'] = [paused];
    act(() => { hubHandlers.get('ActiveSessionsUpdated')!([paused]); });
    await advance(10);
    expect(screen.getByRole('button', { name: 'Resume' })).toBeEnabled();
    await advance(3000);
    expect(screen.getByText('00:00:08')).toBeVisible();

    const resumed = { ...timed, remainingSeconds: 8, endTimeUtc: new Date(Math.floor(Date.now() / 1000) * 1000 + 8000).toISOString() };
    vi.mocked(apiClient.post).mockImplementationOnce(async () => {
      responses['/sessions/active'] = [resumed];
      return { data: resumed };
    });
    fireEvent.click(screen.getByRole('button', { name: 'Resume' }));
    // Counts from the 8 s the server sent at resume, not from endTimeUtc.
    await advance(2000);
    expect(screen.getByText('00:00:06')).toBeVisible();

    fireEvent.click(screen.getByRole('button', { name: /^Extend$/ }));
    await advance(10);
    const extended = { ...resumed, remainingSeconds: 1807, endTimeUtc: new Date(Date.now() + 1_807_000).toISOString() };
    vi.mocked(apiClient.post).mockImplementationOnce(async () => {
      responses['/sessions/active'] = [extended];
      return { data: extended };
    });
    fireEvent.click(screen.getByRole('button', { name: 'Confirm & Extend' }));
    await advance(1010);
    expect(apiClient.post).toHaveBeenLastCalledWith('/sessions/sess-1/extend', { additionalMinutes: 30 });
    // 1807 s from the server, about 1 s ago.
    expect(screen.getByText('00:30:06')).toBeVisible();

    vi.setSystemTime(Date.now() + 1_807_000);
    await advance(1000);
    expect(screen.getByText('00:00:00')).toBeVisible();
    expect(screen.getByRole('button', { name: 'Pause' })).toBeDisabled();
    expect(screen.getByRole('button', { name: /^Extend$/ })).toBeDisabled();
    expect(screen.getByRole('button', { name: 'End' })).toBeEnabled();
    responses['/sessions/active'] = [];
    act(() => { hubHandlers.get('ActiveSessionsUpdated')!([]); });
    await advance(10);
    expect(screen.getByText('No active sessions.')).toBeVisible();
  });

  it('shows the server remaining time even when the browser clock is wrong, and applies the 2 s push at once', async () => {
    vi.useFakeTimers();
    vi.setSystemTime(new Date('2026-12-05T12:00:00Z'));
    const advance = (ms: number) => act(async () => { await vi.advanceTimersByTimeAsync(ms); });
    // Browser clock 10 minutes behind the server: endTimeUtc gives 40 min, the server (and the PC) say 30 min.
    const skewed = { ...activeSession, remainingSeconds: 1800, endTimeUtc: new Date(Date.now() + 2_400_000).toISOString() };
    responses['/sessions/active'] = [skewed];
    renderSessions();
    await advance(10);
    expect(screen.getByText('00:30:00')).toBeVisible();

    // Extend on another admin screen: the push carries the new time; no page refresh needed.
    const extended = { ...skewed, remainingSeconds: 3600, allocatedDurationMinutes: 90 };
    responses['/sessions/active'] = [extended];
    act(() => { hubHandlers.get('ActiveSessionsUpdated')!([extended]); });
    await advance(10);
    expect(screen.getByText('01:00:00')).toBeVisible();

    // Pause from the PC side: timer stops at the server value.
    const paused = { ...extended, sessionStatus: 'PAUSED', remainingSeconds: 3500 };
    responses['/sessions/active'] = [paused];
    act(() => { hubHandlers.get('ActiveSessionsUpdated')!([paused]); });
    await advance(5000);
    expect(screen.getByText('00:58:20')).toBeVisible();

    // Server completed it: gone from the active list at once.
    responses['/sessions/active'] = [];
    act(() => { hubHandlers.get('ActiveSessionsUpdated')!([]); });
    await advance(10);
    expect(screen.queryByText('Aarav')).not.toBeInTheDocument();
  });

  it('opens Session Manager from the overview active sessions card', async ({ onTestFinished }) => {
    // jsdom lacks the observer used by the overview charts.
    vi.stubGlobal('ResizeObserver', class { observe() {} unobserve() {} disconnect() {} });
    onTestFinished(() => { vi.unstubAllGlobals(); });
    localStorage.setItem('gcms_token', 'test-token');
    useShellAuth.getState().signIn('admin', 'Manager');
    renderSessions({ app: true, path: '/' });
    const card = await screen.findByRole('link', { name: /Active sessions/i });
    expect(card).toHaveAttribute('href', '/sessions/manage');
    fireEvent.click(card);
    expect(await screen.findByRole('heading', { name: 'Session Manager' })).toBeInTheDocument();
  });

  it.each(['/sessions', '/sessions?new=1'])('shows the missing page for %s without exposing staff start controls', async path => {
    roles = ['STAFF'];
    localStorage.setItem('gcms_token', 'test-token');
    useShellAuth.getState().signIn('admin', 'Cashier');
    renderSessions({ app: true, path });
    expect(await screen.findByText('Page not found')).toBeInTheDocument();
    expect(screen.queryByRole('button', { name: 'Start session' })).not.toBeInTheDocument();
    expect(screen.queryByRole('button', { name: 'Quick start session' })).not.toBeInTheDocument();
    expect(screen.queryByRole('dialog', { name: 'Start session' })).not.toBeInTheDocument();
  });

  it('shows real history status, actual end time, and payment details in Session Manager', async () => {
    localStorage.setItem('gcms_token', 'test-token');
    useShellAuth.getState().signIn('admin', 'Manager');
    const actualEndTimeUtc = '2026-12-05T10:13:00Z';
    const endTimeUtc = '2026-12-05T11:00:00Z';
    const format = new Intl.DateTimeFormat(undefined, { dateStyle: 'medium', timeStyle: 'medium' });
    responses['/sessions'] = [{ ...activeSession, id: 'cancelled-history', sessionStatus: 'CANCELLED', actualEndTimeUtc, endTimeUtc,
      elapsedSeconds: 780, paymentStatus: 'PARTIALLY_PAID', paymentMethod: 'UPI' }];
    renderSessions({ app: true });
    expect(await screen.findByRole('button', { name: 'Quick start session' })).toBeInTheDocument();
    await screen.findByRole('tab', { name: 'History' });
    openHistory();
    const row = within(await screen.findByRole('row', { name: /cancelled-history/ }));
    for (const value of ['CANCELLED', format.format(new Date(actualEndTimeUtc)), '0h 13m 0s', 'PARTIALLY PAID', 'UPI']) {
      expect(row.getByText(value)).toBeInTheDocument();
    }
    expect(row.queryByText(format.format(new Date(endTimeUtc)))).not.toBeInTheDocument();
  });

  it('explains the unpaid extension invoice and submits only the additional duration from the expiration warning', async () => {
    localStorage.setItem('gcms_token', 'test-token');
    useShellAuth.getState().signIn('admin', 'Manager');
    vi.mocked(apiClient.post).mockResolvedValue({ data: {} });
    responses['/sessions/active'] = [{ ...activeSession, remainingSeconds: 120, endTimeUtc: new Date(Date.now() + 120_000).toISOString() }];
    renderSessions({ app: true });
    fireEvent.click(within(await screen.findByRole('region', { name: 'Sessions ending soon' })).getByRole('button', { name: 'Extend' }));
    const dialog = within(await screen.findByRole('dialog', { name: 'Extend session' }));
    expect(dialog.getByText(/issues an unpaid invoice/)).toBeInTheDocument();
    expect(dialog.queryByText('Payment received')).not.toBeInTheDocument();
    fireEvent.click(dialog.getByRole('button', { name: 'Save' }));
    await waitFor(() => expect(apiClient.post).toHaveBeenCalledWith('/sessions/sess-1/extend', { additionalMinutes: 30 }));
    expect(apiClient.get).toHaveBeenCalledWith('/sessions/sess-1');
  });

  it('disables expired time changes in the expiration warning while leaving End available', async () => {
    localStorage.setItem('gcms_token', 'test-token');
    useShellAuth.getState().signIn('admin', 'Manager');
    // An expired session from the server has no time left; the admin counts down from remainingSeconds.
    responses['/sessions/active'] = [{ ...activeSession, remainingSeconds: 0, endTimeUtc: new Date(Date.now() - 1000).toISOString() }];
    renderSessions({ app: true });
    const warning = within(await screen.findByRole('region', { name: 'Sessions ending soon' }));
    expect(warning.getByRole('button', { name: 'Extend' })).toBeDisabled();
    expect(warning.getByRole('button', { name: 'End session' })).toBeEnabled();
  });

  it('rechecks expiration warning checkout after confirmation and keeps the server error visible', async () => {
    localStorage.setItem('gcms_token', 'test-token');
    useShellAuth.getState().signIn('admin', 'Manager');
    responses['/sessions/sess-1'] = new Error('Session refresh failed');
    responses['/sessions/active'] = [{ ...activeSession, remainingSeconds: 120, endTimeUtc: new Date(Date.now() + 120_000).toISOString() }];
    renderSessions({ app: true });
    fireEvent.click(within(await screen.findByRole('region', { name: 'Sessions ending soon' })).getByRole('button', { name: 'End session' }));
    const dialog = within(await screen.findByRole('dialog', { name: 'End session' }));
    fireEvent.click(dialog.getByRole('button', { name: 'Confirm and end' }));
    expect(await dialog.findByRole('alert')).toHaveTextContent('Session refresh failed');
    expect(apiClient.post).not.toHaveBeenCalled();
  });

  function openHistory() {
    fireEvent.mouseDown(screen.getByRole('tab', { name: 'History' }), { button: 0 });
  }

  async function captureHistoryUrls() {
    const { apiClient: realClient } = await vi.importActual<typeof import('../../services/api')>('../../services/api');
    const get = vi.mocked(apiClient.get).getMockImplementation()!;
    const urls: URL[] = [];
    vi.mocked(apiClient.get).mockImplementation((path, options) => path === '/sessions'
      ? realClient.get(path, {
        ...options,
        adapter: async config => {
          urls.push(new URL(realClient.getUri(config)));
          return { data: [], status: 200, statusText: 'OK', headers: {}, config };
        },
      })
      : get(path, options));
    return urls;
  }

  it.each(['CREATED', 'ACTIVE', 'PAUSED', 'COMPLETED', 'CANCELLED', 'TERMINATED'])(
    'serializes the %s History filter with each result limit', async status => {
      const urls = await captureHistoryUrls();
      renderSessions();
      openHistory();
      const statusFilter = screen.getByRole('combobox', { name: 'Lifecycle status' });
      const limitFilter = screen.getByRole('combobox', { name: 'Result limit' });
      await screen.findByText('No sessions match these filters.');
      expect(urls[urls.length - 1]?.pathname).toBe('/api/sessions');
      expect(Object.fromEntries(urls[urls.length - 1]!.searchParams)).toEqual({ limit: '100' });

      fireEvent.change(statusFilter, { target: { value: status } });
      await waitFor(() => expect(Object.fromEntries(urls[urls.length - 1]!.searchParams)).toEqual({ status, limit: '100' }));
      for (const limit of ['25', '50']) {
        fireEvent.change(limitFilter, { target: { value: limit } });
        await waitFor(() => expect(Object.fromEntries(urls[urls.length - 1]!.searchParams)).toEqual({ status, limit }));
      }

      fireEvent.change(statusFilter, { target: { value: '' } });
      await waitFor(() => expect(Object.fromEntries(urls[urls.length - 1]!.searchParams)).toEqual({ limit: '50' }));
      expect(await screen.findByText('No sessions match these filters.')).toBeInTheDocument();
    },
  );

  it('cancels the unfiltered history request when CREATED is selected', async () => {
    const get = vi.mocked(apiClient.get).getMockImplementation()!;
    let initialSignal: { readonly aborted: boolean } | undefined;
    let rejectInitial!: (error: Error) => void;
    vi.mocked(apiClient.get).mockImplementation((path, options) => {
      if (path !== '/sessions') return get(path, options);
      const params = options?.params as { status?: string } | undefined;
      if (params?.status === 'CREATED') return Promise.resolve({ data: [] });
      initialSignal = options?.signal;
      return new Promise((_, reject) => { rejectInitial = reject; });
    });
    renderSessions();
    openHistory();
    await waitFor(() => expect(initialSignal?.aborted).toBe(false));

    fireEvent.change(screen.getByRole('combobox', { name: 'Lifecycle status' }), { target: { value: 'CREATED' } });
    expect(await screen.findByText('No sessions match these filters.')).toBeInTheDocument();
    expect(initialSignal?.aborted).toBe(true);
    await act(async () => { rejectInitial(new Error('Unfiltered request finished late')); });
    expect(screen.queryByRole('alert')).not.toBeInTheDocument();
    expect(screen.getByRole('combobox', { name: 'Lifecycle status' })).toHaveValue('CREATED');
  });

  it('filters station cards by device code and session state', async () => {
    responses['/sessions/active'] = [activeSession];
    renderSessions();
    expect(await screen.findByText('Station 1')).toBeVisible();
    const search = screen.getByRole('searchbox', { name: 'Find station' });
    fireEvent.change(search, { target: { value: 'pc-01' } });
    expect(screen.queryByText('Station 2')).not.toBeInTheDocument();
    fireEvent.change(screen.getByLabelText('Session state'), { target: { value: 'PAUSED' } });
    expect(screen.getByText('No stations match these filters.')).toBeVisible();
    fireEvent.change(screen.getByLabelText('Session state'), { target: { value: 'ACTIVE' } });
    expect(screen.getByText('Station 1')).toBeVisible();
  });

  it('keeps Active sessions usable after filtering History', async () => {
    const urls = await captureHistoryUrls();
    renderSessions();
    expect(await screen.findByRole('button', { name: 'Pause' })).toBeEnabled();
    openHistory();
    fireEvent.change(screen.getByRole('combobox', { name: 'Lifecycle status' }), { target: { value: 'CREATED' } });
    await waitFor(() => expect(Object.fromEntries(urls[urls.length - 1]!.searchParams)).toEqual({ status: 'CREATED', limit: '100' }));

    const activeTab = screen.getByRole('tab', { name: 'Active sessions' });
    fireEvent.mouseDown(activeTab, { button: 0 });
    expect(activeTab).toHaveAttribute('aria-selected', 'true');
    expect(screen.getByRole('button', { name: 'Pause' })).toBeEnabled();
    expect(screen.getByText(/^\d{2}:\d{2}:\d{2}$/)).toBeVisible();
    expect(screen.queryByRole('combobox', { name: 'Lifecycle status' })).not.toBeInTheDocument();

    openHistory();
    expect(screen.getByRole('combobox', { name: 'Lifecycle status' })).toHaveValue('');
    expect(await screen.findByText('No sessions match these filters.')).toBeInTheDocument();
  });

  it('reads history from the API and displays the backend lifecycle, timing, and payment fields', async () => {
    const statuses = ['CREATED', 'ACTIVE', 'PAUSED', 'COMPLETED', 'CANCELLED', 'TERMINATED'];
    const start = '2026-12-05T10:00:00Z';
    const actualEnd = '2026-12-05T10:17:18Z';
    const scheduledEnd = '2026-12-05T11:00:00Z';
    const formatter = new Intl.DateTimeFormat(undefined, { dateStyle: 'medium', timeStyle: 'medium' });
    responses['/sessions'] = statuses.map(status => ({
      ...activeSession,
      id: `history-${status}`,
      sessionStatus: status,
      startTimeUtc: status === 'CREATED' ? null : start,
      actualEndTimeUtc: status === 'COMPLETED' ? actualEnd : null,
      endTimeUtc: scheduledEnd,
      elapsedSeconds: status === 'COMPLETED' ? 1038 : status === 'CREATED' ? null : 0,
      paymentMethod: status === 'COMPLETED' ? 'UPI' : null,
    }));
    renderSessions();
    expect(screen.getByRole('tab', { name: 'Active sessions' })).toHaveAttribute('aria-selected', 'true');
    expect(apiClient.get).not.toHaveBeenCalledWith('/sessions', expect.anything());
    openHistory();

    const history = within(await screen.findByRole('tabpanel', { name: 'History' }));
    const completed = within(await history.findByRole('row', { name: /history-COMPLETED/ }));
    expect(apiClient.get).toHaveBeenCalledWith('/sessions', expect.objectContaining({ params: { status: undefined, limit: 100 } }));
    expect(history.queryByText(formatter.format(new Date(scheduledEnd)))).not.toBeInTheDocument();
    for (const value of ['Aarav', 'Station 1', 'COMPLETED', formatter.format(new Date(start)),
      formatter.format(new Date(actualEnd)), '0h 17m 18s', '₹100.00', 'PARTIALLY PAID', 'UPI']) {
      expect(completed.getByText(value)).toBeInTheDocument();
    }
    for (const status of statuses) {
      const row = within(history.getByRole('row', { name: new RegExp(`history-${status}`) }));
      expect(row.getByText(status)).toBeInTheDocument();
    }
    const created = within(history.getByRole('row', { name: /history-CREATED/ }));
    expect(created.getAllByText('—')).toHaveLength(4);
    expect(within(history.getByRole('row', { name: /history-ACTIVE/ })).getByText('0h 0m 0s')).toBeInTheDocument();
  });

  it('shows history loading, empty, and retry states and sends status and limit to the server', async () => {
    const get = vi.mocked(apiClient.get).getMockImplementation()!;
    let resolveHistory!: (value: { data: unknown[] }) => void;
    vi.mocked(apiClient.get).mockImplementation((path, options) => path === '/sessions'
      ? new Promise(resolve => { resolveHistory = resolve; })
      : get(path, options));
    renderSessions();
    openHistory();
    expect(screen.getByText('Loading session history…')).toBeInTheDocument();
    await waitFor(() => expect(resolveHistory).toBeDefined());
    await act(async () => { resolveHistory({ data: [] }); });
    expect(await screen.findByText('No sessions match these filters.')).toBeInTheDocument();

    responses['/sessions'] = new Error('Sessions service unavailable');
    vi.mocked(apiClient.get).mockImplementation(get);
    fireEvent.change(screen.getByLabelText('Lifecycle status'), { target: { value: 'CANCELLED' } });
    fireEvent.change(screen.getByLabelText('Result limit'), { target: { value: '25' } });
    expect(await screen.findByText(/Session history could not be loaded/)).toHaveTextContent('Sessions service unavailable');
    expect(apiClient.get).toHaveBeenLastCalledWith('/sessions', expect.objectContaining({ params: { status: 'CANCELLED', limit: 25 } }));
    responses['/sessions'] = [{ ...activeSession, id: 'cancelled-record', sessionStatus: 'CANCELLED' }];
    fireEvent.click(screen.getByRole('button', { name: 'Retry history' }));
    expect(await screen.findByText('cancelled-record')).toBeInTheDocument();
    expect(screen.queryByRole('button', { name: 'Retry history' })).not.toBeInTheDocument();
  });

  it('refreshes open history after End succeeds', async () => {
    let finish!: () => void;
    vi.mocked(apiClient.post).mockImplementationOnce(() => new Promise(resolve => { finish = () => resolve({ data: {} }); }));
    responses['/sessions'] = [activeSession];
    renderSessions();
    fireEvent.click(await screen.findByRole('button', { name: 'End' }));
    openHistory();
    expect(await screen.findByText(activeSession.id)).toBeInTheDocument();
    responses['/sessions'] = [{ ...activeSession, sessionStatus: 'COMPLETED' }];
    await act(async () => { finish(); });
    expect(await screen.findByRole('row', { name: /sess-1.*COMPLETED/ })).toBeInTheDocument();
  });

  it('refreshes history on a lifecycle snapshot change and a payment event', async () => {
    responses['/sessions'] = [activeSession];
    renderSessions();
    openHistory();
    expect(await screen.findByRole('row', { name: /sess-1.*ACTIVE/ })).toBeInTheDocument();
    act(() => { hubHandlers.get('ActiveSessionsUpdated')!([activeSession]); });
    responses['/sessions/active'] = [];
    responses['/sessions'] = [{ ...activeSession, sessionStatus: 'COMPLETED' }];
    act(() => { hubHandlers.get('ActiveSessionsUpdated')!([]); });
    expect(await screen.findByRole('row', { name: /sess-1.*COMPLETED.*PARTIALLY PAID/ })).toBeInTheDocument();
    act(() => {
      hubHandlers.get('ActiveSessionsUpdated')!([activeSession]);
      hubHandlers.get('ActiveSessionsUpdated')!([activeSession]);
    });
    expect(await screen.findByRole('row', { name: /sess-1.*COMPLETED.*PARTIALLY PAID/ })).toBeInTheDocument();
    responses['/sessions'] = [{ ...activeSession, sessionStatus: 'COMPLETED', paymentStatus: 'PAID' }];
    act(() => { hubHandlers.get('PaymentConfirmed')!(); });
    expect(await screen.findByText('PAID')).toBeInTheDocument();
  });

  it('filters active stations by session ID, filters idle stations, and filters session history by session ID and device code', async () => {
    responses['/sessions/active'] = [activeSession];
    responses['/sessions'] = [
      { ...activeSession, id: 'sess-alpha', deviceCode: 'PC-01', deviceDisplayName: 'Station 1', sessionStatus: 'COMPLETED' },
      { ...activeSession, id: 'sess-beta', deviceCode: 'PC-02', deviceDisplayName: 'Station 2', customerName: 'Vikram', sessionStatus: 'CANCELLED' },
    ];
    renderSessions();
    expect(await screen.findByText('Station 1')).toBeVisible();

    const stationSearch = screen.getByRole('searchbox', { name: 'Find station' });
    fireEvent.change(stationSearch, { target: { value: 'sess-1' } });
    expect(screen.getByText('Station 1')).toBeVisible();
    expect(screen.queryByText('Station 2')).not.toBeInTheDocument();

    fireEvent.click(screen.getByRole('button', { name: 'Reset filters' }));
    fireEvent.change(screen.getByLabelText('Session state'), { target: { value: 'IDLE' } });
    expect(screen.queryByText('Station 1')).not.toBeInTheDocument();
    expect(screen.getByText('Station 2')).toBeVisible();

    openHistory();
    expect(await screen.findByText('sess-alpha')).toBeInTheDocument();
    expect(screen.getByText('sess-beta')).toBeInTheDocument();
    fireEvent.change(screen.getByRole('searchbox', { name: 'Find session or device' }), { target: { value: 'sess-beta' } });
    expect(screen.queryByText('sess-alpha')).not.toBeInTheDocument();
    expect(screen.getByText('sess-beta')).toBeInTheDocument();
    fireEvent.change(screen.getByRole('searchbox', { name: 'Find session or device' }), { target: { value: 'pc-01' } });
    expect(screen.getByText('sess-alpha')).toBeInTheDocument();
    expect(screen.queryByText('sess-beta')).not.toBeInTheDocument();
  });

  it('supports customer search, hourly rate selection, full server quote breakdown, and quote validation', async () => {
    const goldRate = { id: 'rate-gold', name: 'VIP RTX 4090', description: 'Flagship GPU rig', hourlyRate: 120, isActive: true, isDefault: false };
    const stdRate = { id: 'rate-std', name: 'Standard PC', hourlyRate: 60, isActive: true, isDefault: true };
    const activeCust = { id: 'cust-9', customerCode: 'GC-009', name: 'Riya Patel', phone: '9988776655', email: null, isActive: true };
    const inactiveCust = { id: 'cust-10', customerCode: 'GC-010', name: 'Suspended User', phone: null, email: null, isActive: false };

    responses['/sessions/rates'] = [stdRate, goldRate];
    responses['/customers'] = [activeCust, inactiveCust];
    responses['/sessions/calculate-price'] = {
      pricingType: 'HOURLY',
      durationMinutes: 120,
      baseAmount: 240,
      discountAmount: 0,
      taxAmount: 36.61,
      taxPercentage: 18,
      totalAmount: 240,
      appliedRateName: 'VIP RTX 4090',
      rateDescription: 'Flagship GPU rig',
      taxPolicy: 'GST 18% included',
      quoteReference: 'quote-hmac-12345',
      quotedAtUtc: new Date().toISOString(),
      quoteExpiresAtUtc: new Date(Date.now() + 180_000).toISOString(),
    };
    vi.mocked(apiClient.post).mockResolvedValueOnce({
      data: {
        ...activeSession,
        id: 'sess-new',
        deviceId: spare.id,
        deviceCode: spare.deviceCode,
        customerName: 'Riya Patel',
        totalAmount: 240,
        paymentStatus: 'PENDING',
      },
    } as never);

    renderSessions();
    fireEvent.click(await screen.findByRole('button', { name: 'Start Session' }));

    // Search customer & verify inactive profile cannot be selected
    fireEvent.change(screen.getByPlaceholderText('Search customer name, code, or phone'), { target: { value: 'Riya' } });
    expect(await screen.findByRole('button', { name: /Suspended User/ })).toBeDisabled();
    fireEvent.click(screen.getByRole('button', { name: /Riya Patel/ }));
    expect(screen.getByText(/Customer profile · Riya Patel/)).toBeVisible();

    // Select gold rate and 120m preset
    const rateSelect = await screen.findByDisplayValue(/Standard PC/);
    fireEvent.change(rateSelect, { target: { value: goldRate.id } });
    fireEvent.click(screen.getByRole('button', { name: '120m' }));

    // Verify full server breakdown and enabled Prepaid Wallet for registered customer (UPI remains unavailable)
    expect(await screen.findAllByText('₹240.00')).not.toHaveLength(0);
    expect(screen.getAllByText('VIP RTX 4090').length).toBeGreaterThan(0);
    expect(screen.getByText('GST 18% included')).toBeVisible();
    expect(screen.getByRole('option', { name: /Prepaid Wallet/ })).not.toBeDisabled();
    expect(screen.getByRole('option', { name: /UPI \(Unavailable\)/ })).toBeDisabled();

    // Invalid duration (0) blocks submit & shows client validation
    const durationInput = screen.getByDisplayValue('120');
    fireEvent.change(durationInput, { target: { value: '0' } });
    expect(await screen.findByText('Duration must be between 1 and 720 minutes.')).toBeVisible();
    expect(screen.getByRole('button', { name: 'Confirm & Start Session' })).toBeDisabled();

    // Restore valid duration & submit with selected rateId + quoteReference
    fireEvent.change(durationInput, { target: { value: '120' } });
    const confirmStart = screen.getByRole('button', { name: 'Confirm & Start Session' });
    await waitFor(() => expect(confirmStart).toBeEnabled());
    fireEvent.click(confirmStart);

    await waitFor(() => expect(apiClient.post).toHaveBeenCalledWith('/sessions/start', expect.objectContaining({
      deviceId: spare.id,
      customerId: 'cust-9',
      rateId: 'rate-gold',
      durationMinutes: 120,
      quoteReference: 'quote-hmac-12345',
    })));
    expect(await screen.findByText(/Session started:/)).toBeVisible();
  });

  it('blocks session start when server quote is expired and lets operator refresh quote', async () => {
    const expiredQuote = {
      pricingType: 'HOURLY',
      durationMinutes: 60,
      baseAmount: 60,
      discountAmount: 0,
      taxAmount: 9.15,
      taxPercentage: 18,
      totalAmount: 60,
      quoteReference: 'expired-ref',
      quoteExpiresAtUtc: new Date(Date.now() - 30_000).toISOString(),
    };
    const freshQuote = {
      ...expiredQuote,
      quoteReference: 'fresh-ref',
      quoteExpiresAtUtc: new Date(Date.now() + 180_000).toISOString(),
    };
    responses['/sessions/calculate-price'] = expiredQuote;

    renderSessions({ customer: true });
    fireEvent.click(await screen.findByRole('button', { name: 'Start Session' }));

    expect(await screen.findByText(/Quote expired\. Refresh the quote before starting the session\./)).toBeVisible();
    const confirmStart = screen.getByRole('button', { name: 'Confirm & Start Session' });
    expect(confirmStart).toBeDisabled();
    expect(apiClient.post).not.toHaveBeenCalled();

    responses['/sessions/calculate-price'] = freshQuote;
    fireEvent.click(screen.getByRole('button', { name: 'Refresh quote' }));
    await waitFor(() => expect(confirmStart).toBeEnabled());
  });

  it('opens persisted session invoice and records offer application and cash settlement from Session Manager', async () => {
    const issuedInvoice = {
      id: 'inv-sess-1',
      invoiceNumber: 'INV-2026-100',
      sessionId: activeSession.id,
      subtotal: 100,
      discountAmount: 0,
      taxAmount: 15.25,
      taxPercentageSnapshot: 18,
      totalAmount: 100,
      paidAmount: 0,
      remainingBalance: 100,
      currency: 'INR',
      invoiceStatus: 'ISSUED',
      createdAtUtc: '2026-12-08T10:00:00Z',
      payments: [],
    };
    const discountedInvoice = {
      ...issuedInvoice,
      discountAmount: 20,
      totalAmount: 80,
      remainingBalance: 80,
    };
    const paidInvoice = {
      ...discountedInvoice,
      paidAmount: 80,
      remainingBalance: 0,
      invoiceStatus: 'PAID',
      payments: [{ id: 'pay-1', amount: 80, paymentMethod: 'CASH', paymentStatus: 'PAID', paidAt: '2026-12-08T10:05:00Z' }],
    };

    responses['/billing/invoices'] = [issuedInvoice];
    vi.mocked(apiClient.post).mockImplementation(async (path: string) => {
      if (path === `/billing/invoices/${issuedInvoice.id}/apply-offer`) return { data: discountedInvoice } as never;
      if (path === `/billing/invoices/${issuedInvoice.id}/cash-confirmations`) return { data: paidInvoice } as never;
      return { data: {} } as never;
    });

    renderSessions();
    fireEvent.click(await screen.findByRole('button', { name: 'Invoice & Collect Cash' }));

    expect(await screen.findByText('INV-2026-100')).toBeVisible();
    fireEvent.change(screen.getByPlaceholderText('Offer code'), { target: { value: 'GAMER20' } });
    fireEvent.click(screen.getByRole('button', { name: 'Apply' }));

    await waitFor(() => expect(apiClient.post).toHaveBeenCalledWith(
      `/billing/invoices/${issuedInvoice.id}/apply-offer`,
      { code: 'GAMER20' },
    ));
    expect(await screen.findByText('Offer applied to invoice.')).toBeVisible();

    fireEvent.click(screen.getByRole('button', { name: 'Confirm Cash Received' }));
    await waitFor(() => expect(apiClient.post).toHaveBeenCalledWith(
      `/billing/invoices/${issuedInvoice.id}/cash-confirmations`,
      expect.objectContaining({ amount: 80, allowPartial: false }),
    ));
    expect(await screen.findByText('Cash payment recorded.')).toBeVisible();
  });

  it('hides Invoice & Collect Cash button from STAFF role in Session Manager', async () => {
    roles = ['STAFF'];
    renderSessions();
    expect(await screen.findByText('Station 1')).toBeVisible();
    expect(screen.queryByRole('button', { name: 'Invoice & Collect Cash' })).not.toBeInTheDocument();
  });

  it('allows switching from a selected customer to Walk-in Guest and submits without customerId', async () => {
    vi.mocked(apiClient.post).mockResolvedValueOnce({ data: { ...activeSession, id: 'sess-guest', customerName: 'Walk-in Guest' } } as never);
    renderSessions({ customer: true });
    fireEvent.click(await screen.findByRole('button', { name: 'Start Session' }));
    expect(screen.getByText(/Customer profile.*Anika Rao/)).toBeVisible();

    fireEvent.click(screen.getByRole('button', { name: 'Use a guest' }));
    fireEvent.change(screen.getByPlaceholderText(/Walk-in Guest/), { target: { value: 'Walk-in Guest' } });
    const confirmStart = screen.getByRole('button', { name: 'Confirm & Start Session' });
    await waitFor(() => expect(confirmStart).toBeEnabled());
    fireEvent.click(confirmStart);

    await waitFor(() => expect(apiClient.post).toHaveBeenCalledWith('/sessions/start', expect.objectContaining({
      deviceId: spare.id,
      customerId: undefined,
      customerName: 'Walk-in Guest',
    })));
  });

  it('shows customer search loading, empty, and error states and blocks blank guest name', async () => {
    let resolveSearch!: (val: { data: unknown[] }) => void;
    const origGet = vi.mocked(apiClient.get).getMockImplementation()!;
    vi.mocked(apiClient.get).mockImplementation((path, options) => {
      if (path === '/customers') return new Promise(resolve => { resolveSearch = resolve; });
      return origGet(path, options);
    });

    renderSessions();
    fireEvent.click(await screen.findByRole('button', { name: 'Start Session' }));

    fireEvent.change(screen.getByPlaceholderText('Search customer name, code, or phone'), { target: { value: 'Nobody' } });
    expect(await screen.findByText('Searching customers…')).toBeVisible();
    await act(async () => { resolveSearch({ data: [] }); });
    expect(await screen.findByText(/No registered customers found/)).toBeVisible();

    // API error fallback still allows guest session, but blank/whitespace guest name stays disabled
    vi.mocked(apiClient.get).mockImplementation(origGet);
    responses['/customers'] = new Error('Customers offline');
    fireEvent.change(screen.getByPlaceholderText('Search customer name, code, or phone'), { target: { value: 'Err' } });
    expect(await screen.findByText('Customer search unavailable.')).toBeVisible();

    const guestInput = screen.getByPlaceholderText(/Walk-in Guest/);
    fireEvent.change(guestInput, { target: { value: '   ' } });
    expect(screen.getByRole('button', { name: 'Confirm & Start Session' })).toBeDisabled();
  });

  it('excludes inactive rates, renders server tax/discount breakdown, and blocks start on quote API failure', async () => {
    const activeRate = { id: 'rate-act', name: 'Active Pro', hourlyRate: 150, isActive: true, isDefault: true };
    const inactiveRate = { id: 'rate-off', name: 'Retired Plan', hourlyRate: 90, isActive: false, isDefault: false };
    responses['/sessions/rates'] = [inactiveRate, activeRate];
    responses['/sessions/calculate-price'] = {
      pricingType: 'HOURLY',
      rateTypeApplied: 'STANDARD',
      rateId: 'rate-act',
      durationMinutes: 60,
      baseAmount: 150,
      discountAmount: 20,
      taxAmount: 19.83,
      gstPercentage: 18,
      totalAmount: 130,
      appliedRateName: 'Active Pro',
      taxPolicy: 'Tax inclusive (18%)',
      quoteReference: 'quote-tax-ref',
      quoteExpiresAtUtc: new Date(Date.now() + 180_000).toISOString(),
    };

    renderSessions({ customer: true });
    fireEvent.click(await screen.findByRole('button', { name: 'Start Session' }));

    expect(await screen.findByRole('option', { name: /Active Pro/ })).toBeInTheDocument();
    expect(screen.queryByRole('option', { name: /Retired Plan/ })).not.toBeInTheDocument();
    expect(await screen.findByText('₹130.00')).toBeVisible();
    expect(screen.getByText('-₹20.00')).toBeVisible();
    expect(screen.getByText('₹19.83')).toBeVisible();
    expect(screen.getByText('Tax inclusive (18%)')).toBeVisible();

    // Switching duration while quote fails blocks Start cleanly with Retry option
    responses['/sessions/calculate-price'] = new Error('GST setting missing');
    fireEvent.click(screen.getByRole('button', { name: '120m' }));
    expect(await screen.findByText('Price unavailable')).toBeVisible();
    expect(screen.getByRole('button', { name: 'Retry quote' })).toBeVisible();
    expect(screen.getByRole('button', { name: 'Confirm & Start Session' })).toBeDisabled();
    expect(apiClient.post).not.toHaveBeenCalled();
  });

  it('blocks session start when quoteReference is missing or quote rate/duration mismatches selection', async () => {
    const rateA = { id: 'rate-a', name: 'Standard', hourlyRate: 100, isActive: true, isDefault: true };
    const rateB = { id: 'rate-b', name: 'VIP', hourlyRate: 200, isActive: true, isDefault: false };
    responses['/sessions/rates'] = [rateA, rateB];
    responses['/sessions/calculate-price'] = {
      pricingType: 'HOURLY',
      durationMinutes: 60,
      rateId: 'rate-a',
      totalAmount: 100,
      quoteReference: null,
      quoteExpiresAtUtc: new Date(Date.now() + 180_000).toISOString(),
    };

    renderSessions({ customer: true });
    fireEvent.click(await screen.findByRole('button', { name: 'Start Session' }));

    expect(await screen.findByText(/Quote reference is missing/)).toBeVisible();
    const submitBtn = screen.getByRole('button', { name: 'Confirm & Start Session' });
    expect(submitBtn).toBeDisabled();

    // Now return a quote belonging to rate-b while rate-a is selected -> mismatch blocks Start
    responses['/sessions/calculate-price'] = {
      pricingType: 'HOURLY',
      durationMinutes: 60,
      rateId: 'rate-b',
      totalAmount: 200,
      quoteReference: 'GCMS-Q.wrong-rate',
      quoteExpiresAtUtc: new Date(Date.now() + 180_000).toISOString(),
    };
    fireEvent.click(screen.getByRole('button', { name: 'Refresh quote' }));
    expect(await screen.findByText(/Selected hourly rate no longer matches the quote/)).toBeVisible();
    expect(submitBtn).toBeDisabled();
    expect(apiClient.post).not.toHaveBeenCalled();
  });

  it('reports unavailable customer wallet data in Session Manager', async () => {
    responses['/customers/customer-1/wallet'] = null;
    renderSessions({ customer: true });
    fireEvent.click(await screen.findByRole('button', { name: 'Start Session' }));
    expect(await screen.findByText(/Customer wallet status is unavailable/)).toHaveAttribute('role', 'status');
    expect(screen.queryByRole('option', { name: /Prepaid Wallet \(INR 0\.00\)/ })).toBeNull();
  });

  it('enables WALLET_NOW settlement option when registered customer wallet is loaded while keeping guest sessions blocked', async () => {
    responses['/sessions/rates'] = [{ id: 'rate-a', name: 'Standard', hourlyRate: 100, isActive: true, isDefault: true }];
    responses['/customers/customer-1/wallet'] = {
      provisioned: true,
      walletId: 'wal-1',
      customerId: 'customer-1',
      customerCode: 'CUST-1',
      customerName: 'Anika Rao',
      customerIsActive: true,
      currency: 'INR',
      balance: 500,
      status: 'ACTIVE',
    };
    responses['/sessions/calculate-price'] = {
      pricingType: 'HOURLY',
      durationMinutes: 60,
      rateId: 'rate-a',
      totalAmount: 100,
      quoteReference: 'GCMS-Q.valid-wallet',
      quoteExpiresAtUtc: new Date(Date.now() + 180_000).toISOString(),
    };

    const { unmount } = (renderSessions({ customer: true }), { unmount: () => {} });
    fireEvent.click(await screen.findByRole('button', { name: 'Start Session' }));
    const walletOpt = await screen.findByRole('option', { name: /Prepaid Wallet \(INR 500\.00\)/i }) as HTMLOptionElement;
    expect(walletOpt.disabled).toBe(false);
    unmount();

    cleanup();
    renderSessions({ customer: false });
    fireEvent.click(await screen.findByRole('button', { name: 'Start Session' }));
    const guestWalletOpt = await screen.findByRole('option', { name: /Prepaid Wallet \(Select customer\)/i }) as HTMLOptionElement;
    expect(guestWalletOpt.disabled).toBe(true);
  });
});
