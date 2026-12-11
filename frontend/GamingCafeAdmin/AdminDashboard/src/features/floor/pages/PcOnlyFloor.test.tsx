import { cleanup, fireEvent, render, screen, within } from "@testing-library/react";
import { QueryClient, QueryClientProvider } from "@tanstack/react-query";
import { MemoryRouter, Route, Routes } from "react-router-dom";
import { afterEach, beforeEach, describe, expect, it, vi } from "vitest";
import { apiClient } from "../../../../../src/services/api";
import { devices } from "../../../../../src/services/devices";
import { useAuth } from "../../../../../shared-ui/src/store";
import { emptyCafe } from "../../../services/cafe";
import { loadLiveCafe } from "../../../services/live";
import type { Cafe } from "../../../types";
import { Floor } from "./Floor";

vi.mock("../../../../../src/services/api", () => ({ apiClient: { get: vi.fn() }, API_BASE: "https://test.invalid" }));
vi.mock("../../../../../src/contexts/AuthContext", () => ({ useAuth: () => ({ user: { roles: ["ADMIN"] } }) }));
vi.mock("../../../../../src/services/devices", () => ({ devices: { list: vi.fn(), pending: vi.fn(), review: vi.fn() } }));

type Api = Record<string, unknown>;
function serve(api: Api) {
  vi.mocked(apiClient.get).mockImplementation(async (path: string) => {
    const value = api[path];
    if (value instanceof Error) throw value;
    return { data: value ?? (path === "/dashboard" ? {} : []) } as never;
  });
}

function showFloor(cafe: Cafe) {
  const client = new QueryClient({ defaultOptions: { queries: { retry: false } } });
  render(
    <QueryClientProvider client={client}>
      <MemoryRouter initialEntries={["/floor"]}>
        <Routes><Route path="/floor/:stationId?" element={<Floor data={cafe} />} /></Routes>
      </MemoryRouter>
    </QueryClientProvider>,
  );
}

