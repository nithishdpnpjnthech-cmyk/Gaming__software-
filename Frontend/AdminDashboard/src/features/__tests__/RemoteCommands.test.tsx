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

  it('disables conflicting commands while a restart is scheduled, says what is running, and restores them on the outcome', async () => {
    const history = mockCommandHistory('SCHEDULED', 300_000);
    vi.useFakeTimers();
    renderCommands();
    await advance(1_000);

    for (const name of ['Launch game', 'Update client', 'Enter maintenance', 'Unlock'])
      expect(screen.getByRole('button', { name })).toBeDisabled();
    for (const name of ['Refresh status', 'Lock', 'Player message'])
      expect(screen.getByRole('button', { name })).toBeEnabled();
    const running = screen.getByRole('region', { name: 'Commands in progress' });
    expect(running).toHaveTextContent('RESTART on Station One');
    expect(running).toHaveTextContent(/\d+ s elapsed/);

    history.update('SUCCEEDED', '');
    await advance(10_000);

    expect(screen.queryByRole('region', { name: 'Commands in progress' })).not.toBeInTheDocument();
    for (const name of ['Launch game', 'Update client', 'Enter maintenance', 'Unlock'])
      expect(screen.getByRole('button', { name })).toBeEnabled();
    // Let scheduled animation frames run while the fake clock still owns them, or they never run for later tests.
    cleanup();
    await advance(1_000);
  });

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

  it('distinguishes completion lock visibility states in Device Approval and Command History', async () => {
    const completionDevices = [
      { ...first, id: 'd-pending', displayName: 'PC Pending', deviceCode: 'PC-11', lockState: 'LOCK_PENDING' },
      { ...first, id: 'd-dispatched', displayName: 'PC Dispatched', deviceCode: 'PC-12', lockState: 'LOCK_DISPATCHED' },
      { ...first, id: 'd-observed', displayName: 'PC Observed', deviceCode: 'PC-13', lockState: 'LOCKED', observedKioskState: 'LOCKED' },
      { ...first, id: 'd-unlocked', displayName: 'PC Unlocked', deviceCode: 'PC-13U', lockState: 'UNLOCKED', desiredKioskState: 'UNLOCKED', observedKioskState: 'UNLOCKED' },
      { ...first, id: 'd-failed', displayName: 'PC Failed', deviceCode: 'PC-14', lockState: 'LOCK_FAILED' },
      { ...first, id: 'd-exhausted', displayName: 'PC Exhausted', deviceCode: 'PC-15', lockState: 'RETRY_EXHAUSTED' },
      { ...first, id: 'd-superseded', displayName: 'PC Superseded', deviceCode: 'PC-16', lockState: 'LOCK_SUPERSEDED' },
      { ...first, id: 'd-mismatch', displayName: 'PC Mismatch', deviceCode: 'PC-16M', lockState: 'STATE_MISMATCH' },
      { ...second, id: 'd-offline', displayName: 'PC Offline', deviceCode: 'PC-17', lockState: 'OBSERVED_UNKNOWN' },
      { ...first, id: 'd-stale', displayName: 'PC Unavailable', deviceCode: 'PC-18', lockState: 'OBSERVED_UNKNOWN' },
      { ...first, id: 'd-maint', displayName: 'PC Maintenance', deviceCode: 'PC-19', isMaintenance: true, lockState: 'MAINTENANCE' },
    ];
    vi.mocked(apiClient.get).mockImplementation(async (url: string) => {
      if (url === '/devices') return { data: completionDevices };
      if (url === '/dashboard') throw new Error('Snapshot unavailable');
      return { data: [] };
    });
    renderCommands('/devices');
    fireEvent.click(await screen.findByRole('button', { name: /^Approved/ }));
    for (const label of [
      'Lock pending',
      'Lock dispatched, unconfirmed',
      'Observed locked',
      'Unlocked',
      'Lock execution failed',
      'Retry exhausted',
      'Lock superseded',
      'Kiosk state mismatch',
      'Agent offline; observation unknown',
      'Observation unavailable or stale',
    ]) {
      expect(await screen.findByText(label)).toBeInTheDocument();
    }
    fireEvent.change(screen.getByLabelText('Filter table'), { target: { value: 'PC Maintenance' } });
    expect(await screen.findByText('Maintenance mode')).toBeInTheDocument();
  });

  it('sends a client update only from the list of stored releases, without a typed address or hash', async () => {
    const releases = [
      { version: '1.0.2.14', fileName: 'GamingCafe.ClientSetup.exe', sha256: 'AB'.repeat(32), sizeBytes: 52_000_000, signed: true, approvedSigner: true,
        eligible: true, signerSubject: 'CN=Cafe Publisher', blocker: null, uploadedAtUtc: new Date().toISOString() },
      { version: '1.0.2.13', fileName: 'GamingCafe.ClientSetup.exe', sha256: 'CD'.repeat(32), sizeBytes: 51_000_000, signed: false, approvedSigner: false,
        eligible: false, blocker: 'The package is not code-signed, so gaming PCs will refuse it.', uploadedAtUtc: new Date().toISOString() },
    ];
    const get = vi.mocked(apiClient.get).getMockImplementation()!;
    vi.mocked(apiClient.get).mockImplementation((path, options) => path === '/client-updates/packages'
      ? Promise.resolve({ data: releases }) : get(path, options));
    vi.mocked(apiClient.post).mockResolvedValue({ data: { ...queued, commandType: 'UPDATE_CLIENT', commandStatus: 'DISPATCHED' } });
    renderCommands();
    const button = await screen.findByRole('button', { name: /^Update client/ });
    await waitFor(() => expect(button).toBeEnabled());
    fireEvent.click(button);
    const dialog = within(await screen.findByRole('dialog', { name: 'Update client' }));
    expect(dialog.queryByLabelText(/HTTPS URL/)).not.toBeInTheDocument();
    expect(dialog.queryByLabelText(/SHA-256/)).not.toBeInTheDocument();
    const choice = await dialog.findByLabelText('Client release');
    await waitFor(() => expect(dialog.getByRole('option', { name: /1\.0\.2\.14/ })).toBeInTheDocument());
    expect(dialog.getByRole('option', { name: /1\.0\.2\.13/ })).toBeDisabled();
    // Staff and managers see the list but cannot upload; only the owner can.
    expect(dialog.queryByLabelText(/Upload a client release/)).not.toBeInTheDocument();
    fireEvent.change(choice, { target: { value: '1.0.2.14' } });
    fireEvent.click(dialog.getByRole('button', { name: 'Confirm dispatch' }));
    await waitFor(() => expect(apiClient.post).toHaveBeenCalledTimes(1));
    const [path, body] = vi.mocked(apiClient.post).mock.calls[0] as [string, { commandType: string; payloadJson: string }];
    expect(path).toBe(singlePath);
    expect(body.commandType).toBe('UPDATE_CLIENT');
    expect(JSON.parse(body.payloadJson)).toEqual({ packageVersion: '1.0.2.14' });
  });

  it('does not offer Enter maintenance twice for a PC that is already in maintenance', async () => {
    const get = vi.mocked(apiClient.get).getMockImplementation()!;
    vi.mocked(apiClient.get).mockImplementation((path, options) => path === '/devices'
      ? Promise.resolve({ data: [{ ...first, isMaintenance: true }, second, pending] }) : get(path, options));
    renderCommands();
    const enter = await screen.findByRole('button', { name: /^Enter maintenance/ });
    await waitFor(() => expect(enter).toBeDisabled());
    expect(screen.getByRole('button', { name: /^Exit maintenance/ })).toBeEnabled();
    expect(enter).toHaveAttribute('title', expect.stringMatching(/already in maintenance/));
  });
});
