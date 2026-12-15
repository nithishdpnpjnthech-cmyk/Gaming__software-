// T08 / J03: the Admin screens only display the server's session time.
// A small fake server owns the true remaining time. Every Admin timer is checked against it
// through the whole life of a session: start, pause, resume, extend, transfer, expiry, end,
// browser reload, lost connection and backend restart.
import { afterEach, beforeEach, describe, expect, it, vi } from "vitest";
import { QueryClient } from "@tanstack/react-query";
import type { HubConnection } from "@microsoft/signalr";
import { mergeActiveSessions, remainingMs, type TimedSession } from "../../../src/services/session-clock";
import type { GamingSession } from "../../../src/types";
import { applyActiveSessions, subscribeToLiveUpdates } from "./live";
import { seed } from "../test-fixtures/cafe";
import type { Cafe } from "../types";
import uiSource from "../../../shared-ui/src/ui.tsx?raw";
import appSource from "../App.tsx?raw";

vi.mock("../../../src/services/api", () => ({ apiClient: { get: vi.fn() }, API_BASE: "https://test.invalid" }));

const t0 = Date.parse("2026-12-11T10:00:00Z");
const SECOND = 1000;

/** The server: the only place that knows how much time is really left. */
class FakeServer {
  status: GamingSession["sessionStatus"] = "ACTIVE";
  deviceId = "pc-1";
  allocatedMinutes = 60;
  private remainingAtMs: number;
  private since: number;
  constructor(start: number, minutes = 60) {
    this.allocatedMinutes = minutes;
    this.remainingAtMs = minutes * 60 * SECOND;
    this.since = start;
  }
  remainingMs(at: number) {
    if (this.status !== "ACTIVE") return this.remainingAtMs;
    return Math.max(0, this.remainingAtMs - (at - this.since));
  }
  private settle(at: number) { this.remainingAtMs = this.remainingMs(at); this.since = at; }
  pause(at: number) { this.settle(at); this.status = "PAUSED"; }
  resume(at: number) { this.settle(at); this.status = "ACTIVE"; }
  extend(at: number, minutes: number) { this.settle(at); this.remainingAtMs += minutes * 60 * SECOND; this.allocatedMinutes += minutes; }
  transfer(to: string) { this.deviceId = to; }
  end() { this.status = "COMPLETED"; }
  /** What the 2-second push and the API both send: whole seconds, rounded down like the server. */
  snapshot(at: number): GamingSession[] {
    return [{
      id: "s-1", deviceId: this.deviceId, sessionStatus: this.status,
      remainingSeconds: Math.floor(this.remainingMs(at) / SECOND),
      allocatedDurationMinutes: this.allocatedMinutes,
      // The server's end time is wrong on purpose: the browser clock can disagree with it.
      endTimeUtc: new Date(at + 7 * 60 * SECOND).toISOString(),
    } as GamingSession];
  }
}

/** Browser view: the last merged list plus what each screen would display at a given moment. */
class Browser {
  shown: TimedSession[] | undefined;
  changed = false;
  receive(server: FakeServer, at: number, delayMs = 0) {
    // The snapshot was taken at `at` and reaches the browser `delayMs` later.
    const result = mergeActiveSessions(this.shown, server.snapshot(at), at + delayMs);
    this.shown = result.sessions;
    this.changed = result.changed;
  }
  seconds(at: number) {
    const session = this.shown?.[0];
    return session ? Math.ceil(remainingMs(session, at) / SECOND) : undefined;
  }
}

/** Compare what the screen shows with the server's own count. A second of rounding is allowed. */
function expectInSync(browser: Browser, server: FakeServer, at: number) {
  const shown = browser.seconds(at);
  expect(shown, "session is shown").toBeDefined();
  expect(Math.abs((shown as number) - server.remainingMs(at) / SECOND)).toBeLessThanOrEqual(2);
}

