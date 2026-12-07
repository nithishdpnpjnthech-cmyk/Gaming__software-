import { describe, expect, it } from 'vitest';
import { deadlineFrom, mergeActiveSessions, remainingMs, steadyDeadline, type TimedSession } from './session-clock';
import type { GamingSession } from '../types';

const t0 = Date.parse('2026-12-07T10:00:00Z');
const session = (patch: Partial<GamingSession> = {}) => ({
  id: 's-1', deviceId: 'pc-1', sessionStatus: 'ACTIVE', remainingSeconds: 600, allocatedDurationMinutes: 60,
  // endTimeUtc deliberately disagrees with remainingSeconds (browser clock off by 5 min).
  endTimeUtc: new Date(t0 + 900_000).toISOString(), ...patch,
}) as GamingSession;

describe('session clock', () => {
  it('counts from remainingSeconds as received, never endTimeUtc', () => {
    const { sessions } = mergeActiveSessions(undefined, [session()], t0);
    expect(sessions[0].deadline).toBe(t0 + 600_000);
    expect(remainingMs(sessions[0], t0 + 60_000)).toBe(540_000);
    expect(deadlineFrom(undefined, t0)).toBeNaN();
  });

  it('a refresh does not reset or extend the time', () => {
    const first = mergeActiveSessions(undefined, [session()], t0).sessions;
    // Reload 2 minutes later: server now says 480 s; the deadline stays the same.
    const again = mergeActiveSessions(first, [session({ remainingSeconds: 480 })], t0 + 120_000);
    expect(again.changed).toBe(false);
    expect(again.sessions[0].deadline).toBe(t0 + 600_000);
    expect(steadyDeadline(t0, t0 + 1500)).toBe(t0 + 1500);
  });

  it('pause freezes, resume and extend re-anchor, ended sessions drop out', () => {
    const shown = mergeActiveSessions(undefined, [session()], t0).sessions;
    const paused = mergeActiveSessions(shown, [session({ sessionStatus: 'PAUSED', remainingSeconds: 500 })], t0 + 100_000);
    expect(paused.changed).toBe(true);
    expect(remainingMs(paused.sessions[0], t0 + 900_000)).toBe(500_000);

    const resumed = mergeActiveSessions(paused.sessions, [session({ remainingSeconds: 500 })], t0 + 400_000);
    expect(resumed.changed).toBe(true);
    expect(resumed.sessions[0].deadline).toBe(t0 + 900_000);

    const extended = mergeActiveSessions(resumed.sessions, [session({ remainingSeconds: 2300, allocatedDurationMinutes: 90 })], t0 + 400_000);
    expect(extended.changed).toBe(true);
    expect(extended.sessions[0].deadline).toBe(t0 + 2_700_000);

    const done = mergeActiveSessions(extended.sessions, [session({ sessionStatus: 'COMPLETED', remainingSeconds: 0 })], t0 + 500_000);
    expect(done).toEqual({ sessions: [] as TimedSession[], changed: true });
  });
});