describe("PC-only Gaming Floor with server data", () => {
  beforeEach(() => {
    vi.resetAllMocks();
    vi.mocked(devices.pending).mockResolvedValue([]);
    vi.mocked(devices.list).mockResolvedValue([]);
    vi.stubGlobal("matchMedia", () => ({
      matches: true, addListener: vi.fn(), removeListener: vi.fn(), addEventListener: vi.fn(), removeEventListener: vi.fn(),
    }));
    useAuth.getState().signIn("operator", "Manager");
  });
  afterEach(() => {
    cleanup();
    useAuth.getState().signOut();
    vi.unstubAllGlobals();
  });

  it("empty database: no PCs, sessions or revenue are made up", async () => {
    serve({ "/dashboard": { totalDevices: 0, onlineDevices: 0, offlineDevices: 0, activeSessions: 0 } });
    const cafe = await loadLiveCafe(emptyCafe());
    expect(cafe.stations).toEqual([]);
    expect(cafe.sessions).toEqual([]);
    expect(cafe.sessionPayments).toEqual([]);
    expect(cafe.floorLayout).toEqual([]);

    showFloor(cafe);
    expect(screen.getByText("No PCs registered")).toBeInTheDocument();
    expect(screen.getByText("No PCs registered yet.")).toBeInTheDocument();
    expect(document.body.textContent).not.toMatch(/PS5|Xbox|VIP|\/hr/);
    expect(screen.queryByRole("group", { name: "Station type" })).toBeNull();
  });

  it("keeps tier and loyalty balance absent for server-backed customers", async () => {
    serve({ "/customers": [{ id: "real-customer", name: "Ravi", isActive: true }] });
    const cafe = await loadLiveCafe(emptyCafe());
    expect(cafe.members).toEqual([expect.objectContaining({ id: "real-customer", name: "Ravi" })]);
    expect(cafe.members[0]).not.toHaveProperty("tier");
    expect(cafe.members[0]).not.toHaveProperty("points");
  });

  it("failed API rejects the load instead of returning fabricated data", async () => {
    serve({ "/devices": new Error("Network Error") });
    await expect(loadLiveCafe(emptyCafe())).rejects.toThrow("Network Error");
  });

  it("refresh does not bring back old browser demo records", async () => {
    localStorage.setItem("gcms-cafe-v1", JSON.stringify({ stations: [{ id: "demo", name: "PS5 01", type: "PS5" }] }));
    serve({});
    const cafe = await loadLiveCafe(emptyCafe());
    expect(cafe.stations).toEqual([]);
  });

  it("shows only approved PCs, with connection and session state apart", async () => {
    const soon = new Date(Date.now() + 30 * 60_000).toISOString();
    serve({
      "/devices": [
        { id: "pc-1", displayName: "PC 01", registrationStatus: "APPROVED", isOnline: true, isMaintenance: true },
        { id: "pc-2", displayName: "PC 02", registrationStatus: "APPROVED", isOnline: false },
        { id: "pc-3", displayName: "PC 03", registrationStatus: "PENDING", isOnline: true },
        { id: "pc-4", displayName: "PC 04", registrationStatus: "REJECTED", isOnline: false },
        { id: "pc-5", displayName: "PC 05", registrationStatus: "APPROVED", isOnline: true },
      ],
      "/stations": [{ id: "st-2", deviceId: "pc-2", code: "PS-02", displayName: "PC 02", stationType: "XBOX", isActive: true }],
      "/customers": [{ id: "customer-1", name: "Ravi", isActive: true }],
      "/sessions/active": [{
        id: "s-2", deviceId: "pc-2", customerName: "Guest", sessionStatus: "ACTIVE",
        startTimeUtc: new Date().toISOString(), endTimeUtc: soon, createdAt: new Date().toISOString(), remainingSeconds: 1800, totalAmount: 0,
      }, {
        id: "s-5", deviceId: "pc-5", customerId: "customer-1", customerName: "Ravi", sessionStatus: "ACTIVE",
        startTimeUtc: new Date().toISOString(), endTimeUtc: soon, createdAt: new Date().toISOString(), remainingSeconds: 1800, totalAmount: 0,
      }],
    });
    const cafe = await loadLiveCafe(emptyCafe());
    expect(cafe.members).toEqual([expect.objectContaining({ id: "customer-1", name: "Ravi" })]);
    expect(cafe.members[0]).not.toHaveProperty("tier");
    expect(cafe.stations.map(s => [s.name, s.type, s.status])).toEqual([
      ["PC 01", "PC", "Maintenance"],
      ["PC 02", "PC", "Offline"],
      ["PC 05", "PC", "In Use"],
    ]);

    showFloor(cafe);
    fireEvent.click(screen.getByRole("button", { name: "Cards" }));
    const first = within(screen.getByRole("heading", { name: "PC 01" }).closest("article")!);
    expect(first.getByText("Maintenance")).toBeInTheDocument();
    expect(first.getByText("Online")).toBeInTheDocument();
    expect(first.getByText("No session")).toBeInTheDocument();
    const second = within(screen.getByRole("heading", { name: "PC 02" }).closest("article")!);
    expect(second.getAllByText("Offline").length).toBeGreaterThan(0);
    expect(second.getByText("Active")).toBeInTheDocument();
    fireEvent.click(screen.getByRole("button", { name: "Details for PC 05" }));
    expect(screen.getByText("Ravi", { selector: "strong" })).toBeInTheDocument();
    expect(screen.queryByText("Bronze")).not.toBeInTheDocument();
    expect(document.body.textContent).not.toMatch(/PS5|Xbox|\/hr/);
  });
});

describe("production code keeps fixtures and consoles out", () => {
  // Source text of every production file (tests, fixtures and the dev-only design page excluded).
  const sources = import.meta.glob<string>([
    "/AdminDashboard/src/**/*.{ts,tsx}",
    "/src/**/*.{ts,tsx}",
    "/shared-ui/src/**/*.{ts,tsx}",
    "!**/*.test.{ts,tsx}",
    "!**/test-fixtures/**",
    "!**/__tests__/**",
    "!**/test/**",
    "!**/design-system/**",
  ], { query: "?raw", import: "default", eager: true });
  const production = Object.entries(sources);

  it("no production file imports test fixtures or mock data", () => {
    expect(production.length).toBeGreaterThan(50);
    const offenders = production.filter(([, text]) => /test-fixtures|mock-data/.test(text)).map(([file]) => file);
    expect(offenders).toEqual([]);
  });

  it("the floor and shared floor code have no PS5 or Xbox choices", () => {
    const floor = production.filter(([file]) => /features\/floor\/|shared-ui\/src\/(floor|types)/.test(file));
    expect(floor.length).toBeGreaterThan(5);
    const offenders = floor.filter(([, text]) => /PS5|Xbox|PlayStation/i.test(text)).map(([file]) => file);
    expect(offenders).toEqual([]);
  });
});