describe("session manager timers follow the server", () => {
  it("stays within two seconds of the server for a whole hour of pushes with network jitter", () => {
    const server = new FakeServer(t0);
    const browser = new Browser();
    browser.receive(server, t0, 40);
    // Pushes every 2 s with 0..300 ms delay; the screen is read every second between them.
    for (let at = t0; at <= t0 + 3600 * SECOND; at += 2 * SECOND) {
      browser.receive(server, at, (at / SECOND * 97) % 300);
      expectInSync(browser, server, at + 500);
      expectInSync(browser, server, at + 1500);
    }
    // One second after the end the screen reads zero, whatever the jitter of the last push.
    expect(browser.seconds(t0 + 3601 * SECOND)).toBe(0);
  });

  it("pause freezes the time however long it stays paused, and resume continues from the frozen value", () => {
    const server = new FakeServer(t0);
    const browser = new Browser();
    browser.receive(server, t0);
    server.pause(t0 + 600 * SECOND);
    browser.receive(server, t0 + 600 * SECOND);
    expect(browser.changed).toBe(true);
    const frozen = browser.seconds(t0 + 600 * SECOND);
    expect(frozen).toBe(3000);
    // An hour later it is still the same.
    expect(browser.seconds(t0 + 4200 * SECOND)).toBe(3000);
    server.resume(t0 + 4200 * SECOND);
    browser.receive(server, t0 + 4200 * SECOND);
    expect(browser.changed).toBe(true);
    expect(browser.seconds(t0 + 4200 * SECOND)).toBe(3000);
    expect(browser.seconds(t0 + 4260 * SECOND)).toBe(2940);
  });

  it("extend adds exactly the extended time and is reported as a change", () => {
    const server = new FakeServer(t0);
    const browser = new Browser();
    browser.receive(server, t0);
    server.extend(t0 + 1800 * SECOND, 30);
    browser.receive(server, t0 + 1800 * SECOND);
    expect(browser.changed).toBe(true);
    expect(browser.seconds(t0 + 1800 * SECOND)).toBe(1800 + 1800);
    expect(browser.shown?.[0].allocatedDurationMinutes).toBe(90);
  });

  it("extending a paused session changes the frozen value and nothing else", () => {
    const server = new FakeServer(t0);
    const browser = new Browser();
    browser.receive(server, t0);
    server.pause(t0 + 3000 * SECOND);
    browser.receive(server, t0 + 3000 * SECOND);
    server.extend(t0 + 3100 * SECOND, 15);
    browser.receive(server, t0 + 3100 * SECOND);
    expect(browser.changed).toBe(true);
    expect(browser.shown?.[0].sessionStatus).toBe("PAUSED");
    expect(browser.seconds(t0 + 9000 * SECOND)).toBe(600 + 900);
  });

  it("a transfer keeps the same session and the same remaining time on the new PC", () => {
    const server = new FakeServer(t0);
    const browser = new Browser();
    browser.receive(server, t0);
    const before = browser.shown?.[0].deadline;
    server.transfer("pc-2");
    browser.receive(server, t0 + 2 * SECOND);
    expect(browser.shown).toHaveLength(1);
    expect(browser.shown?.[0].deviceId).toBe("pc-2");
    expect(browser.shown?.[0].deadline).toBe(before);
    expectInSync(browser, server, t0 + 3 * SECOND);
  });

  it("at expiry the screen shows zero, never a negative time, and does not end the session itself", () => {
    const server = new FakeServer(t0, 1);
    const browser = new Browser();
    browser.receive(server, t0);
    // The server has not yet marked the session finished (its sweep runs a moment later).
    expect(browser.seconds(t0 + 60 * SECOND)).toBe(0);
    expect(browser.seconds(t0 + 600 * SECOND)).toBe(0);
    expect(browser.shown).toHaveLength(1);
    expect(browser.shown?.[0].sessionStatus).toBe("ACTIVE");
    // Only the server's own end removes it.
    server.end();
    browser.receive(server, t0 + 62 * SECOND);
    expect(browser.shown).toEqual([]);
    expect(browser.changed).toBe(true);
  });

  it("a session the server ended disappears at once, also when it ended while the browser was not listening", () => {
    const server = new FakeServer(t0);
    const browser = new Browser();
    browser.receive(server, t0);
    server.end();
    browser.receive(server, t0 + 3600 * SECOND);
    expect(browser.shown).toEqual([]);
  });

  it("a browser reload shows the same time as before the reload", () => {
    const server = new FakeServer(t0);
    const before = new Browser();
    before.receive(server, t0);
    const at = t0 + 1234 * SECOND;
    before.receive(server, at);
    const reloaded = new Browser();
    reloaded.receive(server, at + 700, 0);
    expect(Math.abs((reloaded.seconds(at + 1000) as number) - (before.seconds(at + 1000) as number))).toBeLessThanOrEqual(2);
    expectInSync(reloaded, server, at + 1000);
  });

  it("after a lost connection the server's value wins, even if the local countdown went on", () => {
    const server = new FakeServer(t0);
    const browser = new Browser();
    browser.receive(server, t0);
    // The connection is lost; the screen keeps counting from its last deadline for 90 s.
    const outage = t0 + 90 * SECOND;
    expect(browser.seconds(outage)).toBe(3510);
    // Meanwhile the operator paused it from another screen, then the connection returns.
    server.pause(t0 + 30 * SECOND);
    browser.receive(server, outage);
    expect(browser.changed).toBe(true);
    expect(browser.shown?.[0].sessionStatus).toBe("PAUSED");
    expect(browser.seconds(outage + 3600 * SECOND)).toBe(3570);
  });

  it("after a backend restart a session the server no longer has is dropped and one it recovered is re-anchored", () => {
    const server = new FakeServer(t0);
    const browser = new Browser();
    browser.receive(server, t0);
    // The backend was down for five minutes. The recovered session is 2 minutes behind what
    // the screen counted, because the server only counted time it knew was running.
    const restarted = new FakeServer(t0, 60);
    restarted.pause(t0 + 1);
    restarted.resume(t0 + 5 * 60 * SECOND);
    const lateReceive = t0 + 5 * 60 * SECOND + 3 * SECOND;
    browser.receive(restarted, lateReceive);
    expect(browser.changed).toBe(false); // same status and length, so no reload needed
    expectInSync(browser, restarted, lateReceive + SECOND);
    // And an empty list after restart clears the screen.
    browser.receive({ ...restarted, snapshot: () => [] } as unknown as FakeServer, lateReceive + 2 * SECOND);
    expect(browser.shown).toEqual([]);
  });

  it("an out-of-date snapshot is flagged as a change so the authoritative state is reloaded, and the next snapshot corrects it", () => {
    const server = new FakeServer(t0);
    const browser = new Browser();
    browser.receive(server, t0);
    const staleAt = t0 + 100 * SECOND;
    const stale = server.snapshot(staleAt); // taken before the pause
    server.pause(staleAt + 500);
    browser.receive(server, staleAt + 500);
    expect(browser.shown?.[0].sessionStatus).toBe("PAUSED");
    // The old push reaches the browser after the pause was applied.
    const merged = mergeActiveSessions(browser.shown, stale, staleAt + 900);
    expect(merged.changed).toBe(true); // the page reloads from the API on this signal
    browser.shown = merged.sessions;
    // The next regular push puts the truth back.
    browser.receive(server, staleAt + 2500);
    expect(browser.shown?.[0].sessionStatus).toBe("PAUSED");
    expect(Math.abs((browser.seconds(staleAt + 99999) as number) - server.remainingMs(staleAt + 2500) / SECOND)).toBeLessThanOrEqual(1);
  });
});

