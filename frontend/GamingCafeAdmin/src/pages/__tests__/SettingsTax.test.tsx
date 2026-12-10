import { describe, it, expect, vi, beforeEach } from 'vitest';
import { render, screen, fireEvent, waitFor } from '@testing-library/react';
import { SettingsPage } from '../SettingsPage';
import { apiClient } from '../../services/api';
import { fetchSessionPriceQuote } from '../../services/session-billing-api';

vi.mock('../../services/api', () => ({
  apiClient: { get: vi.fn(), put: vi.fn() },
}));

vi.mock('../../services/session-billing-api', () => ({
  fetchSessionPriceQuote: vi.fn(),
}));

vi.mock('../../contexts/AuthContext', () => ({
  useAuth: () => ({ user: { id: 'admin-1', username: 'admin', roles: ['SUPER_ADMIN'] } }),
}));

// Values below are test fixtures only, not approved business values.
describe('SettingsPage tax settings', () => {
  beforeEach(() => {
    vi.clearAllMocks();
    (apiClient.get as any).mockResolvedValue({ data: {} });
    (apiClient.put as any).mockResolvedValue({ data: {} });
  });

  it('saves the tax rate and the tax method together', async () => {
    render(<SettingsPage />);
    fireEvent.change(await screen.findByLabelText('Tax percentage'), { target: { value: '12.5' } });
    fireEvent.change(screen.getByLabelText('How tax is applied'), { target: { value: 'EXCLUSIVE' } });
    fireEvent.click(screen.getByText('Save tax settings'));
    await waitFor(() => expect(screen.getByRole('status').textContent).toContain('Tax settings saved'));
    expect(apiClient.put).toHaveBeenCalledWith('/settings/billing.tax_percent', JSON.stringify('12.5'));
    expect(apiClient.put).toHaveBeenCalledWith('/settings/billing.tax_method', JSON.stringify('"EXCLUSIVE"'));
  });

  it('does not save without a tax method and has no default method', async () => {
    render(<SettingsPage />);
    expect((await screen.findByLabelText('How tax is applied') as HTMLSelectElement).value).toBe('');
    fireEvent.change(screen.getByLabelText('Tax percentage'), { target: { value: '10' } });
    fireEvent.submit(screen.getByText('Save tax settings').closest('form')!);
    await waitFor(() => expect(screen.getByRole('status').textContent).toContain('Select how tax is applied'));
    expect(apiClient.put).not.toHaveBeenCalled();
  });

  it('requires owner approval for 0% and stores the approval first', async () => {
    render(<SettingsPage />);
    fireEvent.change(await screen.findByLabelText('Tax percentage'), { target: { value: '0' } });
    fireEvent.change(screen.getByLabelText('How tax is applied'), { target: { value: 'INCLUSIVE' } });
    fireEvent.submit(screen.getByText('Save tax settings').closest('form')!);
    await waitFor(() => expect(screen.getByRole('status').textContent).toContain('owner approval'));
    expect(apiClient.put).not.toHaveBeenCalled();
    fireEvent.click(screen.getByLabelText('The owner has approved a 0% tax rate'));
    fireEvent.submit(screen.getByText('Save tax settings').closest('form')!);
    await waitFor(() => expect(screen.getByRole('status').textContent).toContain('Tax settings saved'));
    expect((apiClient.put as any).mock.calls[0]).toEqual(['/settings/billing.tax_zero_rate_approved', JSON.stringify('true')]);
  });

  it('shows the server message when saving fails', async () => {
    (apiClient.put as any).mockRejectedValue({ isAxiosError: true, response: { data: { message: 'billing.tax_percent must have at most 2 decimal places.' } } });
    render(<SettingsPage />);
    fireEvent.change(await screen.findByLabelText('Tax percentage'), { target: { value: '5' } });
    fireEvent.change(screen.getByLabelText('How tax is applied'), { target: { value: 'INCLUSIVE' } });
    fireEvent.submit(screen.getByText('Save tax settings').closest('form')!);
    await waitFor(() => expect(screen.getByRole('status').textContent).toContain('at most 2 decimal places'));
  });
  it('saves general settings in the format the settings API accepts', async () => {
    (apiClient.get as any).mockResolvedValue({ data: { cafe_name: '"Test Cafe"', heartbeat_interval_seconds: '5', heartbeat_timeout_seconds: '15' } });
    render(<SettingsPage />);
    await screen.findByDisplayValue('Test Cafe');
    fireEvent.click(screen.getByText('Save Settings'));
    await waitFor(() => expect(screen.getByText('System settings saved successfully!')).toBeTruthy());
    expect(apiClient.put).toHaveBeenCalledWith('/settings/heartbeat_interval_seconds', JSON.stringify('5'));
    expect(apiClient.put).toHaveBeenCalledWith('/settings/heartbeat_timeout_seconds', JSON.stringify('15'));
    expect(apiClient.put).toHaveBeenCalledWith('/settings/cafe_name', JSON.stringify('"Test Cafe"'));
  });
  it('saves quote validity only when entered and rejects invalid minutes', async () => {
    render(<SettingsPage />);
    fireEvent.change(await screen.findByLabelText('Tax percentage'), { target: { value: '5' } });
    fireEvent.change(screen.getByLabelText('How tax is applied'), { target: { value: 'INCLUSIVE' } });
    fireEvent.change(screen.getByLabelText('Quote validity (minutes)'), { target: { value: '0' } });
    fireEvent.submit(screen.getByText('Save tax settings').closest('form')!);
    await waitFor(() => expect(screen.getByRole('status').textContent).toContain('1 to 1440'));
    expect(apiClient.put).not.toHaveBeenCalled();
    fireEvent.change(screen.getByLabelText('Quote validity (minutes)'), { target: { value: '30' } });
    fireEvent.submit(screen.getByText('Save tax settings').closest('form')!);
    await waitFor(() => expect(screen.getByRole('status').textContent).toContain('Tax settings saved'));
    expect(apiClient.put).toHaveBeenCalledWith('/settings/billing.quote_validity_minutes', JSON.stringify('30'));
  });

  it('refreshes persisted settings after save and verifies a live quote from PricingEngine', async () => {
    (apiClient.get as any)
      .mockResolvedValueOnce({ data: { 'billing.tax_percent': '10', 'billing.tax_method': '"INCLUSIVE"' } })
      .mockResolvedValueOnce({ data: { 'billing.tax_percent': '18', 'billing.tax_method': '"EXCLUSIVE"', 'billing.quote_validity_minutes': '15' } });
    (fetchSessionPriceQuote as any).mockResolvedValue({
      pricingType: 'HOURLY',
      appliedRateName: 'Standard Hourly',
      baseAmount: 100,
      gstPercentage: 18,
      taxMethod: 'EXCLUSIVE',
      taxAmount: 18,
      totalAmount: 118,
    });

    render(<SettingsPage />);
    expect((await screen.findByLabelText('Tax percentage') as HTMLInputElement).value).toBe('10');

    fireEvent.change(screen.getByLabelText('Tax percentage'), { target: { value: '18' } });
    fireEvent.change(screen.getByLabelText('How tax is applied'), { target: { value: 'EXCLUSIVE' } });
    fireEvent.click(screen.getByText('Save tax settings'));

    await waitFor(() => expect(screen.getByRole('status').textContent).toContain('Tax settings saved'));
    await waitFor(() => expect((apiClient.get as any).mock.calls.length).toBeGreaterThanOrEqual(2));

    fireEvent.click(screen.getByText('Verify live quote'));
    await waitFor(() => expect(fetchSessionPriceQuote).toHaveBeenCalledWith({
      pricingType: 'HOURLY',
      durationMinutes: 60,
    }));
    expect(await screen.findByText('Standard Hourly')).toBeTruthy();
    expect(screen.getByText('18% (EXCLUSIVE)')).toBeTruthy();
    expect(screen.getByText('₹18.00')).toBeTruthy();
    expect(screen.getByText('₹118.00')).toBeTruthy();
  });

  it('displays server error when live quote verification fails', async () => {
    (fetchSessionPriceQuote as any).mockRejectedValue({ response: { data: { message: 'Tax configuration incomplete' } } });
    render(<SettingsPage />);
    fireEvent.click(await screen.findByText('Verify live quote'));
    expect(await screen.findByRole('alert')).toHaveTextContent('Tax configuration incomplete');
  });
});
