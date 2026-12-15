import { describe, it, expect, vi, beforeEach } from 'vitest';
import { render, screen, fireEvent, waitFor } from '@testing-library/react';
import { SettingsPage } from '../SettingsPage';
import { AuditLogsPage } from '../AuditLogsPage';
import { NotificationsPage } from '../NotificationsPage';
import { ReportsPage } from '../ReportsPage';
import { apiClient } from '../../services/api';
import { fetchSessionPriceQuote } from '../../services/session-billing-api';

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
  fetchSessionPriceQuote: vi.fn(),
}));

describe('Tasks 8-12 Settings Pricing, Policies, Audit, Notifications, Reports', () => {
  beforeEach(() => {
    vi.clearAllMocks();
    authState.user = { id: 'owner-1', username: 'owner', roles: ['SUPER_ADMIN'] };
  });

  it('SettingsPage loads pricing rates/packages, creates & toggles rate, saves policies, and enforces read-only policies for ADMIN', async () => {
    const rateRow = {
      id: 'rate-1',
      name: 'VIP Lounge',
      description: 'RTX PC',
      hourlyRate: 150,
      weekendRate: 180,
      peakRate: null,
      peakStartHour: null,
      peakEndHour: null,
      minimumCharge: 50,
      isActive: true,
      isDefault: false,
    };

    (apiClient.get as any).mockImplementation((url: string) => {
      if (url === '/settings') {
        return Promise.resolve({
          data: {
            cafe_name: '"Arena One"',
            heartbeat_interval_seconds: '5',
            heartbeat_timeout_seconds: '20',
            max_pending_devices: '25',
            token_expiry_minutes: '60',
            'billing.tax_percent': '18',
            'billing.tax_method': '"EXCLUSIVE"',
          },
        });
      }
      if (url === '/pricing/rates') return Promise.resolve({ data: [rateRow] });
      if (url === '/pricing/packages') return Promise.resolve({ data: [] });
      return Promise.resolve({ data: {} });
    });
    (apiClient.post as any).mockResolvedValue({ data: rateRow });
    (apiClient.put as any).mockResolvedValue({ data: {} });
    (fetchSessionPriceQuote as any).mockResolvedValue({
      appliedRateName: 'VIP Lounge',
      baseAmount: 150,
      gstPercentage: 18,
      taxMethod: 'EXCLUSIVE',
      taxAmount: 27,
      totalAmount: 177,
    });

    const { unmount } = render(<SettingsPage />);
    expect((await screen.findAllByText('VIP Lounge')).length).toBeGreaterThanOrEqual(1);

    fireEvent.change(screen.getByLabelText('Rate name'), { target: { value: 'Night Owl' } });
    fireEvent.change(screen.getByLabelText('Hourly rate'), { target: { value: '90' } });
    fireEvent.click(screen.getByText('Create Rate'));
    await waitFor(() =>
      expect(apiClient.post).toHaveBeenCalledWith('/pricing/rates', expect.objectContaining({
        name: 'Night Owl',
        hourlyRate: 90,
        isActive: true,
      }))
    );

    fireEvent.click(screen.getByText('Disable Rate'));
    await waitFor(() =>
      expect(apiClient.put).toHaveBeenCalledWith('/pricing/rates/rate-1', expect.objectContaining({
        name: 'VIP Lounge',
        isActive: false,
      }))
    );

    fireEvent.click(screen.getByText('Save Settings'));
    await waitFor(() => expect(apiClient.put).toHaveBeenCalledWith('/settings/max_pending_devices', JSON.stringify('25')));
    expect(apiClient.put).toHaveBeenCalledWith('/settings/token_expiry_minutes', JSON.stringify('60'));

    fireEvent.change(screen.getByLabelText('Verification rate'), { target: { value: 'rate-1' } });
    fireEvent.click(screen.getByText('Verify live quote'));
    await waitFor(() =>
      expect(fetchSessionPriceQuote).toHaveBeenCalledWith({
        pricingType: 'HOURLY',
        durationMinutes: 60,
        rateId: 'rate-1',
      })
    );
    expect(await screen.findByText('₹177.00')).toBeTruthy();
    unmount();

    // ADMIN (Manager) sees read-only policy/tax configuration but still manages pricing rates
    authState.user = { id: 'mgr-1', username: 'manager', roles: ['ADMIN'] };
    render(<SettingsPage />);
    expect(await screen.findByText('Current Tax Configuration (Read-Only)')).toBeTruthy();
    expect(screen.getByText('Pricing Rates & Packages')).toBeTruthy();
    expect(screen.queryByText('Save Settings')).toBeNull();
    expect(screen.queryByText('Save tax settings')).toBeNull();
  });

  it('AuditLogsPage filters by target/action/search, paginates server-side, and handles 403', async () => {
    (apiClient.get as any).mockResolvedValueOnce({
      data: [
        {
          id: 'log-1',
          userId: 'u-1',
          username: 'owner',
          action: 'SESSION_RATE_CREATED',
          targetType: 'SessionRate',
          targetId: '12345678-0000-0000-0000-000000000000',
          details: '{"Name":"VIP"}',
          occurredAt: '2026-12-09T07:00:00Z',
        },
      ],
    });

    const { unmount } = render(<AuditLogsPage />);
    expect((await screen.findAllByText('SESSION_RATE_CREATED')).length).toBeGreaterThanOrEqual(1);

    fireEvent.change(screen.getByLabelText('Audit target type'), { target: { value: 'SessionRate' } });
    fireEvent.change(screen.getByLabelText('Audit from date'), { target: { value: '2026-12-01' } });
    fireEvent.change(screen.getByLabelText('Audit to date'), { target: { value: '2026-12-09' } });
    await waitFor(() =>
      expect(apiClient.get).toHaveBeenCalledWith('/devices/logs/audit', expect.objectContaining({
        params: expect.objectContaining({
          targetType: 'SessionRate',
          offset: 0,
          limit: 50,
          fromUtc: '2026-12-01T00:00:00Z',
          toUtc: '2026-12-09T23:59:59.999Z',
        }),
      }))
    );
    unmount();

    (apiClient.get as any).mockRejectedValueOnce({ response: { status: 403, data: { message: 'Forbidden' } } });
    render(<AuditLogsPage />);
    expect(await screen.findByRole('alert')).toHaveTextContent("You don't have permission for this action");
  });

  it('NotificationsPage displays user inbox with read/unread filters, mark-read persistence, and outbox delivery tab', async () => {
    (apiClient.get as any).mockImplementation((url: string) => {
      if (url === '/notifications') {
        return Promise.resolve({
          data: {
            unreadCount: 1,
            totalCount: 2,
            offset: 0,
            limit: 25,
            items: [
              {
                id: 'inb-1',
                recipientUserId: 'owner-1',
                title: 'Payment confirmed',
                message: 'Payment of INR 150.00 was confirmed.',
                notificationType: 'PAYMENT_CONFIRMED',
                status: 'UNREAD',
                isRead: false,
                createdAtUtc: '2026-12-09T07:00:00Z',
              },
              {
                id: 'inb-2',
                recipientUserId: 'owner-1',
                title: 'Wallet top-up recorded',
                message: 'Added INR 200.00 to Alice wallet.',
                notificationType: 'WALLET_TOP_UP',
                status: 'READ',
                isRead: true,
                createdAtUtc: '2026-12-09T06:00:00Z',
                readAtUtc: '2026-12-09T06:05:00Z',
              },
            ],
          },
        });
      }
      if (url === '/reports/notifications') {
        return Promise.resolve({
          data: [
            {
              id: 'notif-1',
              eventType: 'PAYMENT_CONFIRMED',
              targetGroup: 'AdminDashboard',
              methodName: 'PaymentConfirmed',
              status: 'FAILED',
              attemptCount: 3,
              lastError: 'No clients connected',
              createdAtUtc: '2026-12-09T07:00:00Z',
              deliveredAtUtc: null,
            },
          ],
        });
      }
      return Promise.resolve({ data: [] });
    });
    (apiClient.post as any).mockResolvedValue({ data: { updatedCount: 1 } });

    render(<NotificationsPage />);
    expect(await screen.findByText('Payment confirmed')).toBeTruthy();
    expect(screen.getByText('My Inbox (1)')).toBeTruthy();

    fireEvent.click(screen.getByText('Mark read'));
    await waitFor(() => expect(apiClient.post).toHaveBeenCalledWith('/notifications/inb-1/read', {}));

    fireEvent.change(screen.getByLabelText('Notification type filter'), { target: { value: 'WALLET_TOP_UP' } });
    await waitFor(() =>
      expect(apiClient.get).toHaveBeenCalledWith('/notifications', expect.objectContaining({
        params: expect.objectContaining({ offset: 0, limit: 25, type: 'WALLET_TOP_UP' }),
      }))
    );

    fireEvent.click(screen.getByText('Mark all read'));
    await waitFor(() => expect(apiClient.post).toHaveBeenCalledWith('/notifications/read-all', {}));

    fireEvent.click(screen.getByText('Outbox Delivery Log'));
    expect(await screen.findByText('No clients connected')).toBeTruthy();

    fireEvent.change(screen.getByLabelText('Notification delivery status filter'), { target: { value: 'FAILED' } });
    await waitFor(() =>
      expect(apiClient.get).toHaveBeenCalledWith('/reports/notifications', {
        params: { limit: 200, status: 'FAILED' },
      })
    );
  });

  it('ReportsPage displays persisted M04 branch, financial, and inventory reports and exports CSV via authenticated apiClient', async () => {
    (apiClient.get as any).mockImplementation((url: string) => {
      if (url === '/reports/branches') {
        return Promise.resolve({
          data: [
            { id: '8d96b9bb-59c0-4ec9-8516-8fd899b79f31', code: 'DEFAULT', name: 'Default', isActive: true },
          ],
        });
      }
      if (url === '/reports/summary') {
        return Promise.resolve({
          data: {
            range: 'week',
            confirmedRevenue: 450,
            invoicedTotal: 600,
            outstandingBalanceTotal: 150,
            openInvoicesCount: 1,
            paidInvoicesCount: 2,
            posOrderCount: 2,
            posSalesTotal: 180,
            totalSessions: 3,
            activeSessions: 1,
            totalDevices: 10,
            maintenanceDevices: 1,
            totalCustomers: 12,
            activeRatesCount: 2,
            activePackagesCount: 1,
            activeStaffCount: 4,
            paymentMethodBreakdown: [{ paymentMethod: 'CASH', netAmount: 450, count: 2 }],
            rateBreakdown: [{ rateName: 'VIP Lounge', sessionCount: 3, totalBilled: 600 }],
            branchBreakdown: [
              {
                branchId: '8d96b9bb-59c0-4ec9-8516-8fd899b79f31',
                branchCode: 'DEFAULT',
                branchName: 'Default',
                sessionCount: 3,
                confirmedRevenue: 450,
                invoicedTotal: 600,
                outstandingBalanceTotal: 150,
              },
            ],
            dailySeries: [{ date: '2026-12-09', revenue: 450 }],
          },
        });
      }
      if (url === '/reports/inventory') {
        return Promise.resolve({
          data: {
            summary: {
              totalSkus: 1,
              availableSkus: 1,
              lowStockSkus: 1,
              outOfStockSkus: 0,
              totalUnitsOnHand: 4,
              stockRetailValue: 240,
              costValuationAvailable: false,
              valuationBasisNote: 'Retail valuation uses SellingPrice x StockQuantity. Cost-basis valuation is unavailable because pos_products does not track unit purchase cost.',
              periodOrdersCount: 2,
              periodSalesRevenue: 180,
              periodUnitsSold: 3,
              periodRestockedUnits: 5,
              periodAdjustedNetUnits: 0,
            },
            products: [
              { productId: 'prod-1', name: 'Cold Coffee', categoryName: 'Beverages', sellingPrice: 60, stockQuantity: 4, stockRetailValue: 240, isAvailable: true, lowStock: true },
            ],
            movementsTotalCount: 1,
            movements: [
              { id: 'mov-1', productName: 'Cold Coffee', movementType: 'RESTOCK', quantityDelta: 5, reason: 'Morning stock', recordedByUsername: 'owner', occurredAtUtc: '2026-12-09T07:00:00Z' },
            ],
          },
        });
      }
      if (url === '/reports/export/sessions.csv' || url === '/reports/export/inventory.csv') {
        return Promise.resolve({ data: new Blob(['Col\n1'], { type: 'text/csv' }) });
      }
      return Promise.resolve({ data: {} });
    });

    const createObjectUrl = vi.fn(() => 'blob:test');
    const revokeObjectUrl = vi.fn();
    (URL as any).createObjectURL = createObjectUrl;
    (URL as any).revokeObjectURL = revokeObjectUrl;
    const clickSpy = vi.spyOn(HTMLAnchorElement.prototype, 'click').mockImplementation(() => {});

    render(<ReportsPage />);
    expect((await screen.findAllByText('INR 450.00')).length).toBeGreaterThanOrEqual(1);
    expect(screen.getAllByText('INR 600.00').length).toBeGreaterThanOrEqual(1);
    expect(screen.getByText(/Outstanding: INR 150.00/)).toBeTruthy();
    expect(screen.getByText('VIP Lounge')).toBeTruthy();
    expect(screen.getByText('CASH')).toBeTruthy();
    expect(screen.getAllByText('Default (DEFAULT)').length).toBeGreaterThanOrEqual(1);
    expect(await screen.findByText('Cold Coffee (Low)')).toBeTruthy();
    expect(screen.getByText(/Cost-basis valuation is unavailable/)).toBeTruthy();

    fireEvent.click(screen.getByText('Export Sessions CSV'));
    await waitFor(() =>
      expect(apiClient.get).toHaveBeenCalledWith('/reports/export/sessions.csv', {
        params: { days: 7, branchId: undefined, fromUtc: undefined, toUtc: undefined },
        responseType: 'blob',
      })
    );

    fireEvent.click(screen.getByText('Export Inventory CSV'));
    await waitFor(() =>
      expect(apiClient.get).toHaveBeenCalledWith('/reports/export/inventory.csv', {
        params: {},
        responseType: 'blob',
      })
    );
    clickSpy.mockRestore();
  });

  it('SettingsPage rejects invalid heartbeat timeout policies and incomplete peak pricing fields before calling PUT/POST', async () => {
    (apiClient.get as any).mockImplementation((url: string) => {
      if (url === '/settings') {
        return Promise.resolve({
          data: {
            cafe_name: '"Arena One"',
            heartbeat_interval_seconds: '5',
            heartbeat_timeout_seconds: '20',
          },
        });
      }
      if (url === '/pricing/rates' || url === '/pricing/packages') {
        return Promise.resolve({ data: [] });
      }
      return Promise.resolve({ data: {} });
    });

    render(<SettingsPage />);
    const timeoutInput = await screen.findByLabelText('Offline Detection Timeout (Seconds)');
    fireEvent.change(timeoutInput, { target: { value: '5' } });
    fireEvent.click(screen.getByText('Save Settings'));
    expect(await screen.findByRole('alert')).toHaveTextContent('between 10 and 3600 seconds');
    expect(apiClient.put).not.toHaveBeenCalled();

    fireEvent.change(screen.getByLabelText('Rate name'), { target: { value: 'PeakTier' } });
    fireEvent.change(screen.getByLabelText('Hourly rate'), { target: { value: '120' } });
    fireEvent.change(screen.getByLabelText('Peak rate'), { target: { value: '160' } });
    fireEvent.click(screen.getByText('Create Rate'));
    expect(await screen.findByText(/peak rate, peak start hour, and peak end hour together/i)).toBeTruthy();
    expect(apiClient.post).not.toHaveBeenCalled();
  });

  it('SettingsPage hides Pricing Rates & Packages and Save buttons from STAFF (Cashier)', async () => {
    authState.user = { id: 'cashier-1', username: 'cashier1', roles: ['STAFF'] };
    (apiClient.get as any).mockResolvedValue({
      data: {
        cafe_name: '"Arena One"',
        'billing.tax_percent': '18',
        'billing.tax_method': '"INCLUSIVE"',
      },
    });

    render(<SettingsPage />);
    expect(await screen.findByText('Current Tax Configuration (Read-Only)')).toBeTruthy();
    expect(screen.queryByText('Save Settings')).toBeNull();
    expect(screen.queryByText('Save tax settings')).toBeNull();
    expect(screen.queryByText('Pricing Rates & Packages')).toBeNull();
    expect(screen.queryByText('Create Rate')).toBeNull();
  });
});

