import { describe, expect, it } from 'vitest';
import { getSignalRConnection, stopSignalR } from '../signalr';

// Server: ClientTimeoutInterval = 15 s, KeepAliveInterval = 5 s (backend Program.cs).
const SERVER_CLIENT_TIMEOUT_MS = 15_000;

describe('admin SignalR connection', () => {
  it('pings well inside the server client timeout, so a late ping cannot drop it', async () => {
    const hub = getSignalRConnection();
    expect(hub.keepAliveIntervalInMilliseconds).toBeLessThanOrEqual(SERVER_CLIENT_TIMEOUT_MS / 2);
    expect(hub.serverTimeoutInMilliseconds).toBeGreaterThan(hub.keepAliveIntervalInMilliseconds);
    await stopSignalR();
  });
});
