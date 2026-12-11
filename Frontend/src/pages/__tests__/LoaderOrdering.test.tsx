import { act, fireEvent, render, screen, waitFor, within } from '@testing-library/react';
import { beforeEach, describe, expect, it, vi } from 'vitest';
import { apiClient } from '../../services/api';
import { devices } from '../../services/devices';
import { listPricingPackages, listPricingRates } from '../../services/pricing-api';
import type { AuditLog } from '../../types';
import { AuditLogsPage } from '../AuditLogsPage';
import { NotificationsPage } from '../NotificationsPage';
import { ReportsPage } from '../ReportsPage';
import { SettingsPage } from '../SettingsPage';
import { UsersPage } from '../UsersPage';

// The five pages below load data when their filters change. The network does not promise that the answers come back in
// the order the questions were asked, so each test answers the NEWEST request first and the older ones afterwards, and
// checks that the screen still shows the newest answer.

const authState: { user: { id: string; username: string; roles: string[] } } = {
  user: { id: 'owner-1', username: 'owner', roles: ['SUPER_ADMIN'] },
};

vi.mock('../../contexts/AuthContext', () => ({ useAuth: () => authState }));
vi.mock('../../services/api', () => ({ apiClient: { get: vi.fn(), post: vi.fn(), put: vi.fn() } }));
vi.mock('../../services/devices', () => ({ devices: { auditLog: vi.fn() } }));
vi.mock('../../services/session-billing-api', () => ({ fetchSessionPriceQuote: vi.fn() }));
vi.mock('../../services/pricing-api', () => ({
  listPricingRates: vi.fn(),
  listPricingPackages: vi.fn(),
  createPricingRate: vi.fn(),
  updatePricingRate: vi.fn(),
  createPricingPackage: vi.fn(),
  updatePricingPackage: vi.fn(),
}));

interface Deferred<T> {
  promise: Promise<T>;
  resolve: (value: T) => void;
  reject: (reason?: unknown) => void;
}

function deferred<T>(): Deferred<T> {
  let resolve!: (value: T) => void;
  let reject!: (reason?: unknown) => void;
  const promise = new Promise<T>((res, rej) => {
    resolve = res;
    reject = rej;
  });
  return { promise, resolve, reject };
}

const get =apiClient.get as unknown as ReturnType<typeof vi.fn<(url: string, config?: any) => Promise<unknown>>>;
const auditLog = devices.auditLog as unknown as ReturnType<typeof vi.fn<(params: Record<string, unknown>) => Promise<AuditLog[]>>>;

const auditRow = (id: number, action: string): AuditLog => ({ id, username: 'owner', action, targetType: 'User', occurredAt: '2026-12-10T08:00:00Z' });

/** The audit rows. An action also appears as a choice in the quick-filter drop-down, so read the table only. */
const auditTable = () => within(screen.getByRole('table'));

/** Settle a deferred inside act() so React applies the resulting state updates before the next assertion. */
async function settle(action: () => void) {
  await act(async () => {
    action();
  });
}

beforeEach(() => {
  vi.resetAllMocks();
  authState.user = { id: 'owner-1', username: 'owner', roles: ['SUPER_ADMIN'] };
});

