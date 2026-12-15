import { describe, it, expect, vi } from "vitest";
import { seed } from "../test-fixtures/cafe";
import { loadLiveCafe } from "./live";
import { apiClient } from "../../../src/services/api";

vi.mock("../../../src/services/api", () => ({ apiClient: { get: vi.fn() }, API_BASE: "https://test.invalid" }));

describe("live floor mapping", () => {
  it("uses only the active endpoint for membership and keeps terminal history terminal", async () => {
    const current = { id: "s-1", deviceId: "pc-1", customerName: "Guest", sessionStatus: "ACTIVE",
      createdAt: "2026-12-07T09:00:00Z", endTimeUtc: "2026-12-07T10:00:00Z", remainingSeconds: 60, totalAmount: 100 };
    const terminal = { ...current, sessionStatus: "COMPLETED", remainingSeconds: 0 };
    let history = [current];
    let active = [current, current];
    vi.mocked(apiClient.get).mockImplementation(async (path: string) => ({
      data: path === "/sessions" ? history : path === "/sessions/active" ? active : path === "/dashboard" ? {} : [],
    }) as never);

    expect((await loadLiveCafe(seed())).sessions).toMatchObject([{ id: "s-1", station: "pc-1", state: "Active" }]);
    active = [{ ...current, deviceId: "pc-2", sessionStatus: "PAUSED", remainingSeconds: 50 }];
    expect((await loadLiveCafe(seed())).sessions).toMatchObject([{ id: "s-1", station: "pc-2", state: "Paused", remaining: 50_000 }]);
    active = [];
    expect((await loadLiveCafe(seed())).sessions).toEqual([]);
    history = [terminal];
    active = [current];
    expect((await loadLiveCafe(seed())).sessions).toMatchObject([{ id: "s-1", state: "Ended", remaining: 0 }]);
  });

  it("does not expose locally seeded games, bookings and notices as live server data", async () => {
    vi.mocked(apiClient.get).mockImplementation(async (path: string) => ({ data: path === "/dashboard" ? {} : [] }) as never);
    const local = seed();
    expect(local.games.length).toBeGreaterThan(0);
    expect(local.notices.length).toBeGreaterThan(0);
    const live = await loadLiveCafe(local);
    expect(live.games).toEqual([]);
    expect(live.gamesUnavailable).toBe(false);
    expect(live.notices).toEqual([]);
    expect(live.bookings).toEqual([]);
    expect(live.bookingsUnavailable).toBe(false);
    expect(live.menu).toEqual([]);
    expect(live.invoices).toEqual([]);
    expect(live.orders).toEqual([]);
    expect(live.settings.business).not.toBe(local.settings.business);
    expect(local.games.length).toBeGreaterThan(0);
  });

  it("maps real games and bookings into the live dashboard instead of hiding available module data", async () => {
    vi.mocked(apiClient.get).mockImplementation(async (path: string) => ({ data:
      path === "/dashboard" ? {} : path === "/games" ? [{
        id: "game-1", title: "Valorant", category: "FPS", publisher: "Riot", isAvailable: true,
      }] : path === "/bookings" ? [{
        id: "booking-1", customerId: "customer-1", customer: { name: "Asha" }, deviceId: "pc-1",
        startTimeUtc: "2026-12-03T09:30:00Z", durationMinutes: 90, status: "CONFIRMED",
      }] : [],
    }) as never);

    const live = await loadLiveCafe(seed());
    const bookingStart = new Date("2026-12-03T09:30:00Z");
    const localTime = `${String(bookingStart.getHours()).padStart(2, "0")}:${String(bookingStart.getMinutes()).padStart(2, "0")}:${String(bookingStart.getSeconds()).padStart(2, "0")}`;
    expect(live.games).toEqual([{
      id: "game-1", name: "Valorant", category: "FPS", platform: "Riot", status: "Available", color: "#f43f5e",
    }]);
    expect(live.gamesUnavailable).toBe(false);
    expect(live.bookings).toEqual([{
      id: "booking-1", station: "pc-1", member: "Asha", date: "2026-12-03", time: localTime, hours: 1.5, state: "Confirmed",
    }]);
    expect(live.bookingsUnavailable).toBe(false);
  });

  it("distinguishes an unavailable optional module request from a real empty list", async () => {
    vi.mocked(apiClient.get).mockImplementation(async (path: string) => {
      if (path === "/games" || path === "/bookings") throw new Error("unavailable");
      return { data: path === "/dashboard" ? {} : [] } as never;
    });

    const live = await loadLiveCafe(seed());
    expect(live.games).toEqual([]);
    expect(live.gamesUnavailable).toBe(true);
    expect(live.bookings).toEqual([]);
    expect(live.bookingsUnavailable).toBe(true);
  });
  it("adds real approved stations to the layout and respects maintenance", async () => {
    vi.mocked(apiClient.get).mockImplementation(async (path: string) => ({ data: path === "/devices" ? [
      { id: "pc-1", displayName: "Station 1", registrationStatus: "APPROVED", isOnline: true, isMaintenance: true },
      { id: "pc-2", displayName: "Station 2", registrationStatus: "APPROVED", isOnline: true },
      { id: "pc-3", registrationStatus: "PENDING", isOnline: true },
    ] : path === "/dashboard" ? {} : [] }) as never);
    const result = await loadLiveCafe(seed());
    expect(result.stations.map(station => station.id)).toEqual(["pc-1", "pc-2"]);
    expect(result.stations[0].status).toBe("Maintenance");
    const seats = result.floorLayout!.flatMap(zone => zone.rows.flatMap(row => row.seats));
    expect(seats).toContain("pc-1");
    expect(seats).toContain("pc-2");
    expect(seats).not.toContain("pc-3");
  });

  it("does not offer a session on a PC the server is holding for a power command", async () => {
    vi.mocked(apiClient.get).mockImplementation(async (path: string) => ({ data: path === "/devices" ? [
      { id: "pc-1", displayName: "Station 1", registrationStatus: "APPROVED", isOnline: true, heldByCommand: "RESTART" },
      { id: "pc-2", displayName: "Station 2", registrationStatus: "APPROVED", isOnline: true, heldByCommand: null },
    ] : path === "/dashboard" ? {} : [] }) as never);
    const [held, free] = (await loadLiveCafe(seed())).stations;
    expect(held).toMatchObject({ status: "Reserved", heldByCommand: "RESTART" });
    expect(free.status).toBe("Available");
  });

  it("carries an administrator lock onto the station", async () => {
    vi.mocked(apiClient.get).mockImplementation(async (path: string) => ({ data: path === "/devices" ? [
      { id: "pc-1", displayName: "Station 1", registrationStatus: "APPROVED", isOnline: true, adminLocked: true },
    ] : path === "/dashboard" ? {} : [] }) as never);
    const [station] = (await loadLiveCafe(seed())).stations;
    expect(station).toMatchObject({ status: "Available", adminLocked: true });
  });

  it("carries heartbeat and connection information onto each station", async () => {
    vi.mocked(apiClient.get).mockImplementation(async (path: string) => ({ data: path === "/devices" ? [
      { id: "pc-1", displayName: "Station 1", registrationStatus: "APPROVED", isOnline: true, agentVersion: "1.4.2",
        status: { lastSeenAt: "2026-12-03T06:00:05Z", lastIpAddress: "192.168.1.21", reportedPowerState: "ON", lastStatusChangeAt: "2026-12-03T04:30:00Z" } },
      { id: "pc-2", displayName: "Station 2", registrationStatus: "APPROVED", isOnline: false },
    ] : path === "/dashboard" ? {} : [] }) as never);
    const [connected, never] = (await loadLiveCafe(seed())).stations;
    expect(connected.connection).toEqual({
      online: true,
      lastHeartbeat: Date.parse("2026-12-03T06:00:05Z"),
      ipAddress: "192.168.1.21",
      powerState: "ON",
      powerStateSince: Date.parse("2026-12-03T04:30:00Z"),
      agentVersion: "1.4.2",
    });
    expect(connected.status).toBe("Available");
    expect(never.connection).toEqual({ online: false, lastHeartbeat: undefined, ipAddress: undefined, powerState: undefined, powerStateSince: undefined, agentVersion: undefined });
    expect(never.status).toBe("Offline");
  });

  it("uses the linked station's name, shows every PC as a PC, and falls back to the device without one", async () => {
    vi.mocked(apiClient.get).mockImplementation(async (path: string) => ({ data: path === "/devices" ? [
      { id: "pc-1", displayName: "SIM-PC-01", registrationStatus: "APPROVED", isOnline: true },
      { id: "pc-2", displayName: "Console box", registrationStatus: "APPROVED", isOnline: true },
      { id: "pc-3", deviceCode: "DEV-3", registrationStatus: "APPROVED", isOnline: false },
    ] : path === "/stations" ? [
      { id: "st-1", deviceId: "pc-1", code: "PC-01", displayName: "Front row 1", stationType: "PC_HIGH_END", isActive: true },
      { id: "st-2", deviceId: "pc-2", code: "PS-01", displayName: "PS5 lounge", stationType: "PS5", isActive: true },
      { id: "st-3", deviceId: "pc-3", code: "OLD", displayName: "Retired", stationType: "VIP", isActive: false },
    ] : path === "/dashboard" ? {} : [] }) as never);
    const stations = (await loadLiveCafe(seed())).stations;
    expect(stations.map(s => [s.name, s.type])).toEqual([
      ["Front row 1", "PC"],
      // An old PS5 station row stays in the database but the agent device is still a Windows PC.
      ["PS5 lounge", "PC"],
      ["DEV-3", "PC"],
    ]);
  });

  it("still loads the floor when the stations API is unavailable", async () => {
    vi.mocked(apiClient.get).mockImplementation(async (path: string) => {
      if (path === "/stations") throw new Error("404");
      return { data: path === "/devices"
        ? [{ id: "pc-1", displayName: "Station 1", registrationStatus: "APPROVED", isOnline: true }]
        : path === "/dashboard" ? {} : [] } as never;
    });
    expect((await loadLiveCafe(seed())).stations.map(s => s.name)).toEqual(["Station 1"]);
  });

  it("knows whether the GST rate is set, and stays unknown if settings can't be read", async () => {
    const respond = (settings: unknown) => vi.mocked(apiClient.get).mockImplementation(async (path: string) => {
      if (path === "/settings") { if (settings instanceof Error) throw settings; return { data: settings } as never; }
      return { data: path === "/dashboard" ? {} : [] } as never;
    });
    respond({ "billing.tax_percent": "18" });
    expect((await loadLiveCafe(seed())).taxRateSet).toBe(true);
    respond({ heartbeat_interval_seconds: "5" });
    expect((await loadLiveCafe(seed())).taxRateSet).toBe(false);
    respond(new Error("403"));
    const result = await loadLiveCafe(seed());
    expect(result.taxRateSet).toBeUndefined();
    expect(result.liveSummary).toBeDefined();
  });
});
