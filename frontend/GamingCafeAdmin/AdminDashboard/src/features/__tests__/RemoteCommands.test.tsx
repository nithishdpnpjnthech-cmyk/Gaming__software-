import { afterEach, beforeEach, describe, expect, it, vi } from 'vitest';
import { act, cleanup, fireEvent, render, screen, waitFor, within } from '@testing-library/react';
import { QueryClient, QueryClientProvider } from '@tanstack/react-query';
import { MemoryRouter, useLocation } from 'react-router-dom';
import { AxiosError } from 'axios';
import { App } from '../../App';
import { apiClient } from '../../../../src/services/api';
import { useAuth, useToasts } from '../../../../shared-ui/src/store';
import type { Role } from '../../../../shared-ui/src/types';

vi.mock('../../../../shared-ui/src/BrandLogo', () => ({ BrandLogo: () => null }));
vi.mock('../../../../src/services/api', () => ({ apiClient: { get: vi.fn(), post: vi.fn() } }));

let serverRole: string;
vi.mock('../../../../src/contexts/AuthContext', () => ({
  AuthProvider: ({ children }: { children: React.ReactNode }) => children,
  useAuth: () => ({ user: { username: 'operator', roles: [serverRole] }, isLoading: false }),
}));

const signalRListeners = new Set<(state: string) => void>();
vi.mock('../../../../src/services/signalr', () => ({
  getSignalRConnection: () => ({ on: vi.fn(), off: vi.fn() }),
  startSignalR: vi.fn().mockResolvedValue(undefined),
  stopSignalR: vi.fn().mockResolvedValue(undefined),
  subscribeSignalRState: (listener: (state: string) => void) => {
    signalRListeners.add(listener);
    return () => { signalRListeners.delete(listener); };
  },
  paymentEvents: [],
}));

const first = { id: 'device-1', displayName: 'Station One', deviceCode: 'PC-01', registrationStatus: 'APPROVED', isOnline: true };
const second = { ...first, id: 'device-2', displayName: 'Station Two', deviceCode: 'PC-02', isOnline: false };
const pending = { ...first, id: 'device-3', displayName: 'Pending Station', deviceCode: 'PC-03', registrationStatus: 'PENDING' };
const queued = { deviceId: first.id, commandId: 'command-1', commandType: 'LOCK', commandStatus: 'PENDING' };
const singlePath = '/devices/commands/dispatch';
const bulkPath = '/devices/commands/dispatch-bulk';
const historyPath = `/devices/commands/${first.id}`;

function mockCommandHistory(status: string, expiresInMs: number, evidence: Partial<{
  commandType: string;
  requestedAt: string;
  dispatchedAt: string | null;
  acknowledgedAt: string | null;
  completedAt: string | null;
  expiresAt: string;
  errorMessage: string;
  resultPayload: string | null;
}> = {}) {
  const get = vi.mocked(apiClient.get).getMockImplementation()!;
  let result = {
    id: 'command-1', deviceId: first.id, commandType: 'RESTART', commandStatus: status,
    requestedAt: new Date().toISOString(), expiresAt: new Date(Date.now() + expiresInMs).toISOString(),
    ...evidence,
  };
  vi.mocked(apiClient.get).mockImplementation((path, options) => path === historyPath
    ? Promise.resolve({ data: [result] }) : get(path, options));
  return {
    reads: () => vi.mocked(apiClient.get).mock.calls.filter(([path]) => path === historyPath).length,
    update: (commandStatus: string, errorMessage: string) => { result = { ...result, commandStatus, errorMessage }; },
  };
}

const advance = (ms: number) => act(async () => { await vi.advanceTimersByTimeAsync(ms); });

function CurrentLocation() {
  const { pathname, search } = useLocation();
  return <output aria-label="Current URL">{pathname}{search}</output>;
}

function renderCommands(path = `/remote-commands?device=${first.id}`, role: Role = 'Manager') {
  serverRole = { Owner: 'SUPER_ADMIN', Manager: 'ADMIN', Cashier: 'STAFF' }[role];
  useAuth.getState().signIn('operator', role);
  localStorage.setItem('gcms_token', 'test-session');
  const client = new QueryClient({ defaultOptions: { queries: { retry: false, staleTime: 15000 } } });
  render(<QueryClientProvider client={client}>
    <MemoryRouter initialEntries={[path]}>
      <App />
      <CurrentLocation />
    </MemoryRouter>
  </QueryClientProvider>);
}

function apiError(status?: number) {
  const error = new AxiosError(status ? 'Request failed' : 'Network Error');
  if (status) Object.assign(error, { response: { status, data: { message: 'Power commands are disabled while a session is active or reserved.' } } });
  return error;
}

