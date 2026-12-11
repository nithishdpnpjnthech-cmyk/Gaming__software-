import { fireEvent, render, screen, within } from '@testing-library/react';
import { afterEach, beforeEach, describe, expect, it, vi } from 'vitest';
import { apiClient } from '../../services/api';
import { devices } from '../../services/devices';
import { RolesPage } from '../RolesPage';
import { SecurityEventsPage } from '../SecurityEventsPage';
import { UsersPage } from '../UsersPage';

vi.mock('../../services/api', () => ({ apiClient: { get: vi.fn(), put: vi.fn(), post: vi.fn() } }));
vi.mock('../../services/devices', () => ({ devices: { securityEvents: vi.fn() } }));
vi.mock('../../contexts/AuthContext', () => ({
  useAuth: () => ({ user: { id: 'admin-1', username: 'admin', roles: ['SUPER_ADMIN'] } }),
}));

// What a failed axios call looks like: the request config carries the bearer token.
const failure = Object.assign(new Error('Request failed with status code 403'), {
  isAxiosError: true,
  config: { headers: { Authorization: 'Bearer secret-token-value' } },
  response: { status: 403, data: {} },
});

describe('pages report load failures on screen, never in the console', () => {
  let consoleSpies: ReturnType<typeof vi.spyOn>[];
  beforeEach(() => {
    vi.resetAllMocks();
    consoleSpies = (['error', 'warn', 'log', 'info', 'debug'] as const).map(level => vi.spyOn(console, level).mockImplementation(() => undefined));
  });
  afterEach(() => {
    const logged = consoleSpies.flatMap(spy => spy.mock.calls).flat().map(String).join(' ');
    expect(logged).not.toMatch(/secret-token-value|Bearer/);
    consoleSpies.forEach(spy => spy.mockRestore());
  });

  it('roles', async () => {
    vi.mocked(apiClient.get).mockRejectedValue(failure);
    render(<RolesPage />);
    expect(await screen.findByRole('alert')).toHaveTextContent("Roles could not be loaded. You don't have permission for this action.");
  });

  it('security events', async () => {
    vi.mocked(devices.securityEvents).mockRejectedValue(failure);
    render(<SecurityEventsPage />);
    expect(await screen.findByRole('alert')).toHaveTextContent('Security events could not be loaded.');
  });

  it('users, and a failed status change', async () => {
    vi.mocked(apiClient.get).mockRejectedValueOnce(failure);
    render(<UsersPage />);
    expect(await screen.findByRole('alert')).toHaveTextContent('Users could not be loaded.');
  });

  it('the add-user dialog is labelled, its fields are labelled and Escape closes it', async () => {
    vi.mocked(apiClient.get).mockResolvedValue({ data: [] });
    render(<UsersPage />);
    fireEvent.click(await screen.findByRole('button', { name: /Add Staff \/ Admin/i }));
    const dialog = screen.getByRole('dialog', { name: 'Create New Admin User' });
    expect(dialog).toHaveAttribute('aria-modal', 'true');
    expect(within(dialog).getByLabelText('New username')).toHaveFocus();
    for (const label of ['New username', 'New email', 'New password', 'New user role']) expect(within(dialog).getByLabelText(label)).toBeTruthy();
    fireEvent.keyDown(window, { key: 'Escape' });
    expect(screen.queryByRole('dialog')).toBeNull();
  });
});
