import { describe, it, expect, vi, afterEach } from "vitest";
import { QueryClient } from "@tanstack/react-query";
import type { HubConnection } from "@microsoft/signalr";
import { seed } from "../mock-data/cafe";
import { activeSessionsChanged, applyHeartbeat, refreshEvents, subscribeToLiveUpdates, throttle } from "./live";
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
    { id: "s-1", station: "pc-1", member: "Asha", started: Date.parse(at) - 600_000, ends: Date.parse("2026-12-03T07:00:00Z"), mode: "Prepaid", state: "Active", remaining: 0, amount: 0 },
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

  it("ignores the repeated 2-second session snapshot when nothing changed", () => {
    expect(activeSessionsChanged(cafe(), [{ id: "s-1", sessionStatus: "ACTIVE", endTimeUtc: "2026-12-03T07:00:00Z" }])).toBe(false);
  });

  it("reloads when a session starts, ends, pauses or is extended", () => {
    const same = { id: "s-1", sessionStatus: "ACTIVE", endTimeUtc: "2026-12-03T07:00:00Z" };
    expect(activeSessionsChanged(cafe(), [same, { id: "s-2", sessionStatus: "ACTIVE" }])).toBe(true);
    expect(activeSessionsChanged(cafe(), [])).toBe(true);
    expect(activeSessionsChanged(cafe(), [{ ...same, sessionStatus: "PAUSED" }])).toBe(true);
    expect(activeSessionsChanged(cafe(), [{ ...same, endTimeUtc: "2026-12-03T07:30:00Z" }])).toBe(true);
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
});
