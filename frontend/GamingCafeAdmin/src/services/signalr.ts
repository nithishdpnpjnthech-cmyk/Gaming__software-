import { routes } from './routes';
import * as signalR from '@microsoft/signalr';
import { API_BASE } from './api';

let connection: signalR.HubConnection | null = null;

export const getSignalRConnection = (): signalR.HubConnection => {
  if (!connection) {
    connection = new signalR.HubConnectionBuilder()
      .withUrl(`${API_BASE}${routes.deviceHub}`, {
        accessTokenFactory: () => localStorage.getItem('gcms_token') || '',
      })
      .withAutomaticReconnect([0, 2000, 5000, 10000])
      .configureLogging(signalR.LogLevel.Information)
      .build();
  }
  return connection;
};

export const startSignalR = async (onConnected?: () => void) => {
  const hub = getSignalRConnection();
  if (hub.state === signalR.HubConnectionState.Disconnected) {
    try {
      await hub.start();
      console.log('SignalR connected to central AgentHub');
      onConnected?.();
    } catch (err) {
      console.error('SignalR start error:', err);
    }
  }
};