const cafeWith = (endsAt: number): Cafe => {
  const data = seed();
  data.stations = [{ id: "pc-1", name: "Station 1", type: "PC", status: "In Use", connection: { online: true } }] as Cafe["stations"];
  data.sessions = [{
    id: "s-1", station: "pc-1", member: "Asha", started: t0, ends: endsAt, plannedMs: 60 * 60_000,
    mode: "Prepaid", state: "Active", remaining: 0, amount: 0,
  }] as Cafe["sessions"];
  return data;
};

describe("floor and overview timers follow the same push", () => {
  const activeEvent = (patch: Record<string, unknown> = {}) => ({ id: "s-1", sessionStatus: "ACTIVE", remainingSeconds: 3000, allocatedDurationMinutes: 60, ...patch });

  it("the shown end time is re-anchored to the server's remaining time, not to the browser clock", () => {
    const wrongEnd = t0 + 99 * 60_000; // browser's own idea of the end is far off
    const { cafe } = applyActiveSessions(cafeWith(wrongEnd), [activeEvent()], t0);
    expect(cafe.sessions[0].ends).toBe(t0 + 3000 * SECOND);
  });

  it("pause, resume and extend change the floor right away and ask for a reload", () => {
    let cafe = cafeWith(t0 + 3000 * SECOND);
    const paused = applyActiveSessions(cafe, [activeEvent({ sessionStatus: "PAUSED", remainingSeconds: 2900 })], t0 + 100 * SECOND);
    expect(paused.refresh).toBe(true);
    expect(paused.cafe.sessions[0]).toMatchObject({ state: "Paused", remaining: 2900 * SECOND });
    cafe = paused.cafe;
    const resumed = applyActiveSessions(cafe, [activeEvent({ remainingSeconds: 2900 })], t0 + 700 * SECOND);
    expect(resumed.cafe.sessions[0]).toMatchObject({ state: "Active", ends: t0 + 700 * SECOND + 2900 * SECOND });
    const extended = applyActiveSessions(resumed.cafe, [activeEvent({ remainingSeconds: 4700, allocatedDurationMinutes: 90 })], t0 + 700 * SECOND);
    expect(extended.cafe.sessions[0]).toMatchObject({ ends: t0 + 700 * SECOND + 4700 * SECOND, plannedMs: 90 * 60_000 });
  });

  it("a session missing from the push is shown as ended and removed from the live count", () => {
    const { cafe, refresh } = applyActiveSessions(cafeWith(t0 + 3000 * SECOND), [], t0 + 10 * SECOND);
    expect(refresh).toBe(true);
    expect(cafe.sessions[0].state).toBe("Ended");
    expect(cafe.sessions[0].remaining).toBe(0);
  });

  it("a push without a usable time leaves the shown time alone instead of inventing one", () => {
    const before = cafeWith(t0 + 3000 * SECOND);
    const { cafe } = applyActiveSessions(before, [activeEvent({ remainingSeconds: undefined })], t0 + SECOND);
    expect(cafe.sessions[0].ends).toBe(before.sessions[0].ends);
  });
});

