import { describe, it, expect, vi, beforeEach } from 'vitest';
import { act, render, screen, fireEvent, waitFor } from '@testing-library/react';
import { MemoryRouter } from 'react-router-dom';
import { CustomerPage } from '../customerPage';
import { UsersPage } from '../UsersPage';
import { RolesPage } from '../RolesPage';
import { apiClient } from '../../services/api';
import { listInvoices, listPaymentHistory } from '../../services/session-billing-api';

const authState = {
  user: {
    id: 'owner-1',
    username: 'owner',
    roles: ['SUPER_ADMIN'],
  },
};

vi.mock('../../contexts/AuthContext', () => ({
  useAuth: () => authState,
}));

vi.mock('../../services/api', () => ({
  apiClient: {
    get: vi.fn(),
    post: vi.fn(),
    put: vi.fn(),
  },
}));

vi.mock('../../services/session-billing-api', () => ({
  createIdempotencyKey: () => 'wallet-test-key-1',
  listInvoices: vi.fn(),
  listPaymentHistory: vi.fn(),
  PREPAID_WALLET_STATUS: {
    available: true,
    label: 'Prepaid Wallet',
    detail: 'Prepaid customer wallets are persisted in PostgreSQL with idempotent cash top-ups, invoice debits, and refunds.',
  },
  resolveInvoicePaidAmount: (inv: any) => inv.paidAmount ?? 0,
  resolveInvoiceRemainingBalance: (inv: any) => inv.remainingBalance ?? Math.max(0, (inv.totalAmount ?? 0) - (inv.paidAmount ?? 0)),
}));

