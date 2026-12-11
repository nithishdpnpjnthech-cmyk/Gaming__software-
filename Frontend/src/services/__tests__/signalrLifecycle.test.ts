// T07: one shared SignalR connection for the whole Admin app.
// The hub is replaced by a controllable fake so start, stop, reconnect and late events
// can be played in any order.
import { afterEach, beforeEach, describe, expect, it, vi } from 'vitest';

type Handler = (...args: unknown[]) => void;

const fake = vi.hoisted(() => {
  class FakeHub {
    state = 'Disconnected';
    keepAliveIntervalInMilliseconds = 5000;
    serverTimeoutInMilliseconds = 30000;
    startCalls = 0;
    stopCalls = 0;
    tokenFactory: (() => string) | undefined;
    reconnecting: Handler[] = [];
    reconnected: Handler[] = [];
    closed: Handler[] = [];
    private pending: { resolve: () => void; reject: (error: Error) => void }[] = [];
    stopError: Error | undefined;
    // Real SignalR may settle the cancelled start after stop() has already returned.
    lateStartFailure = false;
    start() {
      this.startCalls += 1;
      this.state = 'Connecting';
      return new Promise<void>((resolve, reject) => this.pending.push({ resolve, reject }));
    }
    async stop() {
      this.stopCalls += 1;
      const wasConnecting = this.state === 'Connecting';
      this.state = 'Disconnected';
      if (wasConnecting && !this.lateStartFailure) this.failStart(new Error('The connection was stopped during negotiation.'));
      if (this.stopError) throw this.stopError;
      this.fireClose();
    }
    succeedStart() { this.state = 'Connected'; this.pending.splice(0).forEach(p => p.resolve()); }
    failStart(error: Error) { this.state = 'Disconnected'; this.pending.splice(0).forEach(p => p.reject(error)); }
    onreconnecting(handler: Handler) { this.reconnecting.push(handler); }
    onreconnected(handler: Handler) { this.reconnected.push(handler); }
    onclose(handler: Handler) { this.closed.push(handler); }
    fireReconnecting() { this.state = 'Reconnecting'; this.reconnecting.forEach(h => h()); }
    fireReconnected() { this.state = 'Connected'; this.reconnected.forEach(h => h()); }
    fireClose() { this.state = 'Disconnected'; this.closed.forEach(h => h()); }
  }
  const created: FakeHub[] = [];
  return { FakeHub, created };
});

vi.mock('@microsoft/signalr', () => {
  class HubConnectionBuilder {
    private factory: (() => string) | undefined;
    withUrl(_url: string, options?: { accessTokenFactory?: () => string }) { this.factory = options?.accessTokenFactory; return this; }
    withAutomaticReconnect() { return this; }
    withKeepAliveInterval() { return this; }
    configureLogging() { return this; }
    build() {
      const hub = new fake.FakeHub();
      hub.tokenFactory = this.factory;
      fake.created.push(hub);
      return hub;
    }
  }
  return {
    HubConnectionBuilder,
    HubConnectionState: { Disconnected: 'Disconnected', Connecting: 'Connecting', Connected: 'Connected', Reconnecting: 'Reconnecting' },
    LogLevel: { None: 6 },
  };
});

import { getSignalRConnection, startSignalR, stopSignalR, subscribeSignalRState } from '../signalr';

const latest = () => fake.created[fake.created.length - 1];
let seen: string[];
let unsubscribe: () => void;

beforeEach(async () => {
  await stopSignalR();
  fake.created.length = 0;
  seen = [];
  unsubscribe = subscribeSignalRState(state => seen.push(state));
});
afterEach(async () => {
  unsubscribe();
  await stopSignalR();
  vi.restoreAllMocks();
});