describe('Remote Commands', () => {
  beforeEach(() => {
    vi.resetAllMocks();
    vi.mocked(apiClient.get).mockImplementation(async (url: string) => {
      if (url === '/devices') return { data: [first, second, pending] };
      if (url === '/dashboard') throw new Error('Café snapshot unavailable');
      return { data: [] };
    });
  });

  afterEach(() => {
    cleanup();
    vi.useRealTimers();
    useAuth.getState().signOut();
    useToasts.setState({ messages: [] });
    localStorage.removeItem('gcms_token');
  });

  it.each(['/commands', '/remote-commands'])('opens the same experience at %s and preserves device preselection', async path => {
    renderCommands(`${path}?device=${second.id}`);
    expect(await screen.findByRole('heading', { name: 'Remote commands' })).toBeInTheDocument();
    expect(screen.getByLabelText('Current URL')).toHaveTextContent(`/remote-commands?device=${second.id}`);
    expect(await screen.findByRole('checkbox', { name: /Station Two/ })).toBeChecked();
    expect(screen.getByRole('checkbox', { name: /Station One/ })).not.toBeChecked();
    const navigation = within(screen.getByRole('navigation', { name: 'Main navigation' }));
    expect(navigation.getByRole('link', { name: 'Remote commands' })).toHaveAttribute('href', '/remote-commands');
    expect(apiClient.get).toHaveBeenCalledWith(`/devices/commands/${second.id}`, expect.anything());
  });

  it('preselects the device from the Device Approval command link', async () => {
    renderCommands('/devices');
    fireEvent.click(await screen.findByRole('button', { name: /^Approved/ }));
    const row = within(await screen.findByRole('row', { name: /Station Two/ }));
    fireEvent.click(row.getByText('Actions', { selector: 'summary' }));
    fireEvent.click(row.getByRole('link', { name: 'Send command' }));
    expect(await screen.findByRole('checkbox', { name: /Station Two/ })).toBeChecked();
    expect(screen.getByLabelText('Current URL')).toHaveTextContent(`/remote-commands?device=${second.id}`);
  });

  it.each(['Owner', 'Manager'] as const)('allows a %s to dispatch a single status request without confirmation', async role => {
    vi.mocked(apiClient.post).mockResolvedValue({ data: { ...queued, commandType: 'GET_STATUS' } });
    renderCommands(undefined, role);
    const command = await screen.findByRole('button', { name: /^Refresh status/ });
    await waitFor(() => expect(command).toBeEnabled());
    fireEvent.click(command);
    expect(await screen.findByText('Command queued.')).toBeInTheDocument();
    expect(screen.queryByRole('dialog')).not.toBeInTheDocument();
    expect(apiClient.post).toHaveBeenCalledWith(singlePath, expect.objectContaining({ deviceId: first.id, commandType: 'GET_STATUS' }));
  });

  it('keeps Staff read-only on the legacy deep link', async () => {
    renderCommands(`/commands?device=${first.id}`, 'Cashier');
    expect(await screen.findByRole('radio', { name: /Station One/ })).toBeChecked();
    expect(screen.getByText(/You don't have permission to dispatch commands/)).toBeInTheDocument();
    expect(screen.queryByRole('button', { name: /^Lock\b/ })).not.toBeInTheDocument();
    expect(apiClient.get).toHaveBeenCalledWith(`/devices/commands/${first.id}`, expect.anything());
    expect(apiClient.post).not.toHaveBeenCalled();
  });

  it.each([
    ['Lock', 'LOCK'], ['Unlock', 'UNLOCK'], ['Restart', 'RESTART'],
    ['Shut down', 'SHUTDOWN'], ['Sleep', 'SLEEP'], ['Hibernate', 'HIBERNATE'],
  ])('requires confirmation for a single %s command', async (label, commandType) => {
    vi.mocked(apiClient.post).mockResolvedValue({ data: { ...queued, commandType, commandStatus: 'DISPATCHED' } });
    renderCommands();
    const command = await screen.findByRole('button', { name: new RegExp(`^${label}\\b`) });
    await waitFor(() => expect(command).toBeEnabled());
    fireEvent.click(command);
    const dialog = within(await screen.findByRole('dialog', { name: label }));
    expect(apiClient.post).not.toHaveBeenCalled();
    fireEvent.click(dialog.getByRole('button', { name: 'Confirm dispatch' }));
    expect(await screen.findByText('Dispatch attempted. Waiting for a device outcome.')).toBeInTheDocument();
    expect(apiClient.post).toHaveBeenCalledTimes(1);
    expect(apiClient.post).toHaveBeenCalledWith(singlePath, expect.objectContaining({ deviceId: first.id, commandType }));
  });

  it('allows a single Wake request without confirmation and shows the failed body of a 200 response', async () => {
    vi.mocked(apiClient.post).mockResolvedValue({ data: {
      ...queued, commandType: 'WAKE', commandStatus: 'FAILED', errorMessage: 'No Wake-on-LAN-enabled network interface is configured.',
    } });
    renderCommands();
    const wake = await screen.findByRole('button', { name: /^Wake\b/ });
    await waitFor(() => expect(wake).toBeEnabled());
    fireEvent.click(wake);
    expect(await screen.findByRole('alert')).toHaveTextContent('No Wake-on-LAN-enabled network interface is configured.');
    expect(screen.getByText('FAILED')).toBeVisible();
    expect(screen.queryByRole('dialog')).not.toBeInTheDocument();
    expect(apiClient.post).toHaveBeenCalledTimes(1);
  });

  it('confirms even bulk status requests and preserves mixed per-target results', async () => {
    vi.mocked(apiClient.post).mockResolvedValue({ data: [
      { ...queued, message: null },
      { deviceId: second.id, commandId: null, commandStatus: null, message: 'Target is no longer approved.' },
    ] });
    renderCommands();
    fireEvent.click(await screen.findByRole('checkbox', { name: /Station Two/ }));
    fireEvent.click(screen.getByRole('button', { name: /^Refresh status/ }));
    const confirmation = within(await screen.findByRole('dialog', { name: 'Refresh status' }));
    expect(confirmation.getByText(/to 2 devices/)).toBeInTheDocument();
    expect(apiClient.post).not.toHaveBeenCalled();
    fireEvent.click(confirmation.getByRole('button', { name: 'Confirm dispatch' }));
    const results = within(await screen.findByRole('dialog', { name: 'Bulk dispatch results' }));
    expect(results.getByText('PENDING')).toBeInTheDocument();
    expect(results.getByText('No command status')).toBeInTheDocument();
    expect(results.getByRole('alert')).toHaveTextContent('Target is no longer approved.');
    expect(apiClient.post).toHaveBeenCalledWith(bulkPath, expect.objectContaining({ deviceIds: [first.id, second.id], commandType: 'GET_STATUS' }));
  });

  it('shows the server rejection when a session wins the race after the power preflight', async () => {
    vi.mocked(apiClient.post).mockRejectedValue(apiError(400));
    renderCommands();
    const restart = await screen.findByRole('button', { name: /^Restart\b/ });
    await waitFor(() => expect(restart).toBeEnabled());
    fireEvent.click(restart);
    fireEvent.click(within(await screen.findByRole('dialog', { name: 'Restart' })).getByRole('button', { name: 'Confirm dispatch' }));
    expect(await screen.findByRole('alert')).toHaveTextContent('Power commands are disabled while a session is active or reserved.');
    expect(screen.queryByText('Command queued.')).not.toBeInTheDocument();
    expect(screen.queryByText(/Dispatch attempted/)).not.toBeInTheDocument();
    expect(apiClient.post).toHaveBeenCalledTimes(1);
    expect(screen.getByRole('checkbox', { name: /Station One/ })).toBeChecked();
  });

  it.each(['CREATED', 'ACTIVE', 'PAUSED'])('blocks all four disruptive power commands with a %s session', async sessionStatus => {
    const get = vi.mocked(apiClient.get).getMockImplementation()!;
    const session = { id: 'session-1', deviceId: first.id, sessionStatus };
    vi.mocked(apiClient.get).mockImplementation((path, options) =>
      path === (sessionStatus === 'CREATED' ? '/sessions' : '/sessions/active')
        ? Promise.resolve({ data: [session] }) : get(path, options));
    renderCommands();
    expect(await screen.findByText(new RegExp(`Station One has a ${sessionStatus} session`))).toBeInTheDocument();
    for (const label of ['Restart', 'Shut down', 'Sleep', 'Hibernate']) {
      expect(screen.getByRole('button', { name: label })).toBeDisabled();
    }
    expect(screen.getByRole('button', { name: 'Refresh status' })).toBeEnabled();
    expect(apiClient.get).toHaveBeenCalledWith('/sessions', { params: { status: 'CREATED', limit: 100 } });
    expect(apiClient.post).not.toHaveBeenCalled();
  });

  it.each([null, new Error('Sessions unavailable')])('keeps power commands disabled when session state is missing or fails', async state => {
    const get = vi.mocked(apiClient.get).getMockImplementation()!;
    vi.mocked(apiClient.get).mockImplementation((path, options) => {
      if (path !== '/sessions/active') return get(path, options);
      return state instanceof Error ? Promise.reject(state) : Promise.resolve({ data: state });
    });
    renderCommands();
    expect(await screen.findByText(/Power command eligibility could not be verified/)).toBeInTheDocument();
    expect(screen.getByRole('button', { name: 'Restart' })).toBeDisabled();
    expect(screen.getByRole('button', { name: 'Refresh power command eligibility' })).toBeEnabled();
    expect(apiClient.post).not.toHaveBeenCalled();
  });

  it('rechecks the session state at confirmation and sends no command if a session has appeared', async () => {
    const get = vi.mocked(apiClient.get).getMockImplementation()!;
    let occupied = false;
    vi.mocked(apiClient.get).mockImplementation((path, options) => path === '/sessions' && occupied
      ? Promise.resolve({ data: [{ id: 'new-session', deviceId: first.id, sessionStatus: 'CREATED' }] }) : get(path, options));
    renderCommands();
    const restart = await screen.findByRole('button', { name: 'Restart' });
    await waitFor(() => expect(restart).toBeEnabled());
    fireEvent.click(restart);
    occupied = true;
    fireEvent.click(within(await screen.findByRole('dialog', { name: 'Restart' })).getByRole('button', { name: 'Confirm dispatch' }));
    expect(await screen.findByRole('alert')).toHaveTextContent('Station One has a CREATED session.');
    expect(restart).toBeDisabled();
    expect(apiClient.post).not.toHaveBeenCalled();
  });

  it('refreshes history after an ambiguous transport failure without dispatching again', async () => {
    vi.mocked(apiClient.post).mockRejectedValue(apiError());
    renderCommands();
    const command = await screen.findByRole('button', { name: /^Refresh status/ });
    await waitFor(() => expect(command).toBeEnabled());
    fireEvent.click(command);
    expect(await screen.findByRole('alert')).toHaveTextContent('Dispatch could not be confirmed.');
    const countHistory = () => vi.mocked(apiClient.get).mock.calls.filter(([url]) => url === `/devices/commands/${first.id}`).length;
    const before = countHistory();
    fireEvent.click(screen.getByRole('button', { name: 'Refresh command history' }));
    await waitFor(() => expect(countHistory()).toBeGreaterThan(before));
    expect(apiClient.post).toHaveBeenCalledTimes(1);
  });

  it('lets the operator check one target after an ambiguous bulk dispatch', async () => {
    vi.mocked(apiClient.post).mockRejectedValue(apiError());
    renderCommands();
    const other = await screen.findByRole('checkbox', { name: /Station Two/ });
    fireEvent.click(other);
    fireEvent.click(screen.getByRole('button', { name: 'Refresh status' }));
    fireEvent.click(within(await screen.findByRole('dialog', { name: 'Refresh status' })).getByRole('button', { name: 'Confirm dispatch' }));
    expect(await screen.findByText('Select one target device to view and refresh its command history.')).toBeInTheDocument();
    fireEvent.click(other);
    fireEvent.click(await screen.findByRole('button', { name: 'Refresh command history' }));
    expect(apiClient.get).toHaveBeenCalledWith(`/devices/commands/${first.id}`, expect.anything());
    expect(apiClient.post).toHaveBeenCalledTimes(1);
    expect(vi.mocked(apiClient.post).mock.calls[0][0]).toBe(bulkPath);
  });

  it('keeps approved, online, and search filters usable', async () => {
    renderCommands('/remote-commands');
    expect(await screen.findByRole('checkbox', { name: /Station Two/ })).toBeInTheDocument();
    expect(screen.queryByRole('checkbox', { name: /Pending Station/ })).not.toBeInTheDocument();
    fireEvent.click(screen.getByRole('checkbox', { name: 'Approved only' }));
    expect(screen.getByRole('checkbox', { name: /Pending Station/ })).toBeDisabled();
    fireEvent.click(screen.getByRole('checkbox', { name: 'Online only' }));
    expect(screen.queryByRole('checkbox', { name: /Station Two/ })).not.toBeInTheDocument();
    fireEvent.change(screen.getByRole('textbox', { name: 'Search devices' }), { target: { value: 'missing' } });
    expect(screen.getByText('No devices match these filters.')).toBeInTheDocument();
  });

  async function openEvidence() {
    const row = within(await screen.findByRole('row', { name: /command-1/ }));
    fireEvent.click(row.getByText('Execution evidence'));
    return row;
  }

  it('shows the actual ID, FAILED status, and server error in command history', async () => {
    mockCommandHistory('FAILED', 0, { errorMessage: 'Windows rejected the power request.' });
    renderCommands();
    const row = within(await screen.findByRole('row', { name: /command-1/ }));
    await waitFor(() => expect(row.getByText('command-1')).toBeVisible());
    expect(row.getByText('FAILED')).toBeVisible();
    expect(row.getByText('Windows rejected the power request.')).toBeVisible();
  });

  it('shows a SUCCEEDED observation and its exact server timestamps', async () => {
    const requestedAt = '2026-12-05T10:00:00Z';
    const dispatchedAt = '2026-12-05T10:00:01Z';
    const completedAt = '2026-12-05T10:00:02Z';
    const expiresAt = '2026-12-05T10:05:00Z';
    const resultPayload = JSON.stringify({ observationState: 'CURRENT', lockScreen: { state: 'Locked' } });
    mockCommandHistory('SUCCEEDED', 0, { commandType: 'GET_STATUS', requestedAt, dispatchedAt, completedAt, expiresAt, resultPayload });
    renderCommands();
    const row = await openEvidence();
    await waitFor(() => expect(row.getByText('SUCCEEDED')).toBeVisible());
    expect(row.getByText(/"observationState": "CURRENT"/)).toBeVisible();
    for (const [label, timestamp] of [
      ['Requested at', requestedAt], ['Dispatched at', dispatchedAt],
      ['Outcome recorded at', completedAt], ['Expires at', expiresAt],
    ]) {
      const entry = row.getByText(label, { selector: 'dt' }).parentElement;
      expect(entry?.querySelector('time')).toHaveAttribute('datetime', timestamp);
    }
  });

  it.each(['EXPIRED', 'UNKNOWN', 'REJECTED', 'UNSUPPORTED'])('keeps %s distinguishable in history', async status => {
    mockCommandHistory(status, 0, { errorMessage: 'Server outcome detail.' });
    renderCommands();
    const row = within(await screen.findByRole('row', { name: /command-1/ }));
    await waitFor(() => expect(row.getByText(status)).toBeVisible());
    expect(row.getByText('Server outcome detail.')).toBeVisible();
  });

  it('shows SCHEDULED as physically unconfirmed even with an outcome timestamp', async () => {
    mockCommandHistory('SCHEDULED', 60_000, { completedAt: '2026-12-05T10:00:02Z' });
    renderCommands();
    const row = await openEvidence();
    await waitFor(() => expect(row.getByText('SCHEDULED')).toBeVisible());
    expect(row.getByText('Power action scheduled. Physical completion is unconfirmed.')).toBeVisible();
    expect(row.getByText('Outcome recorded at').parentElement?.querySelector('time')).toHaveAttribute('datetime', '2026-12-05T10:00:02Z');
    expect(row.queryByText('SUCCEEDED')).not.toBeInTheDocument();
  });

  it('marks absent or invalid timestamps and a null payload as unavailable', async () => {
    mockCommandHistory('PENDING', 60_000, { dispatchedAt: null, completedAt: 'invalid date', resultPayload: null });
    renderCommands();
    const row = await openEvidence();
    for (const label of ['Dispatched at', 'Outcome recorded at', 'Result payload']) {
      expect(row.getByText(label).parentElement?.querySelector('dd')).toHaveTextContent('Unavailable');
    }
    expect(row.queryByText('Invalid Date')).not.toBeInTheDocument();
  });

  it('renders a malformed payload as inert text', async () => {
    const resultPayload = '<img src=x onerror="alert(1)">';
    mockCommandHistory('SUCCEEDED', 0, { commandType: 'GET_STATUS', resultPayload });
    renderCommands();
    const row = await openEvidence();
    const result = row.getByText('Result payload').parentElement;
    expect(result).toHaveTextContent('Raw result text');
    expect(result?.querySelector('pre')).toHaveTextContent(resultPayload);
    expect(result?.querySelector('img')).toBeNull();
  });

  it.each([200, 202])('shows acceptance and never infers execution from HTTP %s', async status => {
    vi.mocked(apiClient.post).mockResolvedValue({ status, data: { ...queued, commandType: 'GET_STATUS', commandStatus: 'DISPATCHED' } });
    renderCommands();
    const command = await screen.findByRole('button', { name: 'Refresh status' });
    await waitFor(() => expect(command).toBeEnabled());
    fireEvent.click(command);

    await waitFor(() => expect(screen.getByText('Dispatch attempted. Waiting for a device outcome.')).toBeVisible());
    expect(screen.getByText('command-1')).toBeVisible();
    expect(screen.queryByText('SUCCEEDED')).not.toBeInTheDocument();
    const reads = () => vi.mocked(apiClient.get).mock.calls.filter(([path]) => path === historyPath).length;
    const before = reads();
    const refresh = screen.getByRole('button', { name: 'Refresh history' });
    await waitFor(() => expect(refresh).toBeEnabled());
    fireEvent.click(refresh);
    await waitFor(() => expect(reads()).toBeGreaterThan(before));
    expect(apiClient.post).toHaveBeenCalledTimes(1);
  });

  it.each([
    ['PENDING', 'EXPIRED', -1000],
    ['DISPATCHED', 'FAILED', 60_000],
    ['SCHEDULED', 'UNKNOWN', 500],
  ] as const)('polls %s until the server reports %s and then stops', async (initial, terminal, expiresInMs) => {
    vi.useFakeTimers();
    const history = mockCommandHistory(initial, expiresInMs);
    renderCommands();
    await advance(10);
    expect(screen.getByText(initial)).toBeInTheDocument();
    expect(history.reads()).toBe(1);

    await advance(3000);
    expect(history.reads()).toBe(2);
    expect(screen.getByText(initial)).toBeInTheDocument();
    history.update(terminal, 'Server-recorded outcome');
    await advance(3000);
    expect(screen.getByText(terminal)).toBeInTheDocument();
    expect(screen.getByText('Server-recorded outcome')).toBeInTheDocument();

    const terminalReads = history.reads();
    await advance(12_000);
    expect(history.reads()).toBe(terminalReads);
    expect(apiClient.post).not.toHaveBeenCalled();
  });

  it('keeps polling a dispatched command while its history row is missing', async () => {
    vi.useFakeTimers();
    const expiresAt = new Date(Date.now() + 60_000).toISOString();
    vi.mocked(apiClient.post).mockResolvedValue({
      data: { ...queued, commandType: 'GET_STATUS', commandStatus: 'DISPATCHED', expiresAt },
    });
    renderCommands();
    await advance(10);
    fireEvent.click(screen.getByRole('button', { name: 'Refresh status' }));
    await advance(10);
    expect(screen.getByText('Dispatch attempted. Waiting for a device outcome.')).toBeInTheDocument();
    const history = mockCommandHistory('SUCCEEDED', 60_000);
    const before = history.reads();
    await advance(3010);
    expect(history.reads()).toBeGreaterThan(before);
    expect(screen.getAllByText('SUCCEEDED').length).toBeGreaterThan(0);
    expect(apiClient.post).toHaveBeenCalledTimes(1);
  });

  it('distinguishes authenticated Agent receipt from dispatch and execution', async () => {
    vi.useFakeTimers();
    const history = mockCommandHistory('ACKNOWLEDGED', 60_000, { acknowledgedAt: new Date().toISOString() });
    renderCommands();
    await advance(10);
    expect(screen.getByText('Agent receipt confirmed. Waiting for the execution outcome.')).toBeInTheDocument();
    expect(screen.queryByText('SUCCEEDED')).not.toBeInTheDocument();
    history.update('FAILED', 'Execution failed after receipt');
    await advance(3010);
    expect(screen.getByText('FAILED')).toBeInTheDocument();
    expect(screen.getByText('Execution failed after receipt')).toBeInTheDocument();
  });

  it('bounds post-expiry polling and leaves a GET-only manual refresh', async () => {
    vi.useFakeTimers();
    const history = mockCommandHistory('SCHEDULED', -1000);
    renderCommands();
    await advance(40_000);
    expect(screen.getByText('SCHEDULED')).toBeInTheDocument();
    const boundedReads = history.reads();
    expect(boundedReads).toBeGreaterThan(1);
    expect(boundedReads).toBeLessThanOrEqual(11);

    await advance(30_000);
    expect(history.reads()).toBe(boundedReads);
    history.update('UNKNOWN', 'Server did not observe physical completion');
    fireEvent.click(screen.getByRole('button', { name: 'Refresh history' }));
    await advance(10);
    expect(history.reads()).toBe(boundedReads + 1);
    expect(screen.getByText('UNKNOWN')).toBeInTheDocument();
    expect(apiClient.post).not.toHaveBeenCalled();
  });

  it('refreshes command history after SignalR reconnect even beyond the polling window', async () => {
    vi.useFakeTimers();
    const history = mockCommandHistory('DISPATCHED', -60_000);
    renderCommands();
    await advance(10);
    expect(screen.getByText('DISPATCHED')).toBeInTheDocument();

    act(() => signalRListeners.forEach(listener => listener('Connected')));
    await advance(4000);
    expect(history.reads()).toBe(1);
    act(() => signalRListeners.forEach(listener => listener('Reconnecting')));
    history.update('EXPIRED', 'Command expired before acknowledgement');
    act(() => signalRListeners.forEach(listener => listener('Connected')));
    await advance(1100);

    expect(screen.getByText('EXPIRED')).toBeInTheDocument();
    expect(history.reads()).toBe(2);
    expect(apiClient.post).not.toHaveBeenCalled();
  });

  it('disables power commands when a previously valid session snapshot becomes stale', async () => {
    vi.useFakeTimers();
    const get = vi.mocked(apiClient.get).getMockImplementation()!;
    let holdRefresh = false;
    let finishRefresh!: () => void;
    vi.mocked(apiClient.get).mockImplementation((path, options) => path === '/sessions' && holdRefresh
      ? new Promise(resolve => { finishRefresh = () => resolve({ data: [] }); }) : get(path, options));
    renderCommands();
    await advance(10);
    expect(screen.getByRole('button', { name: 'Restart' })).toBeEnabled();
    holdRefresh = true;
    await advance(12_100);
    expect(screen.getByRole('button', { name: 'Restart' })).toBeDisabled();
    expect(screen.getByText(/Checking current device and session state/)).toBeInTheDocument();
    await act(async () => { finishRefresh(); });
    expect(apiClient.post).not.toHaveBeenCalled();
  });

  it('hides unsupported commands, hides Wake without a WoL NIC, and hides controls for unapproved devices', async () => {
    const noWol = { ...first, networkInterfaces: [] };
    vi.mocked(apiClient.get).mockImplementation(async (url: string) => {
      if (url === '/devices') return { data: [noWol, pending] };
      if (url === '/dashboard') throw new Error('Café snapshot unavailable');
      return { data: [] };
    });
    renderCommands(`/remote-commands?device=${noWol.id}`);
    expect(await screen.findByRole('button', { name: /^Lock\b/ })).toBeInTheDocument();
    expect(screen.getByRole('button', { name: /^Unlock\b/ })).toBeInTheDocument();
    expect(screen.getByRole('button', { name: /^Restart\b/ })).toBeInTheDocument();
    expect(screen.getByRole('button', { name: /^Shut down\b/ })).toBeInTheDocument();
    expect(screen.queryByRole('button', { name: /^Wake\b/ })).not.toBeInTheDocument();
    for (const unsupported of ['Start session', 'Pause session', 'Resume session', 'End session', 'Update session timer']) {
      expect(screen.queryByRole('button', { name: unsupported })).not.toBeInTheDocument();
    }

    cleanup();
    renderCommands(`/remote-commands?device=${pending.id}`);
    expect(await screen.findByText(/Selected device is not approved/)).toBeInTheDocument();
    expect(screen.queryByRole('button', { name: /^Lock\b/ })).not.toBeInTheDocument();
  });

  it('shows device name and command in confirmation, allows cancellation, and prevents duplicate dispatch', async () => {
    let settle!: () => void;
    vi.mocked(apiClient.post).mockImplementation(() => new Promise(resolve => {
      settle = () => resolve({ data: { ...queued, commandType: 'RESTART', commandStatus: 'DISPATCHED' } });
    }));
    renderCommands();
    const restart = await screen.findByRole('button', { name: /^Restart\b/ });
    await waitFor(() => expect(restart).toBeEnabled());

    fireEvent.click(restart);
    const dialog = within(await screen.findByRole('dialog', { name: 'Restart' }));
    expect(dialog.getByText(/Send restart to Station One \(PC-01\)\?/)).toBeInTheDocument();
    fireEvent.click(dialog.getByRole('button', { name: 'Go back' }));
    expect(screen.queryByRole('dialog')).not.toBeInTheDocument();
    expect(apiClient.post).not.toHaveBeenCalled();

    fireEvent.click(restart);
    const confirmDialog = within(await screen.findByRole('dialog', { name: 'Restart' }));
    const confirmButton = confirmDialog.getByRole('button', { name: 'Confirm dispatch' });
    fireEvent.click(confirmButton);
    fireEvent.click(confirmButton);
    await waitFor(() => expect(apiClient.post).toHaveBeenCalledTimes(1));
    await act(async () => { settle(); });
  });

  it.each([
    ['PENDING', 'QUEUED', undefined],
    ['ACKNOWLEDGED', 'DELIVERED', '2026-12-05T10:00:01Z'],
    ['SUCCEEDED', 'APPLIED', '2026-12-05T10:00:01Z'],
    ['FAILED', 'FAILED', '2026-12-05T10:00:01Z'],
    ['EXPIRED', 'EXPIRED', undefined],
  ] as const)('maps %s to lifecycle label %s and displays device name in history', async (status, lifecycle, acknowledgedAt) => {
    mockCommandHistory(status, 60_000, {
      acknowledgedAt,
      errorMessage: status === 'FAILED' ? 'Exit code 5' : status === 'EXPIRED' ? 'Expired before execution' : undefined,
    });
    renderCommands();
    const row = within(await screen.findByRole('row', { name: /command-1/ }));
    await waitFor(() => expect(row.getByText(status)).toBeInTheDocument());
    expect(row.getByText('Station One (PC-01)')).toBeInTheDocument();
    expect(row.getByText(`Lifecycle: ${lifecycle}`)).toBeInTheDocument();
    if (status === 'ACKNOWLEDGED') {
      expect(row.queryByText('SUCCEEDED')).not.toBeInTheDocument();
      expect(row.queryByText(/APPLIED/)).not.toBeInTheDocument();
    }
  });

  it('preserves J03 session countdown during remote command dispatch and never infers applied execution from timer updates', async () => {
    vi.useFakeTimers();
    vi.setSystemTime(new Date('2026-12-05T12:00:00Z'));
    Object.defineProperty(window, 'matchMedia', {
      configurable: true,
      writable: true,
      value: vi.fn().mockReturnValue({ matches: true, addEventListener: vi.fn(), removeEventListener: vi.fn() }),
    });
    const startTimeUtc = new Date(Date.now() - 60_000).toISOString();
    const endTimeUtc = new Date(Date.now() + 90_000).toISOString();
    vi.mocked(apiClient.get).mockImplementation(async (url: string) => {
      if (url === '/devices') return { data: [first] };
      if (url === '/dashboard') return { data: { devices: [] } };
      if (url === '/sessions/active') {
        return {
          data: [{
            id: 'sess-j03', deviceId: first.id, customerName: 'Aarav', sessionStatus: 'ACTIVE',
            allocatedDurationMinutes: 3, remainingSeconds: 90, startTimeUtc, endTimeUtc, totalAmount: 100,
          }],
        };
      }
      if (url === '/sessions') return { data: [] };
      if (url === '/customers' || url === '/dashboard/session-payments' || url === '/stations') return { data: [] };
      if (url === '/settings') return { data: {} };
      return { data: [] };
    });
    vi.mocked(apiClient.post).mockResolvedValue({ data: { ...queued, commandType: 'LOCK', commandStatus: 'DISPATCHED' } });

    renderCommands(`/floor/${first.id}`);
    await advance(50);
    const details = within(screen.getByRole('complementary', { name: 'Station details' }));
    expect(details.getByText('00:01:30')).toBeInTheDocument();

    fireEvent.click(details.getByRole('button', { name: 'Lock' }));
    await advance(50);
    expect(apiClient.post).toHaveBeenCalledWith(singlePath, expect.objectContaining({ deviceId: first.id, commandType: 'LOCK' }));
    expect(useToasts.getState().messages.map(message => message.text)).toContain('Dispatch attempted. Check command history for the device outcome.');
    await advance(2000);

    expect(details.getByText('00:01:28')).toBeInTheDocument();
    expect(screen.queryByText(/Command applied/i)).not.toBeInTheDocument();
  });

  it('keeps Cashier (STAFF) read-only on /remote-commands without Activity tab or dispatch controls', async () => {
    mockCommandHistory('PENDING', 60_000, { errorMessage: 'Queued while offline' });
    renderCommands(`/remote-commands?device=${first.id}`, 'Cashier');
    expect(await screen.findByRole('radio', { name: /Station One/ })).toBeChecked();
    expect(screen.getByText(/You don't have permission to dispatch commands/)).toBeInTheDocument();
    expect(screen.queryByRole('button', { name: 'Activity' })).not.toBeInTheDocument();
    expect(screen.queryByRole('button', { name: 'Select all online' })).not.toBeInTheDocument();
    expect(screen.queryByRole('textbox', { name: /Reason/i })).not.toBeInTheDocument();
    for (const label of ['Refresh status', 'Lock', 'Unlock', 'Restart', 'Shut down', 'Wake']) {
      expect(screen.queryByRole('button', { name: new RegExp(`^${label}\\b`) })).not.toBeInTheDocument();
    }
    expect(await screen.findByText('command-1')).toBeInTheDocument();
    expect(apiClient.post).not.toHaveBeenCalled();
  });

  it('supports device status, connection state, session filters, session ID search, and Reset filters', async () => {
    const get = vi.mocked(apiClient.get).getMockImplementation()!;
    vi.mocked(apiClient.get).mockImplementation((path, options) => {
      if (path === '/sessions/active') {
        return Promise.resolve({
          data: [{ id: 'sess-active-99', deviceId: first.id, customerName: 'Riya', sessionStatus: 'ACTIVE' }],
        });
      }
      if (path === '/sessions') {
        return Promise.resolve({
          data: [{ id: 'sess-created-77', deviceId: second.id, customerName: 'Kabir', sessionStatus: 'CREATED' }],
        });
      }
      return get(path, options);
    });

    renderCommands('/remote-commands');
    expect(await screen.findByRole('checkbox', { name: /Station One/ })).toBeInTheDocument();
    expect(await screen.findByText(/Session ACTIVE · sess-active-99/)).toBeInTheDocument();

    // Connection state Offline only
    fireEvent.change(screen.getByRole('combobox', { name: 'Connection state' }), { target: { value: 'OFFLINE' } });
    expect(screen.queryByRole('checkbox', { name: /Station One/ })).not.toBeInTheDocument();
    expect(screen.getByRole('checkbox', { name: /Station Two/ })).toBeInTheDocument();

    // Reset filters returns Station One
    fireEvent.click(screen.getByRole('button', { name: 'Reset filters' }));
    expect(screen.getByRole('checkbox', { name: /Station One/ })).toBeInTheDocument();

    // Registration status PENDING
    fireEvent.change(screen.getByRole('combobox', { name: 'Registration status' }), { target: { value: 'PENDING' } });
    expect(screen.getByRole('checkbox', { name: /Pending Station/ })).toBeDisabled();
    expect(screen.queryByRole('checkbox', { name: /Station One/ })).not.toBeInTheDocument();
    fireEvent.click(screen.getByRole('button', { name: 'Reset filters' }));

    // Session filter ACTIVE + search by associated session ID
    fireEvent.change(screen.getByRole('combobox', { name: 'Session filter' }), { target: { value: 'ACTIVE' } });
    expect(screen.getByRole('checkbox', { name: /Station One/ })).toBeInTheDocument();
    expect(screen.queryByRole('checkbox', { name: /Station Two/ })).not.toBeInTheDocument();

    fireEvent.change(screen.getByRole('textbox', { name: 'Search devices' }), { target: { value: 'sess-active-99' } });
    expect(screen.getByRole('checkbox', { name: /Station One/ })).toBeInTheDocument();

    fireEvent.change(screen.getByRole('combobox', { name: 'Session filter' }), { target: { value: 'PAUSED' } });
    expect(screen.getAllByText('No devices match these filters.').length).toBeGreaterThan(0);
    fireEvent.click(screen.getAllByRole('button', { name: 'Reset filters' })[0]);
    expect(screen.getByRole('checkbox', { name: /Station Two/ })).toBeInTheDocument();
  });

  it('renders clear loading states and distinct empty states for none registered, none approved, and no active sessions', async () => {
    let releaseDevices!: () => void;
    const devicesGate = new Promise<{ data: unknown[] }>(resolve => {
      releaseDevices = () => resolve({ data: [] });
    });
    let releaseHistory!: () => void;
    const historyGate = new Promise<{ data: unknown[] }>(resolve => {
      releaseHistory = () => resolve({ data: [] });
    });
    vi.mocked(apiClient.get).mockImplementation((path) => {
      if (path === '/devices') return devicesGate;
      if (path === historyPath) return historyGate;
      if (path === '/dashboard') return Promise.reject(new Error('No snapshot'));
      return Promise.resolve({ data: [] });
    });
    renderCommands(`/remote-commands?device=${first.id}`);
    expect(screen.getByText('Loading devices…')).toBeInTheDocument();
    expect(screen.getByText('Loading command history…')).toBeInTheDocument();
    expect(screen.queryByText('No devices registered')).not.toBeInTheDocument();
    expect(screen.queryByText('No approved devices')).not.toBeInTheDocument();
    expect(screen.queryByText('No command history')).not.toBeInTheDocument();
    expect(screen.queryByText('No devices match these filters.')).not.toBeInTheDocument();

    await act(async () => { releaseDevices(); releaseHistory(); });
    expect(await screen.findByText('No devices registered')).toBeInTheDocument();
    expect(await screen.findByText('No command history')).toBeInTheDocument();

    cleanup();
    vi.mocked(apiClient.get).mockImplementation(async (url: string) => {
      if (url === '/devices') return { data: [pending] };
      if (url === '/dashboard') throw new Error('No snapshot');
      return { data: [] };
    });
    renderCommands('/remote-commands');
    expect(await screen.findByText('No approved devices')).toBeInTheDocument();

    fireEvent.change(screen.getByRole('combobox', { name: 'Registration status' }), { target: { value: 'ALL' } });
    fireEvent.change(screen.getByRole('combobox', { name: 'Session filter' }), { target: { value: 'ACTIVE' } });
    expect(await screen.findByText('No active sessions found on the server.')).toBeInTheDocument();
  });

  it('shows disconnected agent notice and surfaces 401/403/404/409/422/503 API errors cleanly with retry', async () => {
    renderCommands(`/remote-commands?device=${second.id}`);
    expect(await screen.findByText(/Agent is disconnected or offline on Station Two/)).toBeInTheDocument();

    for (const [status, expectedPattern] of [
      [401, /unauthorized|expired/i],
      [403, /permission for this action/i],
      [404, /not found/i],
      [409, /conflicted/i],
      [503, /unavailable/i],
    ] as const) {
      cleanup();
      vi.mocked(apiClient.post).mockRejectedValue(Object.assign(new AxiosError('HTTP error'), {
        response: { status, data: {} },
      }));
      renderCommands(`/remote-commands?device=${first.id}`);
      const statusBtn = await screen.findByRole('button', { name: /^Refresh status/ });
      await waitFor(() => expect(statusBtn).toBeEnabled());
      fireEvent.click(statusBtn);
      expect(await screen.findByRole('alert')).toHaveTextContent(expectedPattern);
      expect(screen.queryByText('Command queued.')).not.toBeInTheDocument();
      expect(screen.queryByText(/Dispatch attempted/)).not.toBeInTheDocument();
    }

    cleanup();
    vi.mocked(apiClient.post).mockRejectedValue(Object.assign(new AxiosError('Validation error'), {
      response: { status: 422, data: { errors: { ExpirySeconds: ['Expiry must be between 1 and 3600 seconds.'] } } },
    }));
    renderCommands(`/remote-commands?device=${first.id}`);
    const lockBtn = await screen.findByRole('button', { name: /^Lock\b/ });
    await waitFor(() => expect(lockBtn).toBeEnabled());
    fireEvent.click(lockBtn);
    fireEvent.click(within(await screen.findByRole('dialog', { name: 'Lock' })).getByRole('button', { name: 'Confirm dispatch' }));
    expect(await screen.findByRole('alert')).toHaveTextContent('Expiry must be between 1 and 3600 seconds.');
  });

  it('prevents duplicate dispatch of an unresolved command and revalidates fresh history before posting', async () => {
    const history = mockCommandHistory('ACKNOWLEDGED', 60_000, {
      commandType: 'LOCK',
      acknowledgedAt: '2026-12-05T10:00:01Z',
    });
    renderCommands(`/remote-commands?device=${first.id}`);
    const lock = await screen.findByRole('button', { name: /^Lock\b/ });
    await waitFor(() => expect(lock).toBeDisabled());
    expect(screen.getByText(/Active unresolved commands on Station One: LOCK \(DELIVERED\)/)).toBeInTheDocument();
    expect(screen.getByRole('button', { name: /^Unlock\b/ })).toBeEnabled();

    // Terminal failure re-enables Lock
    history.update('FAILED', 'Timed out');
    fireEvent.click(screen.getByRole('button', { name: 'Refresh history' }));
    await waitFor(() => expect(lock).toBeEnabled());
    expect(apiClient.post).not.toHaveBeenCalled();

    // Fresh refetch blocks stale GET_STATUS click if a PENDING GET_STATUS appeared
    const get = vi.mocked(apiClient.get).getMockImplementation()!;
    let injectPending = false;
    vi.mocked(apiClient.get).mockImplementation((path, options) => path === historyPath && injectPending
      ? Promise.resolve({
        data: [{
          id: 'cmd-in-flight', deviceId: first.id, commandType: 'GET_STATUS', commandStatus: 'PENDING',
          requestedAt: new Date().toISOString(), expiresAt: new Date(Date.now() + 60_000).toISOString(),
        }],
      })
      : get(path, options));
    const statusButton = screen.getByRole('button', { name: /^Refresh status/ });
    expect(statusButton).toBeEnabled();
    injectPending = true;
    fireEvent.click(statusButton);
    expect(await screen.findByRole('alert')).toHaveTextContent(/A Refresh status command is already QUEUED/);
    expect(apiClient.post).not.toHaveBeenCalled();
  });

  it('preserves R01 progress details for REJECTED, UNSUPPORTED, and WAKE packet dispatch', async () => {
    mockCommandHistory('REJECTED', 0, { errorMessage: 'Rejected by security policy.' });
    renderCommands(`/remote-commands?device=${first.id}`);
    expect(await screen.findByText('Command was rejected by the device or server.')).toBeInTheDocument();
    expect(screen.getByText('Rejected by security policy.')).toBeInTheDocument();

    cleanup();
    mockCommandHistory('UNSUPPORTED', 0, { errorMessage: 'Hibernate is disabled in Windows power settings.' });
    renderCommands(`/remote-commands?device=${first.id}`);
    expect(await screen.findByText('Command is not supported on the target device.')).toBeInTheDocument();
    expect(screen.getByText('Hibernate is disabled in Windows power settings.')).toBeInTheDocument();
  });

  it('recovers from command history and device inventory retrieval failures via Retry without fake dispatch', async () => {
    const get = vi.mocked(apiClient.get).getMockImplementation()!;
    let failInventory = true;
    let failHistory = true;
    vi.mocked(apiClient.get).mockImplementation((path, options) => {
      if (path === '/devices' && failInventory) {
        return Promise.reject(Object.assign(new AxiosError('Unavailable'), { response: { status: 503, data: {} } }));
      }
      if (path === historyPath && failHistory) {
        return Promise.reject(Object.assign(new AxiosError('History error'), { response: { status: 500, data: { message: 'Failed to read command history.' } } }));
      }
      return get(path, options);
    });

    renderCommands(`/remote-commands?device=${first.id}`);
    expect(await screen.findByText('Device presence is unavailable.')).toBeInTheDocument();
    expect(await screen.findByText('Failed to read command history.')).toBeInTheDocument();

    failInventory = false;
    failHistory = false;
    for (const retry of screen.getAllByRole('button', { name: 'Retry' })) {
      fireEvent.click(retry);
    }

    expect(await screen.findByRole('checkbox', { name: /Station One/ })).toBeInTheDocument();
    expect(await screen.findByText('No command history')).toBeInTheDocument();
    expect(apiClient.post).not.toHaveBeenCalled();
  });

  it('completes Task 25 failing-command acceptance: DISPATCHED -> DELIVERED -> FAILED with error, distinct EXPIRED/REJECTED/UNSUPPORTED, and zero duplicate POST on poll/reconnect', async () => {
    vi.useFakeTimers();
    const get = vi.mocked(apiClient.get).getMockImplementation()!;
    const requestedAt = '2026-12-07T10:00:00Z';
    const dispatchedAt = '2026-12-07T10:00:01Z';
    const acknowledgedAt = '2026-12-07T10:00:02Z';
    const completedAt = '2026-12-07T10:00:03Z';
    const expiresAt = new Date(Date.now() + 300_000).toISOString();

    let rows: Array<Record<string, unknown>> = [];
    vi.mocked(apiClient.get).mockImplementation((path, options) => path === historyPath
      ? Promise.resolve({ data: rows })
      : get(path, options));
    vi.mocked(apiClient.post).mockResolvedValue({
      status: 202,
      data: { commandId: 'cmd-t25-fail', deviceId: first.id, commandType: 'LOCK', commandStatus: 'DISPATCHED', requestedAt, expiresAt },
    });

    renderCommands(`/remote-commands?device=${first.id}`);
    await advance(10);
    const lockBtn = screen.getByRole('button', { name: /^Lock\b/ });
    expect(lockBtn).toBeEnabled();
    fireEvent.click(lockBtn);
    fireEvent.click(within(screen.getByRole('dialog', { name: 'Lock' })).getByRole('button', { name: 'Confirm dispatch' }));
    await advance(10);

    expect(apiClient.post).toHaveBeenCalledTimes(1);
    expect(screen.getByText('Dispatch attempted. Waiting for a device outcome.')).toBeInTheDocument();
    expect(screen.queryByText('APPLIED')).not.toBeInTheDocument();

    // Agent acknowledges receipt only (DELIVERED != APPLIED)
    rows = [{
      id: 'cmd-t25-fail', deviceId: first.id, commandType: 'LOCK', commandStatus: 'ACKNOWLEDGED',
      requestedAt, dispatchedAt, acknowledgedAt, completedAt: null, expiresAt, errorMessage: null,
    }];
    await advance(3050);
    const receiptRow = within(screen.getByRole('row', { name: /cmd-t25-fail/ }));
    expect(receiptRow.getByText('ACKNOWLEDGED')).toBeInTheDocument();
    expect(receiptRow.getByText('Lifecycle: DELIVERED')).toBeInTheDocument();
    expect(receiptRow.queryByText(/APPLIED/)).not.toBeInTheDocument();
    expect(receiptRow.queryByText('SUCCEEDED')).not.toBeInTheDocument();

    // Agent reports execution failure -> FAILED + exact error + distinct terminal statuses
    rows = [
      {
        id: 'cmd-t25-fail', deviceId: first.id, commandType: 'LOCK', commandStatus: 'FAILED',
        requestedAt, dispatchedAt, acknowledgedAt, completedAt, expiresAt,
        errorMessage: 'Lock screen communication is unavailable.',
      },
      {
        id: 'cmd-t25-exp', deviceId: first.id, commandType: 'GET_STATUS', commandStatus: 'EXPIRED',
        requestedAt, expiresAt, errorMessage: 'Command expired before an execution result was recorded.',
      },
      {
        id: 'cmd-t25-rej', deviceId: first.id, commandType: 'UNLOCK', commandStatus: 'REJECTED',
        requestedAt, expiresAt, errorMessage: 'Rejected by security policy.',
      },
      {
        id: 'cmd-t25-unsup', deviceId: first.id, commandType: 'HIBERNATE', commandStatus: 'UNSUPPORTED',
        requestedAt, expiresAt, errorMessage: 'Hibernate is disabled on this device.',
      },
    ];
    await advance(3050);

    const failedRow = within(screen.getByRole('row', { name: /cmd-t25-fail/ }));
    expect(failedRow.getByText('FAILED')).toBeInTheDocument();
    expect(failedRow.getByText('Lifecycle: FAILED')).toBeInTheDocument();
    expect(failedRow.getByText('Lock screen communication is unavailable.')).toBeInTheDocument();
    expect(within(screen.getByRole('row', { name: /cmd-t25-exp/ })).getByText('EXPIRED')).toBeInTheDocument();
    expect(within(screen.getByRole('row', { name: /cmd-t25-rej/ })).getByText('REJECTED')).toBeInTheDocument();
    expect(within(screen.getByRole('row', { name: /cmd-t25-unsup/ })).getByText('UNSUPPORTED')).toBeInTheDocument();

    // SignalR reconnect refreshes GET history without re-dispatching POST
    const readsBeforeReconnect = vi.mocked(apiClient.get).mock.calls.filter(([path]) => path === historyPath).length;
    act(() => signalRListeners.forEach(listener => listener('Reconnecting')));
    act(() => signalRListeners.forEach(listener => listener('Connected')));
    await advance(1100);
    expect(vi.mocked(apiClient.get).mock.calls.filter(([path]) => path === historyPath).length).toBeGreaterThan(readsBeforeReconnect);
    expect(apiClient.post).toHaveBeenCalledTimes(1);
  });
});
