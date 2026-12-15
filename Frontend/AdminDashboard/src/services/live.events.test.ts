import { describe, it, expect, vi, afterEach } from "vitest";
import { seed } from "../test-fixtures/cafe";
import { QueryClient } from "@tanstack/react-query";
import type { HubConnection } from "@microsoft/signalr";
import { applyActiveSessions, applyHeartbeat, refreshEvents, subscribeToLiveUpdates, throttle } from "./live";
import { deviceOperationsKeys } from "./device-operations";
import type { Cafe } from "../types";

vi.mock("../../../src/services/api", () => ({ apiClient: { get: vi.fn() }, API_BASE: "https://test.invalid" }));

const at = "2026-12-03T06:00:00Z";
const cafe = (): Cafe => {
  const data = seed();
  data.stations = [
    { id: "pc-1", name: "Station 1", type: "PC", status: "Available", connection: { online: true, lastHeartbeat: Date.parse(at) - 10_000 } },
    { id: "pc-2", name: "Station 2", type: "PC", status: "Offline", connection: { online: false } },
  ];
  data.sessions = [
    { id: "s-1", station: "pc-1", member: "Asha", started: Date.parse(at) - 600_000, ends: Date.parse("2026-12-03T07:00:00Z"), plannedMs: 70 * 60_000, mode: "Prepaid", state: "Active", remaining: 0, amount: 0 },
    { id: "s-0", station: "pc-2", member: "Old", started: 0, ends: 0, mode: "Prepaid", state: "Ended", remaining: 0, amount: 0 },
  ] as Cafe["sessions"];
  return data;
};

describe("live events", () => {
  it("listens for payment and maintenance events", () => {
    expect(refreshEvents).toEqual(expect.arrayContaining(["PaymentConfirmed", "PaymentFailed", "RefundConfirmed", "DeviceMaintenanceChanged"]));
    expect(refreshEvents).not.toContain("HeartbeatReceived");
    expect(refreshEvents).not.toContain("ActiveSessionsUpdated");
  });

  it("patches a heartbeat into the cache without a reload", () => {
    const { cafe: next, refresh } = applyHeartbeat(cafe(), { deviceId: "pc-1", timestamp: at });
    expect(refresh).toBe(false);
    expect(next.stations[0].connection).toMatchObject({ online: true, lastHeartbeat: Date.parse(at) });
    expect(next.stations[1]).toEqual(cafe().stations[1]);
  });

  it("reloads when an offline or unknown station sends a heartbeat", () => {
    expect(applyHeartbeat(cafe(), { deviceId: "pc-2", timestamp: at }).refresh).toBe(true);
    expect(applyHeartbeat(cafe(), { deviceId: "pc-9", timestamp: at }).refresh).toBe(true);
  });

  // The browser clock (Date.now) is never compared with endTimeUtc: only remainingSeconds as received counts.
  const now = Date.parse(at);
  const same = { id: "s-1", sessionStatus: "ACTIVE", remainingSeconds: 3600, allocatedDurationMinutes: 70 };

  it("keeps the same data when the 2-second snapshot only differs by network delay", () => {
    const data = cafe();
    const result = applyActiveSessions(data, [{ ...same, remainingSeconds: 3599.6 }], now);
    expect(result.refresh).toBe(false);
    expect(result.cafe).toBe(data);
  });

  it("follows the server time, not the browser clock, when they differ", () => {
    // Browser clock 5 minutes behind the server: server says 55 min left, endTimeUtc would say 60.
    const result = applyActiveSessions(cafe(), [{ ...same, remainingSeconds: 3300 }], now);
    expect(result.refresh).toBe(false);
    expect(result.cafe.sessions[0].ends - now).toBe(3_300_000);
  });

  it("pause freezes the time, resume and extend re-anchor it at once", () => {
    const paused = applyActiveSessions(cafe(), [{ ...same, sessionStatus: "PAUSED", remainingSeconds: 1200 }], now);
    expect(paused.refresh).toBe(true);
    expect(paused.cafe.sessions[0]).toMatchObject({ state: "Paused", remaining: 1_200_000 });

    const later = now + 600_000;
    const resumed = applyActiveSessions(paused.cafe, [{ ...same, remainingSeconds: 1200 }], later);
    expect(resumed.cafe.sessions[0]).toMatchObject({ state: "Active", ends: later + 1_200_000 });

    const extended = applyActiveSessions(resumed.cafe, [{ ...same, remainingSeconds: 3000, allocatedDurationMinutes: 100 }], later);
    expect(extended.refresh).toBe(true);
    expect(extended.cafe.sessions[0]).toMatchObject({ ends: later + 3_000_000, plannedMs: 100 * 60_000 });
  });

  it("drops a session the server no longer lists and reloads on start or end", () => {
    const ended = applyActiveSessions(cafe(), [], now);
    expect(ended.refresh).toBe(true);
    expect(ended.cafe.sessions[0].state).toBe("Ended");
    expect(applyActiveSessions(cafe(), [same, { id: "s-2", sessionStatus: "ACTIVE", remainingSeconds: 60 }], now).refresh).toBe(true);
    expect(applyActiveSessions(cafe(), [{ ...same, sessionStatus: "COMPLETED" }], now).cafe.sessions[0].state).toBe("Ended");
  });
});