describe('CustomerPage integration', () => {
  beforeEach(() => {
    vi.clearAllMocks();
    authState.user = { id: 'admin-1', username: 'manager', roles: ['ADMIN'] };
    (listInvoices as any).mockResolvedValue([]);
    (listPaymentHistory as any).mockResolvedValue([]);
  });

  it('validates customer fields, creates customer, refreshes list, and shows duplicate errors', async () => {
    const alice = {
      id: 'cust-1',
      customerCode: 'CUST-0001',
      name: 'Alice Gamer',
      phone: '+91 9876543210',
      email: 'alice@example.com',
      isActive: true,
    };

    (apiClient.get as any)
      .mockResolvedValueOnce({ data: [] })
      .mockResolvedValueOnce({ data: [alice] })
      .mockResolvedValueOnce({ data: [] }); // sessions for selected alice
    (apiClient.post as any).mockResolvedValueOnce({ data: alice });

    render(
      <MemoryRouter>
        <CustomerPage />
      </MemoryRouter>
    );

    await screen.findByText('No customers found.');

    fireEvent.click(screen.getByText('Save customer'));
    expect(await screen.findByRole('alert')).toHaveTextContent('Enter a customer name.');
    expect(apiClient.post).not.toHaveBeenCalled();

    fireEvent.change(screen.getByLabelText('Name'), { target: { value: 'Alice Gamer' } });
    fireEvent.change(screen.getByLabelText('Phone'), { target: { value: '123' } });
    fireEvent.click(screen.getByText('Save customer'));
    expect(await screen.findByRole('alert')).toHaveTextContent('valid phone number');

    fireEvent.change(screen.getByLabelText('Phone'), { target: { value: '+91 9876543210' } });
    fireEvent.change(screen.getByLabelText('Email'), { target: { value: 'bad-email' } });
    fireEvent.click(screen.getByText('Save customer'));
    expect(await screen.findByRole('alert')).toHaveTextContent('valid email address');

    fireEvent.change(screen.getByLabelText('Email'), { target: { value: 'alice@example.com' } });
    fireEvent.click(screen.getByText('Save customer'));

    await waitFor(() => expect(apiClient.post).toHaveBeenCalledWith('/customers', {
      name: 'Alice Gamer',
      phone: '+91 9876543210',
      email: 'alice@example.com',
      isActive: true,
    }));
    expect(await screen.findByText('Customer saved.')).toBeTruthy();

    fireEvent.click(screen.getByText('New customer'));
    (apiClient.post as any).mockRejectedValueOnce({ response: { status: 409, data: { message: 'Customer email already registered.' } } });
    fireEvent.change(screen.getByLabelText('Name'), { target: { value: 'Duplicate Alice' } });
    fireEvent.change(screen.getByLabelText('Email'), { target: { value: 'alice@example.com' } });
    fireEvent.click(screen.getByText('Save customer'));
    expect(await screen.findByRole('alert')).toHaveTextContent('Customer email already registered.');
  });

  it('supports search, page-size pagination, and persisted session/invoice/payment history', async () => {
    const page1Customers = Array.from({ length: 10 }, (_, idx) => ({
      id: `cust-${idx + 1}`,
      customerCode: `CUST-${100 + idx}`,
      name: `Player ${idx + 1}`,
      phone: `999990000${idx}`,
      email: `p${idx + 1}@gcms.test`,
      isActive: true,
    }));

    (apiClient.get as any).mockImplementation((url: string, config?: any) => {
      if (url === '/customers') {
        const offset = config?.params?.offset ?? 0;
        return Promise.resolve({ data: offset === 0 ? page1Customers : [] });
      }
      if (url === '/customers/cust-1/sessions') {
        return Promise.resolve({
          data: [{ id: 'sess-1', status: 'COMPLETED', startedAt: '2026-12-08T10:00:00Z', totalAmount: 250 }],
        });
      }
      return Promise.resolve({ data: [] });
    });

    (listInvoices as any).mockResolvedValue([
      { id: 'inv-1', invoiceNumber: 'INV-2026-0001', invoiceStatus: 'PAID', totalAmount: 250, paidAmount: 250, remainingBalance: 0 },
    ]);
    (listPaymentHistory as any).mockResolvedValue([
      {
        id: 'pay-1',
        invoiceId: 'inv-1',
        invoiceNumber: 'INV-2026-0001',
        paymentMethod: 'CASH',
        paymentStatus: 'PAID',
        paymentReference: 'CASH-REF-01',
        currency: 'INR',
        amount: 250,
        paidAt: '2026-12-08T11:00:00Z',
      },
    ]);

    render(
      <MemoryRouter>
        <CustomerPage />
      </MemoryRouter>
    );

    expect(await screen.findByText('Player 1')).toBeTruthy();

    fireEvent.change(screen.getByLabelText('Customer page size'), { target: { value: '10' } });
    await waitFor(() =>
      expect(apiClient.get).toHaveBeenCalledWith('/customers', expect.objectContaining({
        params: { search: '', offset: 0, limit: 10 },
      }))
    );

    fireEvent.click(screen.getByText('Next'));
    await waitFor(() =>
      expect(apiClient.get).toHaveBeenCalledWith('/customers', expect.objectContaining({
        params: { search: '', offset: 10, limit: 10 },
      }))
    );

    fireEvent.click(screen.getByText('Previous'));
    await screen.findByText('Player 1');
    fireEvent.click(screen.getByText('Player 1'));

    expect(await screen.findByText(/INV-2026-0001 · PAID/)).toBeTruthy();
    expect(screen.getByText(/Total ₹250.00 · Paid ₹250.00 · Balance ₹0.00/)).toBeTruthy();
    expect(screen.getByText(/CASH-REF-01/)).toBeTruthy();
    expect(screen.getByText('INR 250.00')).toBeTruthy();
  });
});

