import { describe, it, expect, vi, beforeEach, afterEach } from 'vitest';
import { render, screen, fireEvent, waitFor, within, act, cleanup } from '@testing-library/react';
import { MemoryRouter } from 'react-router-dom';
import { QueryClient, QueryClientProvider } from '@tanstack/react-query';
import { App } from '../../../AdminDashboard/src/App';
import { useAuth as useShellAuth } from '../../../shared-ui/src/store';
import { BillingPage } from '../BillingPage';
import { SessionsPage } from '../SessionsPage';
import { apiClient } from '../../services/api';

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

});

const station = { id: 'dev-1', deviceCode: 'PC-01', displayName: 'Station 1', registrationStatus: 'APPROVED', isOnline: true };
const spare = { ...station, id: 'dev-2', deviceCode: 'PC-02', displayName: 'Station 2' };
const activeSession = {
  id: 'sess-1', deviceId: station.id, deviceCode: station.deviceCode, deviceDisplayName: station.displayName,
  customerName: 'Aarav', sessionStatus: 'ACTIVE', paymentStatus: 'PARTIALLY_PAID',
  allocatedDurationMinutes: 60, remainingSeconds: 3500, totalAmount: 100, endTimeUtc: '2026-12-05T12:00:00Z',
};
const extension = {
  id: 'ext-1', deviceCode: station.deviceCode, customerName: 'Aarav', requestedDurationMinutes: 30, calculatedAmount: 50,
};
const selectedCustomer = { id: 'customer-1', name: 'Anika Rao', phone: '9876543210' };

function renderSessions({ app = false, customer = false } = {}) {
  const client = new QueryClient({ defaultOptions: { queries: { retry: false } } });
  render(
    <QueryClientProvider client={client}>
      <MemoryRouter initialEntries={[{ pathname: '/sessions/manage', state: customer ? { customer: selectedCustomer } : null }]}>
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
      '/sessions/extension-requests/pending': [extension], '/sessions/calculate-price': { totalAmount: 50 },
    };
    vi.mocked(apiClient.get).mockImplementation(async (path: string) => {
      const data = responses[path];
      if (data instanceof Error) throw data;
      return { data: data ?? [] };
    });
    vi.spyOn(window, 'confirm').mockReturnValue(true);
  });

  afterEach(() => {
    cleanup();
    useShellAuth.getState().signOut();
    localStorage.removeItem('gcms_token');
    vi.restoreAllMocks();
  });

  it('loads a direct visit despite a failed cafe snapshot and shows both Operations links', async () => {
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
    expect(operations.getByRole('link', { name: 'Sessions' })).toHaveAttribute('href', '/sessions');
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
    expect(apiClient.post).toHaveBeenCalledTimes(1);
    expect(apiClient.post).toHaveBeenCalledWith('/sessions/start', expect.objectContaining({
      deviceId: spare.id, customerId: selectedCustomer.id, customerName: selectedCustomer.name, customerPhone: selectedCustomer.phone,
    }));
    await act(async () => { finish(); });
    await waitFor(() => expect(confirmStart).not.toBeInTheDocument());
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

  it('refreshes the server timer on live lifecycle changes, including when the last session ends', async () => {
    renderSessions();
    expect(await screen.findByText('00:58:20')).toBeVisible();
    const paused = { ...activeSession, sessionStatus: 'PAUSED', remainingSeconds: 3499 };
    responses['/sessions/active'] = [paused];
    act(() => { hubHandlers.get('ActiveSessionsUpdated')!([paused]); });
    expect(await screen.findByText('00:58:19')).toBeVisible();
    expect(screen.getByRole('button', { name: 'Resume' })).toBeEnabled();
    responses['/sessions/active'] = [];
    act(() => { hubHandlers.get('ActiveSessionsUpdated')!([]); });
    expect(await screen.findByText('No active sessions.')).toBeVisible();
  });
});