describe("live feed subscription", () => {
  it("one handler per event, removed on unmount, and a reconnect reloads session state", () => {
    const handlers = new Map<string, Set<unknown>>();
    const hub = {
      state: "Connected",
      on: (event: string, handler: unknown) => { handlers.set(event, (handlers.get(event) ?? new Set()).add(handler)); },
      off: (event: string, handler: unknown) => { handlers.get(event)?.delete(handler); },
    } as unknown as HubConnection;
    const cache = new QueryClient();
    const invalidate = vi.spyOn(cache, "invalidateQueries");
    let emit: (state: string) => void = () => {};
    const lifecycle = { subscribe: (listener: (state: string) => void) => { emit = listener; return () => {}; }, start: async () => {} };

    const first = subscribeToLiveUpdates(hub, cache, () => {}, lifecycle);
    first();
    const second = subscribeToLiveUpdates(hub, cache, () => {}, lifecycle);
    expect(handlers.get("ActiveSessionsUpdated")?.size).toBe(1);
    expect([...handlers.values()].every(set => set.size === 1)).toBe(true);

    emit("Reconnecting");
    emit("Connected");
    expect(invalidate).toHaveBeenCalledWith({ queryKey: ["session-manager", "active"] });
    second();
    expect([...handlers.values()].every(set => set.size === 0)).toBe(true);
  });
});

describe("throttle", () => {
  afterEach(() => vi.useRealTimers());

  it("runs once for a burst and at most once per window", () => {
    vi.useFakeTimers();
    const run = vi.fn();
    const refresh = throttle(run, 3000);
    for (let i = 0; i < 20; i++) refresh();
    vi.advanceTimersByTime(300);
    expect(run).toHaveBeenCalledTimes(1);
    refresh();
    vi.advanceTimersByTime(1000);
    expect(run).toHaveBeenCalledTimes(1);
    vi.advanceTimersByTime(2000);
    expect(run).toHaveBeenCalledTimes(2);
  });
});

describe("J01 SignalR command and device invalidation", () => {
  afterEach(() => vi.useRealTimers());

  it("invalidates command history and device inventory on CommandAcknowledged, DeviceConnected, and reconnect", async () => {
    vi.useFakeTimers();
    const handlers = new Map<string, () => void>();
    const listeners = new Set<(state: string) => void>();
    const cache = new QueryClient();
    const invalidate = vi.spyOn(cache, "invalidateQueries");
    const hub = {
      state: "Connected",
      on: (event: string, cb: () => void) => handlers.set(event, cb),
      off: vi.fn(),
      start: vi.fn().mockResolvedValue(undefined),
    } as unknown as HubConnection;

    const stop = subscribeToLiveUpdates(hub, cache, vi.fn(), {
      subscribe: listener => { listeners.add(listener); return () => listeners.delete(listener); },
      start: async () => undefined,
    });

    handlers.get("CommandAcknowledged")?.();
    vi.advanceTimersByTime(1100);
    expect(invalidate).toHaveBeenCalledWith({ queryKey: deviceOperationsKeys.history });

    handlers.get("DeviceConnected")?.();
    vi.advanceTimersByTime(1100);
    expect(invalidate).toHaveBeenCalledWith({ queryKey: deviceOperationsKeys.devices });

    invalidate.mockClear();
    listeners.forEach(l => l("Reconnecting"));
    listeners.forEach(l => l("Connected"));
    vi.advanceTimersByTime(1100);
    expect(invalidate).toHaveBeenCalledWith({ queryKey: deviceOperationsKeys.history });
    stop();
  });

  it("shows a command outcome and a new extension request without waiting for the slow page reload", () => {
    vi.useFakeTimers();
    const handlers = new Map<string, Array<() => void>>();
    const cache = new QueryClient();
    const invalidate = vi.spyOn(cache, "invalidateQueries");
    const hub = {
      state: "Connected",
      on: (event: string, cb: () => void) => handlers.set(event, [...(handlers.get(event) ?? []), cb]),
      off: vi.fn(),
      start: vi.fn().mockResolvedValue(undefined),
    } as unknown as HubConnection;
    const stop = subscribeToLiveUpdates(hub, cache, vi.fn(), { subscribe: () => () => undefined, start: async () => undefined });

    handlers.get("CommandAcknowledged")?.forEach(run => run());
    vi.advanceTimersByTime(200);
    expect(invalidate).toHaveBeenCalledWith({ queryKey: deviceOperationsKeys.history });

    handlers.get("ExtensionRequestReceived")?.forEach(run => run());
    expect(invalidate).toHaveBeenCalledWith({ queryKey: ["session-manager", "extensions"] });
    stop();
  });
});