describe('UsersPage and RolesPage staff/RBAC integration', () => {
  beforeEach(() => {
    vi.clearAllMocks();
  });

  it('allows SUPER_ADMIN to list, create, edit role and toggle status with Owner/Manager/Cashier labels', async () => {
    authState.user = { id: 'owner-1', username: 'owner', roles: ['SUPER_ADMIN'] };
    const existingUsers = [
      { id: 'u-1', username: 'owner', email: 'owner@cafe.test', roles: ['SUPER_ADMIN'], isActive: true, createdAt: '2026-12-01T00:00:00Z' },
      { id: 'u-2', username: 'cashier1', email: 'c1@cafe.test', roles: ['STAFF'], isActive: true, createdAt: '2026-12-02T00:00:00Z' },
    ];
    (apiClient.get as any).mockResolvedValue({ data: existingUsers });
    (apiClient.post as any).mockResolvedValue({ data: { id: 'u-3', username: 'mgr1', roles: ['ADMIN'] } });
    (apiClient.put as any).mockResolvedValue({ data: {} });

    render(<UsersPage />);
    expect(await screen.findByText('SUPER_ADMIN (Owner)')).toBeTruthy();
    expect(screen.getByText('STAFF (Cashier)')).toBeTruthy();

    fireEvent.click(screen.getByText('Add Staff / Admin'));
    fireEvent.change(screen.getByLabelText('New username'), { target: { value: 'mgr1' } });
    fireEvent.change(screen.getByLabelText('New email'), { target: { value: 'mgr1@cafe.test' } });
    fireEvent.change(screen.getByLabelText('New password'), { target: { value: 'StrongPass1!' } });
    fireEvent.change(screen.getByLabelText('New user role'), { target: { value: 'ADMIN' } });
    fireEvent.click(screen.getByText('Create Account'));

    await waitFor(() => expect(apiClient.post).toHaveBeenCalledWith('/users', {
      username: 'mgr1',
      email: 'mgr1@cafe.test',
      password: 'StrongPass1!',
      roles: ['ADMIN'],
    }));

    const editButtons = screen.getAllByRole('button', { name: /Edit/i });
    fireEvent.click(editButtons[1]);
    fireEvent.change(screen.getByLabelText('Edit user role'), { target: { value: 'ADMIN' } });
    fireEvent.click(screen.getByText('Save Changes'));

    await waitFor(() => expect(apiClient.put).toHaveBeenCalledWith('/users/u-2', {
      email: 'c1@cafe.test',
      isActive: true,
      roles: ['ADMIN'],
    }));
  });

  it('prevents ADMIN (Manager) from modifying SUPER_ADMIN/ADMIN accounts or assigning privileged roles', async () => {
    authState.user = { id: 'mgr-1', username: 'manager', roles: ['ADMIN'] };
    (apiClient.get as any).mockResolvedValue({
      data: [
        { id: 'u-1', username: 'owner', email: 'owner@cafe.test', roles: ['SUPER_ADMIN'], isActive: true, createdAt: '2026-12-01T00:00:00Z' },
        { id: 'u-2', username: 'cashier1', email: 'c1@cafe.test', roles: ['STAFF'], isActive: true, createdAt: '2026-12-02T00:00:00Z' },
      ],
    });

    render(<UsersPage />);
    await screen.findByText('owner');

    const editButtons = screen.getAllByRole('button', { name: /Edit/i });
    expect((editButtons[0] as HTMLButtonElement).disabled).toBe(true);
    expect((editButtons[1] as HTMLButtonElement).disabled).toBe(false);

    fireEvent.click(screen.getByText('Add Staff / Admin'));
    const roleOptions = Array.from((screen.getByLabelText('New user role') as HTMLSelectElement).options).map(o => o.value);
    expect(roleOptions).toEqual(['STAFF']);
  });

  it('renders RolesPage role titles Owner, Manager, Cashier and handles fetch errors', async () => {
    (apiClient.get as any).mockResolvedValueOnce({
      data: [
        { id: 'r-1', code: 'SUPER_ADMIN', name: 'Super Admin', isSystemRole: true, permissions: ['users.manage'] },
        { id: 'r-2', code: 'ADMIN', name: 'Administrator', isSystemRole: true, permissions: ['sessions.manage'] },
        { id: 'r-3', code: 'STAFF', name: 'Staff', isSystemRole: true, permissions: ['sessions.read'] },
      ],
    });

    const { unmount } = render(<RolesPage />);
    expect(await screen.findByText('UI Role: Owner')).toBeTruthy();
    expect(screen.getByText('UI Role: Manager')).toBeTruthy();
    expect(screen.getByText('UI Role: Cashier')).toBeTruthy();
    unmount();

    (apiClient.get as any).mockRejectedValueOnce({ response: { status: 403, data: { message: 'Forbidden' } } });
    render(<RolesPage />);
    expect(await screen.findByRole('alert')).toHaveTextContent("You don't have permission for this action");
  });

  it('supports CustomerPage wallet provision, cash top-up, and K04 permission matrix rendering on RolesPage', async () => {
    const alice = {
      id: 'cust-1',
      customerCode: 'CUST-0001',
      name: 'Alice Gamer',
      phone: '+91 9876543210',
      email: 'alice@example.com',
      isActive: true,
    };

    (apiClient.get as any).mockImplementation((url: string) => {
      if (url === '/customers') return Promise.resolve({ data: [alice] });
      if (url === '/customers/cust-1/wallet') {
        return Promise.resolve({
          data: {
            provisioned: true,
            walletId: 'wal-1',
            customerId: 'cust-1',
            customerCode: 'CUST-0001',
            customerName: 'Alice Gamer',
            customerIsActive: true,
            currency: 'INR',
            balance: 250,
            status: 'ACTIVE',
          },
        });
      }
      if (url === '/customers/cust-1/wallet/transactions') {
        return Promise.resolve({
          data: {
            totalCount: 1,
            offset: 0,
            limit: 25,
            items: [
              {
                id: 'wtx-1',
                walletId: 'wal-1',
                customerId: 'cust-1',
                transactionType: 'TOP_UP',
                amount: 250,
                balanceBefore: 0,
                balanceAfter: 250,
                currency: 'INR',
                paymentMethod: 'CASH',
                referenceCode: 'RCPT-1',
                reason: 'Initial deposit',
                idempotencyKey: 'wallet-test-key-1',
                createdAtUtc: '2026-12-09T07:00:00Z',
              },
            ],
          },
        });
      }
      return Promise.resolve({ data: [] });
    });

    (apiClient.post as any).mockResolvedValue({
      data: {
        wallet: {
          provisioned: true,
          walletId: 'wal-1',
          customerId: 'cust-1',
          customerCode: 'CUST-0001',
          customerName: 'Alice Gamer',
          customerIsActive: true,
          currency: 'INR',
          balance: 400,
          status: 'ACTIVE',
        },
        transaction: {
          id: 'wtx-2',
          walletId: 'wal-1',
          customerId: 'cust-1',
          transactionType: 'TOP_UP',
          amount: 150,
          balanceBefore: 250,
          balanceAfter: 400,
          currency: 'INR',
          paymentMethod: 'CASH',
          idempotencyKey: 'wallet-test-key-1',
          createdAtUtc: '2026-12-09T07:05:00Z',
        },
        idempotentReplay: false,
      },
    });

    const { unmount } = render(
      <MemoryRouter>
        <CustomerPage />
      </MemoryRouter>
    );

    fireEvent.click(await screen.findByText('Alice Gamer'));
    expect(await screen.findByText(/INR 250.00/)).toBeTruthy();
    expect(await screen.findByText(/Initial deposit/)).toBeTruthy();

    fireEvent.change(screen.getByLabelText('Wallet top-up amount'), { target: { value: '150' } });
    fireEvent.click(screen.getByText('Top up cash'));
    await waitFor(() =>
      expect(apiClient.post).toHaveBeenCalledWith('/customers/cust-1/wallet/top-ups', expect.objectContaining({
        amount: 150,
        idempotencyKey: 'wallet-test-key-1',
      }))
    );
    unmount();

    (apiClient.get as any).mockImplementation((url: string) => {
      if (url === '/roles') return Promise.resolve({ data: [] });
      if (url === '/roles/matrix') {
        return Promise.resolve({
          data: [
            {
              area: 'Inventory Reports',
              operation: 'View stock & retail valuation',
              backendEndpoint: 'GET /api/reports/inventory',
              superAdminAllowed: true,
              adminAllowed: true,
              staffAllowed: false,
              notes: 'STAFF receives 403.',
            },
          ],
        });
      }
      return Promise.resolve({ data: [] });
    });
    render(<RolesPage />);
    expect(await screen.findByText('K04 Backend & UI Capability Matrix')).toBeTruthy();
    expect(await screen.findByText('Inventory Reports')).toBeTruthy();
  });

  it('supports CustomerPage status filtering, sorting, total-count server pagination, and paged UsersPage filtering', async () => {
    authState.user = { id: 'owner-1', username: 'owner', roles: ['SUPER_ADMIN'] };
    const page1 = Array.from({ length: 10 }, (_, idx) => ({
      id: `c-${idx + 1}`,
      customerCode: `CUST-${200 + idx}`,
      name: `Gamer ${idx + 1}`,
      phone: `988880000${idx}`,
      email: `g${idx + 1}@gcms.test`,
      isActive: true,
    }));

    (apiClient.get as any).mockImplementation((url: string, config?: any) => {
      if (url === '/customers') {
        return Promise.resolve({
          data: page1,
          headers: { 'x-total-count': '15' },
        });
      }
      if (url === '/users') {
        return Promise.resolve({
          data: [
            { id: 'u-1', username: 'cashier1', email: 'c1@cafe.test', roles: ['STAFF'], isActive: true, createdAt: '2026-12-01T00:00:00Z' },
          ],
          headers: { 'x-total-count': '12' },
        });
      }
      return Promise.resolve({ data: [], headers: {} });
    });

    const { unmount } = render(
      <MemoryRouter>
        <CustomerPage />
      </MemoryRouter>
    );

    fireEvent.change(screen.getByLabelText('Customer page size'), { target: { value: '10' } });
    expect(await screen.findByText('Page 1 of 2 · 15 total (10 shown)')).toBeTruthy();

    fireEvent.change(screen.getByLabelText('Customer status filter'), { target: { value: 'INACTIVE' } });
    fireEvent.change(screen.getByLabelText('Customer sort order'), { target: { value: 'name:desc' } });
    await waitFor(() =>
      expect(apiClient.get).toHaveBeenCalledWith('/customers', expect.objectContaining({
        params: expect.objectContaining({ isActive: false, sortBy: 'name', sortDir: 'desc', offset: 0 }),
      }))
    );
    unmount();

    render(<UsersPage />);
    expect(await screen.findByText('12 total records')).toBeTruthy();
    expect(screen.getByText('Page 1 of 1 · 12 total (1 shown)')).toBeTruthy();

    fireEvent.change(screen.getByLabelText('Filter by role'), { target: { value: 'STAFF' } });
    fireEvent.change(screen.getByLabelText('Filter by status'), { target: { value: 'ACTIVE' } });
    fireEvent.change(screen.getByLabelText('Sort staff'), { target: { value: 'created:desc' } });
    await waitFor(() =>
      expect(apiClient.get).toHaveBeenCalledWith('/users', expect.objectContaining({
        params: expect.objectContaining({ role: 'STAFF', isActive: true, sortBy: 'created', sortDir: 'desc', offset: 0, limit: 25 }),
      }))
    );
  });

  it('hides customer create/edit and disables staff management actions for STAFF (Cashier)', async () => {
    authState.user = { id: 'staff-1', username: 'cashier1', roles: ['STAFF'] };
    (apiClient.get as any).mockImplementation((url: string) => {
      if (url === '/customers') {
        return Promise.resolve({
          data: [{ id: 'c-1', customerCode: 'CUST-1', name: 'Read Only Player', phone: '9999999999', email: 'ro@test.com', isActive: true }],
          headers: { 'x-total-count': '1' },
        });
      }
      if (url === '/users') {
        return Promise.resolve({
          data: [{ id: 'u-1', username: 'owner', email: 'owner@cafe.test', roles: ['SUPER_ADMIN'], isActive: true, createdAt: '2026-12-01T00:00:00Z' }],
          headers: { 'x-total-count': '1' },
        });
      }
      return Promise.resolve({ data: [], headers: {} });
    });

    const { unmount } = render(
      <MemoryRouter>
        <CustomerPage />
      </MemoryRouter>
    );
    expect(await screen.findByText('Read Only Player')).toBeTruthy();
    expect(screen.queryByText('Register customer')).toBeNull();
    expect(screen.queryByText('Save customer')).toBeNull();
    unmount();

    render(<UsersPage />);
    expect(await screen.findByText('owner')).toBeTruthy();
    expect(screen.queryByText('Add Staff / Admin')).toBeNull();
    expect((screen.getByRole('button', { name: /Edit/i }) as HTMLButtonElement).disabled).toBe(true);
    expect((screen.getByRole('button', { name: /Deactivate/i }) as HTMLButtonElement).disabled).toBe(true);
  });

  it('filters CustomerPage wallet transactions by type via backend params', async () => {
    authState.user = { id: 'owner-1', username: 'owner', roles: ['SUPER_ADMIN'] };
    const alice = { id: 'cust-1', customerCode: 'CUST-0001', name: 'Alice Gamer', phone: '+91 9876543210', email: 'alice@example.com', isActive: true };
    (apiClient.get as any).mockImplementation((url: string, config?: any) => {
      if (url === '/customers') return Promise.resolve({ data: [alice], headers: { 'x-total-count': '1' } });
      if (url === '/customers/cust-1/wallet') {
        return Promise.resolve({ data: { provisioned: true, walletId: 'w-1', customerId: 'cust-1', customerCode: 'CUST-0001', customerName: 'Alice Gamer', customerIsActive: true, currency: 'INR', balance: 300, status: 'ACTIVE' } });
      }
      if (url === '/customers/cust-1/wallet/transactions') {
        return Promise.resolve({ data: { totalCount: 1, offset: config?.params?.offset ?? 0, limit: 25, items: [] } });
      }
      return Promise.resolve({ data: [], headers: {} });
    });

    render(
      <MemoryRouter>
        <CustomerPage />
      </MemoryRouter>
    );
    fireEvent.click(await screen.findByText('Alice Gamer'));
    fireEvent.change(await screen.findByLabelText('Wallet transaction type filter'), { target: { value: 'DEBIT' } });
    await waitFor(() =>
      expect(apiClient.get).toHaveBeenCalledWith('/customers/cust-1/wallet/transactions', expect.objectContaining({
        params: expect.objectContaining({ offset: 0, type: 'DEBIT' }),
      }))
    );
  });

  it('keeps a late wallet top-up response with the customer it belongs to', async () => {
    const alice = { id: 'cust-a', name: 'Alice Gamer', isActive: true };
    const bri = { id: 'cust-b', name: 'Bri Gamer', isActive: true };
    const wallet = (customerId: string, balance: number) => ({ customerId, balance, status: 'ACTIVE', currency: 'INR', provisioned: true });
    vi.mocked(apiClient.get).mockImplementation(async (url: string) => {
      if (url === '/customers') return { data: [alice, bri], headers: {} };
      if (url === '/customers/cust-a/wallet') return { data: wallet(alice.id, 10) };
      if (url === '/customers/cust-b/wallet') return { data: wallet(bri.id, 20) };
      if (url.endsWith('/wallet/transactions')) return { data: { items: [], totalCount: 0 } };
      return { data: [], headers: {} };
    });
    let confirmTopUp!: (value: { data: { wallet: ReturnType<typeof wallet> } }) => void;
    vi.mocked(apiClient.post).mockImplementationOnce(() => new Promise(resolve => { confirmTopUp = resolve; }));
    render(<MemoryRouter><CustomerPage /></MemoryRouter>);
    fireEvent.click(await screen.findByRole('button', { name: /Alice Gamer/ }));
    expect(await screen.findByText('INR 10.00')).toBeVisible();
    fireEvent.change(screen.getByLabelText('Wallet top-up amount'), { target: { value: '5.50' } });
    fireEvent.click(screen.getByRole('button', { name: 'Top up cash' }));
    expect(apiClient.post).toHaveBeenCalledWith('/customers/cust-a/wallet/top-ups', expect.objectContaining({ amount: 5.5 }));
    fireEvent.click(screen.getByRole('button', { name: /Bri Gamer/ }));
    expect(await screen.findByText('INR 20.00')).toBeVisible();
    await act(async () => { confirmTopUp({ data: { wallet: wallet(alice.id, 15.5) } }); });
    expect(screen.getByText('INR 20.00')).toBeVisible();
    expect(screen.queryByText(/Wallet credited/)).toBeNull();
    expect(screen.getByLabelText('Wallet top-up amount')).toHaveValue(null);
  });

  it('shows unavailable membership, loyalty and wallet history without a false empty ledger', async () => {
    authState.user = { id: 'owner-1', username: 'owner', roles: ['SUPER_ADMIN'] };
    vi.mocked(apiClient.get).mockImplementation(async (url: string) => {
      if (url === '/customers') return { data: [{ id: 'cust-1', name: 'Alice Gamer', isActive: true }], headers: {} };
      if (url.endsWith('/wallet')) return { data: { customerId: 'cust-1', provisioned: true, status: 'ACTIVE', currency: 'INR', balance: 137 }, headers: {} };
      if (url.endsWith('/wallet/transactions')) return { data: null, headers: {} };
      return { data: [], headers: {} };
    });
    render(<MemoryRouter><CustomerPage /></MemoryRouter>);
    fireEvent.click(await screen.findByText('Alice Gamer'));
    expect(screen.getByText(/Membership plans and loyalty balances are unavailable/)).toBeVisible();
    expect(await screen.findByText(/Wallet ledger unavailable/)).toHaveAttribute('role', 'alert');
    expect(screen.getByText('INR 137.00')).toBeVisible();
    expect(screen.queryByText('No wallet transactions recorded yet.')).toBeNull();
  });

  it('shows an unavailable wallet response without displaying a zero balance or offering provisioning', async () => {
    authState.user = { id: 'owner-1', username: 'owner', roles: ['SUPER_ADMIN'] };
    const alice = { id: 'cust-1', customerCode: 'CUST-0001', name: 'Alice Gamer', isActive: true };
    vi.mocked(apiClient.get).mockImplementation(async (url: string) => {
      if (url === '/customers') return { data: [alice], headers: { 'x-total-count': '1' } };
      if (url === '/customers/cust-1/wallet') throw new Error('Wallet service unavailable');
      return { data: [], headers: {} };
    });
    render(<MemoryRouter><CustomerPage /></MemoryRouter>);
    fireEvent.click(await screen.findByText('Alice Gamer'));
    expect(await screen.findByText('Wallet service unavailable')).toHaveAttribute('role', 'alert');
    expect(screen.queryByText('INR 0.00')).toBeNull();
    expect(screen.queryByText('NOT_PROVISIONED')).toBeNull();
    expect(screen.queryByRole('button', { name: 'Provision Wallet' })).toBeNull();
  });
});

