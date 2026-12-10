import { describe, it, expect, vi, beforeEach } from 'vitest';
import { render, screen, fireEvent } from '@testing-library/react';
import { SettingsPage } from '../SettingsPage';
import { apiClient } from '../../services/api';

vi.mock('../../services/api', () => ({ apiClient: { get: vi.fn(), put: vi.fn() } }));
vi.mock('../../contexts/AuthContext', () => ({
  useAuth: () => ({ user: { id: 'admin-1', username: 'admin', roles: ['SUPER_ADMIN'] } }),
}));

describe('SettingsPage shows only server data', () => {
  beforeEach(() => { vi.resetAllMocks(); });

  it('shows the values the server returned and no sample defaults', async () => {
    vi.mocked(apiClient.get).mockResolvedValue({ data: { cafe_name: '"Server Cafe"', heartbeat_interval_seconds: '7', heartbeat_timeout_seconds: '21' } });
    render(<SettingsPage />);
    expect(await screen.findByDisplayValue('Server Cafe')).toBeTruthy();
    expect(screen.getByLabelText(/Heartbeat Interval/i)).toHaveValue(7);
    expect(screen.getByLabelText(/Offline Detection Timeout/i)).toHaveValue(21);
    expect(screen.queryByDisplayValue('Elite Gaming Lounge')).toBeNull();
  });

  it('leaves unset values empty instead of inventing them', async () => {
    vi.mocked(apiClient.get).mockResolvedValue({ data: {} });
    render(<SettingsPage />);
    expect(await screen.findByRole('button', { name: /Save Settings/i })).toBeEnabled();
    expect(screen.getByLabelText('Gaming Cafe Name')).toHaveValue('');
    expect(screen.getByLabelText(/Heartbeat Interval/i)).toHaveValue(null);
  });

  it('turns saving off and offers a retry when the server values could not be loaded', async () => {
    vi.mocked(apiClient.get).mockRejectedValueOnce(new Error('offline'));
    render(<SettingsPage />);
    expect(await screen.findByRole('alert')).toHaveTextContent('saving is turned off');
    expect(screen.getByRole('button', { name: /Save Settings/i })).toBeDisabled();
    expect(screen.getByRole('button', { name: 'Save tax settings' })).toBeDisabled();
    vi.mocked(apiClient.get).mockResolvedValueOnce({ data: { cafe_name: '"Server Cafe"' } });
    fireEvent.click(screen.getByRole('button', { name: 'Retry' }));
    expect(await screen.findByDisplayValue('Server Cafe')).toBeTruthy();
    expect(screen.queryByRole('alert')).toBeNull();
    expect(apiClient.put).not.toHaveBeenCalled();
  });
});
