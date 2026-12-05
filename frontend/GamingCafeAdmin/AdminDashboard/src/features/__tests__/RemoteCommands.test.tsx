import { afterEach, beforeEach, describe, expect, it, vi } from 'vitest';
import { cleanup, fireEvent, render, screen, waitFor, within } from '@testing-library/react';
import { QueryClient, QueryClientProvider } from '@tanstack/react-query';
import { MemoryRouter, useLocation } from 'react-router-dom';
import { AxiosError } from 'axios';
import { App } from '../../App';
import { apiClient } from '../../../../src/services/api';
import { useAuth } from '../../../../shared-ui/src/store';
import type { Role } from '../../../../shared-ui/src/types';

vi.mock('../../../../shared-ui/src/BrandLogo', () => ({ BrandLogo: () => null }));
vi.mock('../../../../src/services/api', () => ({ apiClient: { get: vi.fn(), post: vi.fn() } }));

let serverRole: string;
vi.mock('../../../../src/contexts/AuthContext', () => ({
  AuthProvider: ({ children }: { children: React.ReactNode }) => children,
  useAuth: () => ({ user: { username: 'operator', roles: [serverRole] }, isLoading: false }),
}));

vi.mock('../../../../src/services/signalr', () => ({
  getSignalRConnection: () => ({ on: vi.fn(), off: vi.fn() }),
  startSignalR: vi.fn().mockResolvedValue(undefined),
  stopSignalR: vi.fn().mockResolvedValue(undefined),
  subscribeSignalRState: () => () => {},
  paymentEvents: [],
}));

const first = { id: 'device-1', displayName: 'Station One', deviceCode: 'PC-01', registrationStatus: 'APPROVED', isOnline: true };
const second = { ...first, id: 'device-2', displayName: 'Station Two', deviceCode: 'PC-02', isOnline: false };
const pending = { ...first, id: 'device-3', displayName: 'Pending Station', deviceCode: 'PC-03', registrationStatus: 'PENDING' };
const queued = { deviceId: first.id, commandId: 'command-1', commandType: 'LOCK', commandStatus: 'PENDING' };
const singlePath = '/devices/commands/dispatch';
const bulkPath = '/devices/commands/dispatch-bulk';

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
    useAuth.getState().signOut();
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

  it('shows the server rejection without a dispatch result', async () => {
    vi.mocked(apiClient.post).mockRejectedValue(apiError(400));
    renderCommands();
    const restart = await screen.findByRole('button', { name: /^Restart\b/ });
    await waitFor(() => expect(restart).toBeEnabled());
    fireEvent.click(restart);
    fireEvent.click(within(await screen.findByRole('dialog', { name: 'Restart' })).getByRole('button', { name: 'Confirm dispatch' }));
    expect(await screen.findByRole('alert')).toHaveTextContent('Power commands are disabled while a session is active or reserved.');
    expect(screen.queryByText('Command queued.')).not.toBeInTheDocument();
    expect(screen.queryByText(/Dispatch attempted/)).not.toBeInTheDocument();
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
});
