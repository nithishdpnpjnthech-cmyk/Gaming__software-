import { describe, it, expect, beforeEach } from "vitest";
import { render, screen } from "@testing-library/react";
import { MemoryRouter } from "react-router-dom";
import { seed } from "../../../test-fixtures/cafe";
import { BookingsToday, liveAttention, NeedsAttention } from "./OverviewWidgets";
import { useAuth } from "../../../../../shared-ui/src/store";
import type { Cafe } from "../../../types";

const now = new Date("2026-12-03T12:00:00Z");
const hoursAgo = (h: number) => new Date(now.getTime() - h * 3_600_000).toISOString();
const live = (overrides: Partial<NonNullable<Cafe["liveSummary"]>> = {}): Cafe => {
  const data = seed();
  data.stations = [
    { id: "pc-1", name: "Station 1", type: "PC", status: "Available" },
    { id: "pc-2", name: "Station 2", type: "PC", status: "Maintenance" },
  ];
  data.liveSummary = {
    totalDevices: 5, onlineDevices: 2, offlineDevices: 3, pendingApprovals: 1, activeSessions: 0, devices: [],
    recentSecurityEvents: [
      { id: 1, eventType: "LOGIN", outcome: "FAILURE", occurredAt: hoursAgo(1) },
      { id: 2, eventType: "DEVICE_AUTH", outcome: "DENIED", occurredAt: hoursAgo(5) },
      { id: 3, eventType: "LOGIN", outcome: "SUCCESS", occurredAt: hoursAgo(1) },
      { id: 4, eventType: "LOGIN", outcome: "FAILURE", occurredAt: hoursAgo(30) },
    ],
    ...overrides,
  };
  return data;
};

describe("liveAttention", () => {
  it("lists approvals, offline PCs, maintenance and recent security failures with links", () => {
    expect(liveAttention(live(), now, "Owner")).toEqual([
      { label: "Devices awaiting approval", path: "/devices", total: 1 },
      { label: "Offline PCs", path: "/floor", total: 3 },
      { label: "Stations in maintenance", path: "/floor", total: 1 },
      { label: "Security failures (24 h)", path: "/security-events", total: 2 },
    ]);
  });

  it("warns everyone when the GST rate is not set, and only then", () => {
    const missing = { ...live(), taxRateSet: false };
    expect(liveAttention(missing, now, "Cashier")[0]).toEqual({ label: "GST rate not set: sessions can't start", path: "/settings", total: 1 });
    expect(liveAttention({ ...live(), taxRateSet: true }, now, "Owner").map(i => i.path)).not.toContain("/settings");
    expect(liveAttention({ ...live(), taxRateSet: undefined }, now, "Owner").map(i => i.path)).not.toContain("/settings");
  });

  it("hides security failures from cashiers", () => {
    expect(liveAttention(live(), now, "Cashier").map(i => i.path)).not.toContain("/security-events");
  });

  it("drops items with nothing to act on", () => {
    const data = live({ pendingApprovals: 0, offlineDevices: 0, recentSecurityEvents: [] });
    data.stations = [];
    expect(liveAttention(data, now, "Manager")).toEqual([]);
  });

  it("returns nothing for demo data", () => {
    expect(liveAttention(seed(), now, "Owner")).toEqual([]);
  });
});

describe("NeedsAttention", () => {
  beforeEach(() => useAuth.setState({ user: { name: "admin", role: "Manager" } }));

  it("links each live item to the page that fixes it", () => {
    render(<MemoryRouter><NeedsAttention data={live()} now={now} /></MemoryRouter>);
    expect(screen.getByText("Devices awaiting approval").closest("a")?.getAttribute("href")).toBe("/devices");
    expect(screen.getByText("Security failures (24 h)").closest("a")?.getAttribute("href")).toBe("/security-events");
  });

  it("says all caught up when nothing needs attention", () => {
    const data = live({ pendingApprovals: 0, offlineDevices: 0, recentSecurityEvents: [] });
    data.stations = [];
    render(<MemoryRouter><NeedsAttention data={data} now={now} /></MemoryRouter>);
    expect(screen.getByText("All caught up")).toBeTruthy();
  });
});

describe("BookingsToday", () => {
  it("shows live booking data when the dashboard has a live summary", () => {
    const data = live();
    data.bookings = [{ id: "booking-1", station: "pc-1", member: "Asha", date: "2026-12-03", time: "09:30", state: "Confirmed" }];
    render(<MemoryRouter><BookingsToday data={data} now={now} /></MemoryRouter>);

    expect(screen.getByText("Station 1")).toBeTruthy();
    expect(screen.getByText("Confirmed")).toBeTruthy();
    expect(screen.queryByText("Bookings unavailable")).toBeNull();
  });

  it("reports a failed booking read instead of presenting it as an empty list", () => {
    const data = live();
    data.bookingsUnavailable = true;
    render(<MemoryRouter><BookingsToday data={data} now={now} /></MemoryRouter>);

    expect(screen.getByText("Bookings unavailable")).toBeTruthy();
  });
});
