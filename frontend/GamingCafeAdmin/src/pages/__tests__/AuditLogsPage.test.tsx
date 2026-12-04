import { render, screen } from '@testing-library/react';
import { describe, expect, it, vi } from 'vitest';
import { AuditLogsPage } from '../AuditLogsPage';

vi.mock('../../services/devices', () => ({ devices: { auditLog: vi.fn().mockRejectedValue(new Error('offline')) } }));

describe('Audit logs', () => {
  it('reports a failed server request rather than claiming there are no records', async () => {
    render(<AuditLogsPage />);
    expect(await screen.findByRole('alert')).toHaveTextContent('Unable to refresh audit logs');
    expect(screen.getByText('Audit logs are unavailable.')).toBeTruthy();
    expect(screen.queryByText('No audit logs recorded yet.')).toBeNull();
  });
});
