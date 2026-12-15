import { describe, expect, it } from 'vitest';
import { endOfDayUtc, startOfDayUtc } from '../date-range';
import billing from '../../pages/BillingPage.tsx?raw';
import audit from '../../pages/AuditLogsPage.tsx?raw';
import reports from '../../pages/ReportsPage.tsx?raw';
import expenses from '../../../AdminDashboard/src/features/operations/Expenses.tsx?raw';

describe('date range filters', () => {
  it('covers the whole of the first and last chosen day', () => {
    expect(startOfDayUtc('2026-12-10')).toBe('2026-12-10T00:00:00Z');
    expect(endOfDayUtc('2026-12-10')).toBe('2026-12-10T23:59:59.999Z');
  });

  it('keeps a record made in the last second of the last day inside the range', () => {
    const from = Date.parse(startOfDayUtc('2026-12-10'));
    const to = Date.parse(endOfDayUtc('2026-12-10'));
    for (const at of ['2026-12-10T00:00:00.000Z', '2026-12-10T12:00:00Z', '2026-12-10T23:59:59.000Z', '2026-12-10T23:59:59.500Z']) {
      expect(Date.parse(at)).toBeGreaterThanOrEqual(from);
      expect(Date.parse(at)).toBeLessThanOrEqual(to);
    }
    expect(Date.parse('2026-12-11T00:00:00.000Z')).toBeGreaterThan(to);
  });

  it('survives a round trip through toISOString, as the billing filter does', () => {
    expect(new Date(endOfDayUtc('2026-12-10')).toISOString()).toBe('2026-12-10T23:59:59.999Z');
  });

  it.each([['billing', billing], ['audit log', audit], ['reports', reports], ['expenses', expenses]])(
    'the %s date filter ends on the last millisecond of the day, not at 23:59:59',
    (_name, source) => {
      expect(source).not.toMatch(/T23:59:59Z/);
      expect(source).toContain('endOfDayUtc(');
    },
  );
});
