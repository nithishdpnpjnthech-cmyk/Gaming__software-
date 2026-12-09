import { describe, it, expect, vi, beforeEach } from 'vitest';
import { render, screen, fireEvent, waitFor } from '@testing-library/react';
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
  listInvoices: vi.fn(),
  listPaymentHistory: vi.fn(),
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
});

