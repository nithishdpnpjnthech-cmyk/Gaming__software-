import type { GamingSession } from '../types';

/**
 * Session timers on the admin screens.
 *
 * The server and the Client Agent both count `remainingSeconds`. The browser clock on the
 * counter PC can be minutes off from the server, so `endTimeUtc - Date.now()` shows a
 * different time than the PC. Admin timers therefore count down from the moment the
 * browser received `remainingSeconds` (API load or the ActiveSessionsUpdated push), never
 * from `endTimeUtc`.
 */

/** Session from the server plus the local time its countdown reaches zero. */
export type TimedSession = GamingSession & { deadline: number };

export const liveSessionStatuses: ReadonlySet<string> = new Set(['ACTIVE', 'PAUSED']);

/** Local deadline for `remainingSeconds` received at `receivedAt`. NaN when the server sent no time. */
export function deadlineFrom(remainingSeconds: unknown, receivedAt = Date.now()) {
  return typeof remainingSeconds === 'number' && Number.isFinite(remainingSeconds)
    ? receivedAt + Math.max(0, remainingSeconds) * 1000
    : NaN;
}

/**
 * Keep the deadline already on screen when the server value only differs by network delay,
 * so the timer does not jump a second back and forth on every update.
 */
export function steadyDeadline(previous: number | undefined, next: number) {
  return previous !== undefined && Number.isFinite(previous) && Number.isFinite(next) && Math.abs(previous - next) <= 1000
    ? previous
    : next;
}

/**
 * Merge a fresh active session list from the server into the one already shown.
 * Sessions the server no longer lists (completed, expired, ended) are dropped.
 * `changed` is true when anything other than the countdown moved: a session started or
 * ended, was paused or resumed, or was extended.
 */
export function mergeActiveSessions(shown: readonly TimedSession[] | undefined, fresh: readonly GamingSession[], receivedAt = Date.now()) {
  const live = fresh.filter(session => session && liveSessionStatuses.has(session.sessionStatus));
  const byId = new Map((shown ?? []).map(session => [session.id, session]));
  let changed = !shown || shown.length !== live.length;
  const sessions: TimedSession[] = live.map(next => {
    const before = byId.get(next.id);
    const deadline = deadlineFrom(next.remainingSeconds, receivedAt);
    const sameState = !!before && before.sessionStatus === next.sessionStatus;
    if (!sameState || before.allocatedDurationMinutes !== next.allocatedDurationMinutes) changed = true;
    return { ...next, deadline: sameState ? steadyDeadline(before.deadline, deadline) : deadline };
  });
  return { sessions, changed };
}

/** Milliseconds left on a session right now: frozen while paused, counting down while active. */
export function remainingMs(session: Pick<TimedSession, 'sessionStatus' | 'remainingSeconds' | 'deadline'>, now = Date.now()) {
  if (session.sessionStatus === 'PAUSED') {
    return Number.isFinite(session.remainingSeconds) ? Math.max(0, session.remainingSeconds * 1000) : NaN;
  }
  return Number.isFinite(session.deadline) ? Math.max(0, session.deadline - now) : NaN;
}