describe('AuditLogsPage', () => {
  it('a slow answer to an older search cannot replace the rows for the current one', async () => {
    const mount = deferred<AuditLog[]>();
    const searchAb = deferred<AuditLog[]>();
    const searchAbc = deferred<AuditLog[]>();
    auditLog.mockReturnValueOnce(mount.promise).mockReturnValueOnce(searchAb.promise).mockReturnValueOnce(searchAbc.promise);

    render(<AuditLogsPage />);
    const search = screen.getByLabelText('Audit server search');
    fireEvent.change(search, { target: { value: 'ab' } });
    fireEvent.change(search, { target: { value: 'abc' } });
    await waitFor(() => expect(auditLog).toHaveBeenCalledTimes(3));
    expect(auditLog.mock.calls[2][0]).toMatchObject({ search: 'abc', offset: 0 });

    await settle(() => searchAbc.resolve([auditRow(3, 'MATCHES_ABC')]));
    expect(await auditTable().findByText('MATCHES_ABC')).toBeTruthy();

    // The older answers arrive last, newest-but-one first.
    await settle(() => searchAb.resolve([auditRow(2, 'MATCHES_AB')]));
    await settle(() => mount.resolve([auditRow(1, 'UNFILTERED')]));

    expect(auditTable().getByText('MATCHES_ABC')).toBeTruthy();
    expect(auditTable().queryByText('MATCHES_AB')).toBeNull();
    expect(auditTable().queryByText('UNFILTERED')).toBeNull();
  });

  it('a failure from a superseded request is not shown over the current rows', async () => {
    const mount = deferred<AuditLog[]>();
    const filtered = deferred<AuditLog[]>();
    auditLog.mockReturnValueOnce(mount.promise).mockReturnValueOnce(filtered.promise);

    render(<AuditLogsPage />);
    fireEvent.change(screen.getByLabelText('Audit action filter'), { target: { value: 'USER_' } });
    await waitFor(() => expect(auditLog).toHaveBeenCalledTimes(2));

    await settle(() => filtered.resolve([auditRow(7, 'USER_CREATED')]));
    expect(await auditTable().findByText('USER_CREATED')).toBeTruthy();

    await settle(() => mount.reject(new Error('gateway timeout')));

    expect(screen.queryByRole('alert')).toBeNull();
    expect(auditTable().getByText('USER_CREATED')).toBeTruthy();
  });

  it('keeps showing the loading state until the newest request finishes', async () => {
    const mount = deferred<AuditLog[]>();
    const filtered = deferred<AuditLog[]>();
    auditLog.mockReturnValueOnce(mount.promise).mockReturnValueOnce(filtered.promise);

    render(<AuditLogsPage />);
    fireEvent.change(screen.getByLabelText('Audit action filter'), { target: { value: 'USER_' } });
    await waitFor(() => expect(auditLog).toHaveBeenCalledTimes(2));

    // The first (superseded) request finishing must not clear the loading state of the one still in flight.
    await settle(() => mount.resolve([auditRow(1, 'UNFILTERED')]));
    expect(auditTable().queryByText('UNFILTERED')).toBeNull();
    expect(screen.getByText('Loading audit logs…')).toBeTruthy();

    await settle(() => filtered.resolve([auditRow(2, 'USER_CREATED')]));
    expect(await auditTable().findByText('USER_CREATED')).toBeTruthy();
  });
});

describe('ReportsPage', () => {
  const summary = (confirmedRevenue: number, range: string) => ({
    range,
    confirmedRevenue,
    totalSessions: 1,
    activeSessions: 0,
    totalDevices: 1,
    maintenanceDevices: 0,
    totalCustomers: 1,
    dailySeries: [],
  });

  it('a slow report for the previous range cannot replace the report for the current one', async () => {
    const summaries: { params: Record<string, unknown>; answer: Deferred<unknown> }[] = [];
    get.mockImplementation((url, config) => {
      if (url === '/reports/summary') {
        const answer = deferred<unknown>();
        summaries.push({ params: config?.params, answer });
        return answer.promise;
      }
      return Promise.resolve({ data: url === '/reports/branches' ? [] : {} });
    });

    render(<ReportsPage />);
    await waitFor(() => expect(summaries).toHaveLength(1));
    expect(summaries[0].params).toMatchObject({ range: 'week' });

    fireEvent.click(screen.getByRole('button', { name: 'day' }));
    await waitFor(() => expect(summaries).toHaveLength(2));
    expect(summaries[1].params).toMatchObject({ range: 'day' });

    await settle(() => summaries[1].answer.resolve({ data: summary(111, 'day') }));
    expect(await screen.findByText('INR 111.00')).toBeTruthy();

    await settle(() => summaries[0].answer.resolve({ data: summary(999, 'week') }));

    expect(screen.getByText('INR 111.00')).toBeTruthy();
    expect(screen.queryByText('INR 999.00')).toBeNull();
  });

  it('the finance-report error goes away once a later load succeeds', async () => {
    let analyticsCalls = 0;
    get.mockImplementation(url => {
      if (url === '/reports/summary') return Promise.resolve({ data: summary(50, 'week') });
      if (url === '/reports/analytics') {
        analyticsCalls += 1;
        return analyticsCalls === 1 ? Promise.reject(new Error('finance report offline')) : Promise.resolve({ data: {} });
      }
      return Promise.resolve({ data: url === '/reports/branches' ? [] : {} });
    });

    render(<ReportsPage />);
    expect(await screen.findByText('finance report offline')).toBeTruthy();

    fireEvent.click(screen.getByRole('button', { name: 'day' }));

    await waitFor(() => expect(screen.queryByText('finance report offline')).toBeNull());
    expect(analyticsCalls).toBe(2);
  });
});

