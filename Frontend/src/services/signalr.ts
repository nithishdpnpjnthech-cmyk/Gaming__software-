import { routes } from './routes';
import * as signalR from '@microsoft/signalr';
import { API_BASE } from './api';

/** Sent to the AdminDashboard group (through the notification outbox) when money moves. */
export const paymentEvents = ['PaymentConfirmed', 'PaymentFailed', 'RefundConfirmed'] as const;

let connection: signalR.HubConnection | null = null;
// The attempt belongs to one connection. After sign-out and sign-in the new connection must
// never wait for, or take the failure of, an attempt made for the old one.
let starting: { hub: signalR.HubConnection; attempt: Promise<void> } | null = null;
const listeners = new Set<(state: string) => void>();
const emit = (state: string) => listeners.forEach(listener => listener(state));
export const subscribeSignalRState = (listener: (state: string) => void) => {
  listeners.add(listener);
  return () => { listeners.delete(listener); };
};

export const getSignalRConnection = (): signalR.HubConnection => {
  if (!connection) {
    const hub = new signalR.HubConnectionBuilder()
      .withUrl(`${API_BASE}${routes.deviceHub}`, {
        accessTokenFactory: () => localStorage.getItem('gcms_token') || '',
      })
      .withAutomaticReconnect([0, 2000, 5000, 10000])
      // The server drops a client that is silent for 15 s (ClientTimeoutInterval in
      // Program.cs). The browser default ping is also 15 s, so a slightly late ping
      // dropped the connection; ping every 5 s like the server's own keep-alive.
      .withKeepAliveInterval(5000)
      .configureLogging(signalR.LogLevel.None)
      .build();
    // A connection that was stopped or replaced may still report a late close or reconnect.
    // That must not change what the screens believe about the current connection.
    const report = (state: string) => { if (connection === hub) emit(state); };
    hub.onreconnecting(() => report('Reconnecting'));
    hub.onreconnected(() => report('Connected'));
    hub.onclose(() => report('Offline'));
    connection = hub;
  }
  return connection;
};

export const startSignalR = async (onConnected?: () => void) => {
  const hub = getSignalRConnection();
  // Another screen is already starting this connection: wait for it instead of starting twice.
  const inFlight = starting?.hub === hub ? starting.attempt : undefined;
  if (!inFlight && hub.state !== signalR.HubConnectionState.Disconnected) return;
  let attempt = inFlight;
  if (!attempt) {
    const started: Promise<void> = hub.start().finally(() => { if (starting?.attempt === started) starting = null; });
    starting = { hub, attempt: started };
    attempt = started;
  }
  try {
    await attempt;
    if (connection !== hub) return; // stopped or replaced while connecting
    if (!inFlight) emit('Connected');
    onConnected?.();
  } catch {
    if (connection === hub && !inFlight) emit('Offline');
    // Do not log connection errors: they may contain an access-token URL.
  }
};

export const stopSignalR = async () => {
  const hub = connection;
  connection = null;
  if (!hub) return;
  // The hub's own close notice is ignored from here on, so say it once, now.
  emit('Offline');
  try {
    await hub.stop();
  } catch {
    // Already closing or closed: signing out must not fail because of it.
  }
};
