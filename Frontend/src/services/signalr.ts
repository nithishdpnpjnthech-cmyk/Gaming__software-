import { routes } from './routes';
import * as signalR from '@microsoft/signalr';
import { API_BASE } from './api';

/** Sent to the AdminDashboard group (through the notification outbox) when money moves. */
export const paymentEvents = ['PaymentConfirmed', 'PaymentFailed', 'RefundConfirmed'] as const;

let connection: signalR.HubConnection | null = null;
let starting: Promise<void> | null = null;
const listeners = new Set<(state: string) => void>();
const emit = (state: string) => listeners.forEach(listener => listener(state));
export const subscribeSignalRState = (listener: (state: string) => void) => {
  listeners.add(listener);
  return () => { listeners.delete(listener); };
};

export const getSignalRConnection = (): signalR.HubConnection => {
  if (!connection) {
    connection = new signalR.HubConnectionBuilder()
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
    connection.onreconnecting(() => emit('Reconnecting'));
    connection.onreconnected(() => emit('Connected'));
    connection.onclose(() => emit('Offline'));
  }
  return connection;
};

export const startSignalR = async (onConnected?: () => void) => {
  const hub = getSignalRConnection();
  if (hub.state === signalR.HubConnectionState.Disconnected) {
    try {
      if (!starting) starting = hub.start().finally(() => { starting = null; });
      await starting;
      emit('Connected');
      onConnected?.();
    } catch {
      emit('Offline');
      // Do not log connection errors: they may contain an access-token URL.
    }
  }
};

export const stopSignalR = async () => {
  const current = connection;
  connection = null;
  if (current) await current.stop();
};
