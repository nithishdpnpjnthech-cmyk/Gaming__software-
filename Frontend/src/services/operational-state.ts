import { useQuery } from '@tanstack/react-query';
import { apiClient } from './api';
import { readApiError } from './api-error';
import { commands } from './commands';
import { devices } from './devices';
import type { GamingSession } from '../types';

const powerCommands = new Set(['RESTART', 'SHUTDOWN', 'SLEEP', 'HIBERNATE']);
const unresolvedPowerStatuses = new Set(['PENDING', 'DISPATCHED', 'ACKNOWLEDGED', 'SCHEDULED']);
const stateLimit = 100;
const stateQueryOptions = {
  staleTime: 12_000,
  refetchInterval: 6000,
  refetchOnMount: 'always' as const,
  retry: false,
};

export const isDisruptivePowerCommand = (type: string) => powerCommands.has(type);

async function readSessions(path: string, params?: { status: string; limit: number }) {
  const { data } = params ? await apiClient.get<GamingSession[]>(path, { params }) : await apiClient.get<GamingSession[]>(path);
  if (!Array.isArray(data) || data.some(session => !session || typeof session.deviceId !== 'string' || typeof session.sessionStatus !== 'string')) {
    throw new Error('The server returned incomplete session state.');
  }
  return data;
}

export const readActiveSessions = () => readSessions('/sessions/active');

export function usePowerSessionState(enabled: boolean) {
  return useQuery({
    ...stateQueryOptions,
    queryKey: ['power-session-state'],
    enabled,
    queryFn: async () => {
      const [active, created] = await Promise.all([
        readActiveSessions(),
        readSessions('/sessions', { status: 'CREATED', limit: stateLimit }),
      ]);
      return { sessions: [...active, ...created], complete: created.length < stateLimit };
    },
  });
}

export function powerSessionRestriction(state: { sessions: GamingSession[]; complete: boolean }, targets: { id: string; displayName: string }[]) {
  for (const device of targets) {
    const session = state.sessions.find(row => row.deviceId === device.id && ['CREATED', 'ACTIVE', 'PAUSED'].includes(row.sessionStatus));
    if (session) return `${device.displayName || device.id} has a ${session.sessionStatus} session. Wait for it to clear before sending a power command.`;
  }
  return state.complete ? null : 'The reserved session list reached its result limit. Power command eligibility could not be verified.';
}

export function useStartSessionCheck(deviceId: string) {
  const query = useQuery({
    ...stateQueryOptions,
    queryKey: ['start-session-check', deviceId],
    enabled: !!deviceId,
    queryFn: async () => {
      const [device, active, history, stationsRes] = await Promise.all([
        devices.get(deviceId),
        readActiveSessions(),
        commands.history(deviceId, stateLimit),
        apiClient.get<Array<{ id: string; deviceId: string | null; isActive: boolean }>>('/stations').catch(() => ({ data: null })),
      ]);
      if (device?.id !== deviceId || typeof device.isOnline !== 'boolean' || typeof device.isMaintenance !== 'boolean' ||
        typeof device.registrationStatus !== 'string' || !Array.isArray(history) || history.some(command =>
          !command || command.deviceId !== deviceId || typeof command.commandType !== 'string' || typeof command.commandStatus !== 'string')) {
        throw new Error('The server returned incomplete device or command state.');
      }
      if (device.registrationStatus !== 'APPROVED' || !device.isOnline || device.isMaintenance) {
        return 'Start requires an approved, online station that is out of maintenance.';
      }
      if (Array.isArray(stationsRes.data) && stationsRes.data.length > 0 &&
        !stationsRes.data.some(s => s && s.isActive && s.deviceId === deviceId)) {
        return 'This approved PC is not assigned to an active station. Assign it to a station in Devices before starting a session.';
      }
      if (active.some(session => session.deviceId === deviceId)) return 'This station already has an active or paused session.';
      const pending = history.find(command => isDisruptivePowerCommand(command.commandType) &&
        (unresolvedPowerStatuses.has(command.commandStatus) ||
          (command.commandStatus === 'UNKNOWN' && (!command.expiresAt || Date.parse(command.expiresAt) > Date.now()))));
      if (pending) {
        return pending.commandStatus === 'UNKNOWN'
          ? `A recent ${pending.commandType} command has an unconfirmed (UNKNOWN) outcome. Wait for expiry or run Refresh status in Remote Commands if the PC is awake.`
          : `A ${pending.commandType} command is ${pending.commandStatus}. Wait for the server to report its outcome before starting.`;
      }
      // A full result can hide older reservations because this endpoint has no cursor or status filter.
      if (history.length >= stateLimit) return 'Command history reached its result limit. Start eligibility could not be verified.';
      return null;
    },
  });
  const reason = query.isError ? `Start eligibility could not be verified. ${readApiError(query.error).message}`
    : !query.isSuccess || !query.isFetchedAfterMount || query.isStale ? 'Checking device, session, and power command state before starting.'
    : query.data;

  return {
    reason,
    refreshing: query.isFetching,
    refresh: query.refetch,
    async verify() {
      const latest = await query.refetch({ throwOnError: true });
      if (latest.data !== null) throw new Error(latest.data ?? 'Start eligibility could not be verified.');
    },
  };
}
