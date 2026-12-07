import { describe, it, expect, vi, afterEach } from "vitest";
import { seed } from "../mock-data/cafe";
import { activeSessionsChanged, applyHeartbeat, refreshEvents, throttle } from "./live";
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
    expect(activeSessionsChanged(cafe(), [{ ...same, deviceId: "pc-2" }])).toBe(true);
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