describe('UsersPage', () => {
  const staff = (username: string) => ({
    id: `id-${username}`,
    username,
    isActive: true,
    createdAt: '2026-12-01T00:00:00Z',
    updatedAt: '2026-12-01T00:00:00Z',
    roles: ['STAFF'],
  });

  it('a slow answer for an older search cannot replace the current list, and the older request is cancelled', async () => {
    const lists: { params: Record<string, unknown>; signal?: AbortSignal; answer: Deferred<unknown> }[] = [];
    get.mockImplementation((url, config) => {
      if (url === '/users') {
        const answer = deferred<unknown>();
        lists.push({ params: config?.params, signal: config?.signal, answer });
        return answer.promise;
      }
      return Promise.resolve({ data: [] });
    });

    render(<UsersPage />);
    await waitFor(() => expect(lists).toHaveLength(1));
    fireEvent.change(screen.getByLabelText('Search staff'), { target: { value: 'bo' } });
    await waitFor(() => expect(lists).toHaveLength(2));
    expect(lists[1].params).toMatchObject({ search: 'bo', offset: 0 });
    expect(lists[0].signal?.aborted).toBe(true);
    expect(lists[1].signal?.aborted).toBe(false);

    await settle(() => lists[1].answer.resolve({ data: [staff('bob')], headers: {} }));
    expect(await screen.findByText('bob')).toBeTruthy();

    // Even if the cancelled request's answer still turns up, it is not shown.
    await settle(() => lists[0].answer.resolve({ data: [staff('alice')], headers: {} }));

    expect(screen.getByText('bob')).toBeTruthy();
    expect(screen.queryByText('alice')).toBeNull();
  });
});