describe("live feed: realtime events and reconnects", () => {
  beforeEach(() => { vi.useFakeTimers(); vi.setSystemTime(t0); });
  afterEach(() => { vi.useRealTimers(); });

  function feed() {
    const handlers = new Map<string, (arg?: unknown) => void>();
    const hub = {
      state: "Connected",
      on: (event: string, handler: (arg?: unknown) => void) => { handlers.set(event, handler); },
      off: (event: string, handler: unknown) => { if (handlers.get(event) === handler) handlers.delete(event); },
    } as unknown as HubConnection;
    const cache = new QueryClient();
    cache.setQueryData(["cafe", "branch"], cafeWith(t0 + 3000 * SECOND));
    const invalidated: unknown[] = [];
    vi.spyOn(cache, "invalidateQueries").mockImplementation(async (filters) => { invalidated.push(filters?.queryKey); });
    let announce: (state: string) => void = () => undefined;
    const lifecycle = { subscribe: (listener: (state: string) => void) => { announce = listener; return () => undefined; }, start: async () => undefined };
    const stop = subscribeToLiveUpdates(hub, cache, () => undefined, lifecycle);
    const shown = () => (cache.getQueryData(["cafe", "branch"]) as Cafe).sessions[0];
    return { handlers, cache, stop, announce: (state: string) => announce(state), invalidated, shown };
  }

  it("applies a push to the shown session and nothing else", () => {
    const { handlers, shown, stop } = feed();
    handlers.get("ActiveSessionsUpdated")!([{ id: "s-1", sessionStatus: "PAUSED", remainingSeconds: 1200, allocatedDurationMinutes: 60 }]);
    expect(shown()).toMatchObject({ state: "Paused", remaining: 1200 * SECOND });
    stop();
  });

  it("ignores a push that arrives after the screen was closed", () => {
    const { handlers, shown, stop } = feed();
    const push = handlers.get("ActiveSessionsUpdated")!;
    stop();
    push([{ id: "s-1", sessionStatus: "PAUSED", remainingSeconds: 1, allocatedDurationMinutes: 60 }]);
    expect(shown().state).toBe("Active");
  });

  it("a reconnect reloads sessions and the floor from the server instead of trusting what was counted offline", async () => {
    const { announce, invalidated, stop } = feed();
    announce("Reconnecting");
    invalidated.length = 0;
    announce("Connected");
    await vi.advanceTimersByTimeAsync(1500);
    expect(invalidated).toContainEqual(["session-manager", "active"]);
    expect(invalidated).toContainEqual(["cafe"]);
    stop();
  });

  it("the first connect and every later reconnect each reload the live session list", () => {
    const { announce, invalidated, stop } = feed();
    for (let round = 0; round < 3; round += 1) {
      invalidated.length = 0;
      announce("Offline");
      announce("Connected");
      expect(invalidated).toContainEqual(["session-manager", "active"]);
    }
    stop();
  });
});

describe("no timer in the Admin app grants, extends or ends time on its own", () => {
  it("the shared timer display only reads the clock", () => {
    const timer = uiSource.slice(uiSource.indexOf("export function SessionTimer"), uiSource.indexOf("export function EmptyState"));
    expect(timer.length).toBeGreaterThan(100);
    expect(timer).not.toMatch(/apiClient|axios|fetch\(|\.post\(|\.put\(|\.patch\(|setInterval|setTimeout/);
  });

  it("the five-minute warning only notifies and offers buttons; it calls no server action by itself", () => {
    const warning = appSource.slice(appSource.indexOf("function Expiration"), appSource.indexOf("function Dashboard"));
    expect(warning.length).toBeGreaterThan(500);
    expect(warning).not.toMatch(/apiClient|axios|fetch\(|endSession\(|extendSession\(|pauseSession\(|resumeSession\(/);
    // The only automatic effect is a toast.
    expect(warning).toMatch(/notify\(/);
  });
});