describe('shared SignalR connection', () => {
  it('every caller gets the same connection, and it is built once', () => {
    const first = getSignalRConnection();
    const second = getSignalRConnection();
    expect(second).toBe(first);
    expect(fake.created).toHaveLength(1);
  });

  it('reads the current token each time it connects, so a refreshed token is used on reconnect', () => {
    getSignalRConnection();
    const factory = latest().tokenFactory!;
    localStorage.setItem('gcms_token', 'first');
    expect(factory()).toBe('first');
    localStorage.setItem('gcms_token', 'second');
    expect(factory()).toBe('second');
    localStorage.removeItem('gcms_token');
    expect(factory()).toBe('');
  });

  it('starts the hub once when several screens ask at the same time, and tells everyone it is connected once', async () => {
    const onConnectedA = vi.fn();
    const onConnectedB = vi.fn();
    const a = startSignalR(onConnectedA);
    const b = startSignalR(onConnectedB);
    expect(latest().startCalls).toBe(1);
    latest().succeedStart();
    await Promise.all([a, b]);
    expect(latest().startCalls).toBe(1);
    expect(seen).toEqual(['Connected']);
    expect(onConnectedA).toHaveBeenCalledTimes(1);
    expect(onConnectedB).toHaveBeenCalledTimes(1);
  });

  it('does nothing when it is already connected or reconnecting', async () => {
    const first = startSignalR();
    latest().succeedStart();
    await first;
    await startSignalR();
    latest().fireReconnecting();
    await startSignalR();
    expect(latest().startCalls).toBe(1);
  });

  it('reports a failed start as Offline without throwing or writing the error out', async () => {
    const log = vi.spyOn(console, 'error').mockImplementation(() => undefined);
    const warn = vi.spyOn(console, 'warn').mockImplementation(() => undefined);
    const attempt = startSignalR();
    latest().failStart(new Error('negotiate failed: https://host/hub?access_token=SECRET'));
    await expect(attempt).resolves.toBeUndefined();
    expect(seen).toEqual(['Offline']);
    expect(log).not.toHaveBeenCalled();
    expect(warn).not.toHaveBeenCalled();
  });

  it('can start again after a failed start', async () => {
    const attempt = startSignalR();
    latest().failStart(new Error('network'));
    await attempt;
    const retry = startSignalR();
    expect(latest().startCalls).toBe(2);
    latest().succeedStart();
    await retry;
    expect(seen).toEqual(['Offline', 'Connected']);
  });

  it('passes reconnecting, reconnected and closed on to every subscriber', async () => {
    const hub = getSignalRConnection();
    const other: string[] = [];
    const stopOther = subscribeSignalRState(state => other.push(state));
    (hub as unknown as InstanceType<typeof fake.FakeHub>).fireReconnecting();
    (hub as unknown as InstanceType<typeof fake.FakeHub>).fireReconnected();
    (hub as unknown as InstanceType<typeof fake.FakeHub>).fireClose();
    expect(seen).toEqual(['Reconnecting', 'Connected', 'Offline']);
    expect(other).toEqual(seen);
    stopOther();
  });

  it('stops delivering to a subscriber that unsubscribed', () => {
    const hub = getSignalRConnection() as unknown as InstanceType<typeof fake.FakeHub>;
    unsubscribe();
    hub.fireReconnecting();
    expect(seen).toEqual([]);
  });
});

describe('stopping and replacing the connection (sign out, sign in)', () => {
  it('stop closes the hub, reports Offline once and leaves no connection behind', async () => {
    const started = startSignalR();
    latest().succeedStart();
    await started;
    seen.length = 0;
    const old = latest();
    await stopSignalR();
    expect(old.stopCalls).toBe(1);
    expect(seen).toEqual(['Offline']);
    // The next caller gets a fresh connection, not the stopped one.
    expect(getSignalRConnection()).not.toBe(old);
  });

  it('stopping twice is harmless', async () => {
    getSignalRConnection();
    await stopSignalR();
    await expect(stopSignalR()).resolves.toBeUndefined();
  });

  it('stop never throws, even if the hub refuses to close', async () => {
    const hub = getSignalRConnection() as unknown as InstanceType<typeof fake.FakeHub>;
    hub.stopError = new Error('already closing');
    await expect(stopSignalR()).resolves.toBeUndefined();
  });

  it('a close notice from the old connection cannot mark the new connection Offline', async () => {
    const first = startSignalR();
    const old = latest();
    old.succeedStart();
    await first;
    await stopSignalR();
    // The person signs in again and a new connection comes up.
    const second = startSignalR();
    const fresh = latest();
    expect(fresh).not.toBe(old);
    fresh.succeedStart();
    await second;
    seen.length = 0;
    // The old hub reports its close late.
    old.fireClose();
    old.fireReconnecting();
    old.fireReconnected();
    expect(seen).toEqual([]);
    expect(fresh.state).toBe('Connected');
  });

  it('signing out while the connection is still starting does not block the next sign-in', async () => {
    const first = startSignalR();
    const old = latest();
    expect(old.state).toBe('Connecting');
    await stopSignalR();
    // Sign in again straight away.
    const second = startSignalR();
    const fresh = latest();
    expect(fresh).not.toBe(old);
    // The new connection must really be started, not wait for the cancelled attempt.
    expect(fresh.startCalls).toBe(1);
    fresh.succeedStart();
    await Promise.all([first, second]);
    expect(seen[seen.length - 1]).toBe('Connected');
    expect(fresh.state).toBe('Connected');
  });

  it('a cancelled start that settles after stop() returned does not block or disturb the next connection', async () => {
    const first = startSignalR();
    const old = latest();
    old.lateStartFailure = true;
    await stopSignalR();
    seen.length = 0;
    const second = startSignalR();
    const fresh = latest();
    expect(fresh).not.toBe(old);
    expect(fresh.startCalls).toBe(1);
    // Only now does the cancelled attempt report its failure.
    old.failStart(new Error('The connection was stopped during negotiation.'));
    fresh.succeedStart();
    await Promise.all([first, second]);
    expect(seen).toEqual(['Connected']);
    expect(fresh.state).toBe('Connected');
  });

  it('a cancelled start that still succeeds after stop() does not report Connected', async () => {
    const first = startSignalR();
    const old = latest();
    old.lateStartFailure = true;
    await stopSignalR();
    seen.length = 0;
    old.succeedStart();
    await first;
    expect(seen).toEqual([]);
  });

  it('a start that fails because the connection was stopped says nothing about the new connection', async () => {
    const first = startSignalR();
    await stopSignalR();
    seen.length = 0;
    const second = startSignalR();
    latest().succeedStart();
    await Promise.all([first, second]);
    expect(seen).toEqual(['Connected']);
  });
});
