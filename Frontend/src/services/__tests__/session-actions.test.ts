// Whether Pause, Resume or Extend is offered must follow the server's remaining time,
// not the browser clock: the counter PC's clock can be minutes away from the server's.
import { describe, expect, it } from 'vitest';
import { canActOnSession } from '../session-actions';
import { mergeActiveSessions } from '../session-clock';
import type { GamingSession } from '../../types';

const now = Date.parse('2026-12-11T10:00:00Z');
const session = (patch: Partial<GamingSession>) => ({
  id: 's-1', deviceId: 'pc-1', sessionStatus: 'ACTIVE', remainingSeconds: 600, allocatedDurationMinutes: 60,
  endTimeUtc: new Date(now + 600_000).toISOString(), ...patch,
}) as GamingSession;

describe('canActOnSession follows the server time', () => {
  it('a browser clock that is ahead of the server does not block a session that still has time', () => {
    // The browser thinks the scheduled end passed 20 minutes ago; the server says 10 minutes remain.
    const s = session({ endTimeUtc: new Date(now - 20 * 60_000).toISOString(), remainingSeconds: 600 });
    for (const action of ['pause', 'extend', 'end'] as const) expect(canActOnSession(s, action, now), action).toBe(true);
  });

  it('a browser clock that is behind does not keep a finished session open', () => {
    const s = session({ endTimeUtc: new Date(now + 3600_000).toISOString(), remainingSeconds: 0 });
    expect(canActOnSession(s, 'pause', now)).toBe(false);
    expect(canActOnSession(s, 'extend', now)).toBe(false);
    // Ending is always allowed while the session is live: it is how a finished session is closed.
    expect(canActOnSession(s, 'end', now)).toBe(true);
  });

  it('a counting session stops offering pause and extend once its own countdown reaches zero', () => {
    const [timed] = mergeActiveSessions(undefined, [session({ remainingSeconds: 30 })], now).sessions;
    expect(canActOnSession(timed, 'pause', now + 10_000)).toBe(true);
    expect(canActOnSession(timed, 'pause', now + 31_000)).toBe(false);
    expect(canActOnSession(timed, 'extend', now + 31_000)).toBe(false);
  });

  it('a counting session is not judged by endTimeUtc even when that is wrong', () => {
    const [timed] = mergeActiveSessions(undefined, [session({ remainingSeconds: 600, endTimeUtc: new Date(now - 3600_000).toISOString() })], now).sessions;
    expect(canActOnSession(timed, 'pause', now + 1000)).toBe(true);
  });

  it('a paused session with time left can be resumed, and one with none cannot', () => {
    expect(canActOnSession(session({ sessionStatus: 'PAUSED', remainingSeconds: 300 }), 'resume', now)).toBe(true);
    expect(canActOnSession(session({ sessionStatus: 'PAUSED', remainingSeconds: 0 }), 'resume', now)).toBe(false);
    expect(canActOnSession(session({ sessionStatus: 'PAUSED', remainingSeconds: 300 }), 'pause', now)).toBe(false);
  });

  it('an active session cannot be resumed', () => {
    expect(canActOnSession(session({}), 'resume', now)).toBe(false);
  });

  it('a session without a usable time cannot be paused or extended', () => {
    const s = session({ remainingSeconds: undefined as unknown as number });
    expect(canActOnSession(s, 'pause', now)).toBe(false);
    expect(canActOnSession(s, 'extend', now)).toBe(false);
  });

  it('finished, cancelled, missing or already-ended sessions allow nothing', () => {
    expect(canActOnSession(undefined, 'end', now)).toBe(false);
    for (const status of ['COMPLETED', 'CANCELLED', 'TERMINATED', 'CREATED'] as const) {
      expect(canActOnSession(session({ sessionStatus: status }), 'end', now), status).toBe(false);
    }
    expect(canActOnSession(session({ actualEndTimeUtc: new Date(now).toISOString() }), 'end', now)).toBe(false);
  });
});
