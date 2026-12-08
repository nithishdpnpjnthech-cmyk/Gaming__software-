import { apiClient } from './api';
import type { GamingSession } from '../types';

export type SessionAction = 'pause' | 'resume' | 'extend' | 'end';

export function canActOnSession(session: GamingSession | undefined, action: SessionAction, now = Date.now()) {
  if (!session || session.actualEndTimeUtc) return false;
  const active = session.sessionStatus === 'ACTIVE';
  const paused = session.sessionStatus === 'PAUSED';
  if (!active && !paused) return false;
  if (action === 'end') return true;
  if ((action === 'pause' && !active) || (action === 'resume' && !paused)) return false;
  return active ? Date.parse(session.endTimeUtc ?? '') > now
    : Number.isFinite(session.remainingSeconds) && session.remainingSeconds > 0;
}

export async function verifySessionAction(id: string, action: SessionAction) {
  const { data } = await apiClient.get<GamingSession>('/sessions/' + id);
  if (data?.id !== id || !canActOnSession(data, action)) {
    throw new Error(`This session can no longer be changed with ${action}. Refresh session data and try again.`);
  }
}