describe('NotificationsPage', () => {
  const inbox = (title: string, totalCount = 1) => ({
    data: {
      unreadCount: 0,
      totalCount,
      offset: 0,
      limit: 25,
      items: [{
        id: `n-${title}`,
        recipientUserId: 'owner-1',
        title,
        message: `${title} message`,
        notificationType: 'TEST',
        status: 'READ',
        isRead: true,
        createdAtUtc: '2026-12-10T08:00:00Z',
      }],
    },
  });

  it('a slow answer for an older filter cannot replace the inbox for the current one', async () => {
    const pages: { params: Record<string, unknown>; answer: Deferred<unknown> }[] = [];
    get.mockImplementation((url, config) => {
      if (url === '/notifications') {
        const answer = deferred<unknown>();
        pages.push({ params: config?.params, answer });
        return answer.promise;
      }
      return Promise.resolve({ data: [] });
    });

    render(<NotificationsPage />);
    await waitFor(() => expect(pages).toHaveLength(1));
    fireEvent.change(screen.getByLabelText('Notification type filter'), { target: { value: 'WALLET' } });
    await waitFor(() => expect(pages).toHaveLength(2));
    expect(pages[1].params).toMatchObject({ type: 'WALLET', offset: 0 });

    await settle(() => pages[1].answer.resolve(inbox('Wallet topped up')));
    expect(await screen.findByText('Wallet topped up')).toBeTruthy();

    await settle(() => pages[0].answer.resolve(inbox('Unfiltered notice')));

    expect(screen.getByText('Wallet topped up')).toBeTruthy();
    expect(screen.queryByText('Unfiltered notice')).toBeNull();
  });

  it('Refresh on a later page goes back to the first page with a single request', async () => {
    const requested: number[] = [];
    get.mockImplementation((url, config) => {
      if (url === '/notifications') {
        requested.push(config?.params?.offset);
        return Promise.resolve(inbox(`page at ${config?.params?.offset}`, 60));
      }
      return Promise.resolve({ data: [] });
    });

    render(<NotificationsPage />);
    expect(await screen.findByText('page at 0')).toBeTruthy();
    fireEvent.click(screen.getByRole('button', { name: 'Next' }));
    expect(await screen.findByText('page at 25')).toBeTruthy();
    expect(requested).toEqual([0, 25]);

    fireEvent.click(screen.getByRole('button', { name: 'Refresh' }));

    expect(await screen.findByText('page at 0')).toBeTruthy();
    // One request for the first page; none for the page being left.
    expect(requested).toEqual([0, 25, 0]);
  });

  it('Refresh on the first page reloads it', async () => {
    let loads = 0;
    get.mockImplementation(url => {
      if (url === '/notifications') {
        loads += 1;
        return Promise.resolve(inbox(`load ${loads}`));
      }
      return Promise.resolve({ data: [] });
    });

    render(<NotificationsPage />);
    expect(await screen.findByText('load 1')).toBeTruthy();

    fireEvent.click(screen.getByRole('button', { name: 'Refresh' }));

    expect(await screen.findByText('load 2')).toBeTruthy();
    expect(loads).toBe(2);
  });

  it('a change of role does not reload the inbox', async () => {
    let loads = 0;
    get.mockImplementation(url => {
      if (url === '/notifications') {
        loads += 1;
        return Promise.resolve(inbox('Stable notice'));
      }
      return Promise.resolve({ data: [] });
    });

    const { rerender } = render(<NotificationsPage />);
    expect(await screen.findByText('Stable notice')).toBeTruthy();
    expect(loads).toBe(1);

    authState.user = { id: 'owner-1', username: 'owner', roles: ['STAFF'] };
    rerender(<NotificationsPage />);
    await act(async () => { await Promise.resolve(); });

    expect(loads).toBe(1);
  });

  it('the outbox keeps its own latest answer when the delivery-status filter changes', async () => {
    const outboxes: { params: Record<string, unknown>; answer: Deferred<unknown> }[] = [];
    const delivery = (eventType: string) => ({
      data: [{ id: eventType, eventType, targetGroup: 'Admin', methodName: 'M', status: 'FAILED', attemptCount: 1, createdAtUtc: '2026-12-10T08:00:00Z' }],
    });
    get.mockImplementation((url, config) => {
      if (url === '/reports/notifications') {
        const answer = deferred<unknown>();
        outboxes.push({ params: config?.params, answer });
        return answer.promise;
      }
      if (url === '/notifications') return Promise.resolve(inbox('Inbox item'));
      return Promise.resolve({ data: [] });
    });

    render(<NotificationsPage />);
    fireEvent.click(await screen.findByText('Outbox Delivery Log'));
    await waitFor(() => expect(outboxes).toHaveLength(1));
    fireEvent.change(screen.getByLabelText('Notification delivery status filter'), { target: { value: 'FAILED' } });
    await waitFor(() => expect(outboxes).toHaveLength(2));
    expect(outboxes[1].params).toMatchObject({ status: 'FAILED' });

    await settle(() => outboxes[1].answer.resolve(delivery('FAILED_EVENT')));
    expect((await screen.findAllByText('FAILED_EVENT')).length).toBeGreaterThan(0);

    await settle(() => outboxes[0].answer.resolve(delivery('ALL_STATUSES_EVENT')));

    expect(screen.queryByText('ALL_STATUSES_EVENT')).toBeNull();
    expect(screen.getAllByText('FAILED_EVENT').length).toBeGreaterThan(0);
  });
});

describe('SettingsPage', () => {
  it('loads pricing when the role becomes administrator, without reloading settings, branches or certificates', async () => {
    authState.user = { id: 'staff-1', username: 'staff', roles: ['STAFF'] };
    get.mockResolvedValue({ data: {} });
    vi.mocked(listPricingRates).mockResolvedValue([]);
    vi.mocked(listPricingPackages).mockResolvedValue([]);

    const { rerender } = render(<SettingsPage />);
    await waitFor(() => expect(get).toHaveBeenCalledWith('/settings'));
    const callsTo = (url: string) => get.mock.calls.filter(call => call[0] === url).length;
    expect(callsTo('/settings')).toBe(1);
    expect(callsTo('/branches')).toBe(1);
    expect(callsTo('/certificates/status')).toBe(1);
    expect(listPricingRates).not.toHaveBeenCalled();

    authState.user = { id: 'staff-1', username: 'staff', roles: ['ADMIN'] };
    rerender(<SettingsPage />);

    await waitFor(() => expect(listPricingRates).toHaveBeenCalledTimes(1));
    expect(listPricingPackages).toHaveBeenCalledTimes(1);
    // A change of role must not re-read the settings form (which would overwrite unsaved edits).
    expect(callsTo('/settings')).toBe(1);
    expect(callsTo('/branches')).toBe(1);
    expect(callsTo('/certificates/status')).toBe(1);

    // Rendering again with the same role loads nothing more.
    rerender(<SettingsPage />);
    await act(async () => { await Promise.resolve(); });
    expect(listPricingRates).toHaveBeenCalledTimes(1);
  });
});
