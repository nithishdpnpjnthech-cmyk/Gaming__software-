import { apiClient } from './api';
import type { GamingSession } from '../types';
import { remainingMs, type TimedSession } from './session-clock';

export type SessionAction = 'pause' | 'resume' | 'extend' | 'end';

export function canActOnSession(session: GamingSession | undefined, action: SessionAction, now = Date.now()) {
  if (!session || session.actualEndTimeUtc) return false;
  const active = session.sessionStatus === 'ACTIVE';
  const paused = session.sessionStatus === 'PAUSED';
  if (!active && !paused) return false;
  if (action === 'end') return true;
  if ((action === 'pause' && !active) || (action === 'resume' && !paused)) return false;
  // Time left comes from the server's remainingSeconds, never from endTimeUtc compared with this
  // browser's clock, which can be minutes away from the server's. A session already counting on
  // screen carries its own countdown; one read straight from the API is only as old as the response.
  const left = 'deadline' in session ? remainingMs(session as TimedSession, now) : session.remainingSeconds * 1000;
  return Number.isFinite(left) && left > 0;
}

export async function verifySessionAction(id: string, action: SessionAction) {
  const { data } = await apiClient.get<GamingSession>('/sessions/' + id);
  if (data?.id !== id || !canActOnSession(data, action)) {
    throw new Error(`This session can no longer be changed with ${action}. Refresh session data and try again.`);
  }
}
