import { cleanup, render, screen } from "@testing-library/react";
import { QueryClient, QueryClientProvider } from "@tanstack/react-query";
import { MemoryRouter } from "react-router-dom";
import { afterEach, beforeEach, describe, expect, it, vi } from "vitest";
import { apiClient } from "../../../../../src/services/api";
import { devices } from "../../../../../src/services/devices";
import { useAuth } from "../../../../../shared-ui/src/store";
import { emptyCafe } from "../../../services/cafe";
import { loadLiveCafe } from "../../../services/live";
import type { Role } from "../../../../../shared-ui/src/types";
import { Floor } from "./Floor";

vi.mock("../../../../../src/services/api", () => ({ apiClient: { get: vi.fn() }, API_BASE: "https://test.invalid" }));
vi.mock("../../../../../src/contexts/AuthContext", () => ({ useAuth: () => ({ user: { roles: ["ADMIN"] } }) }));
vi.mock("../../../../../src/services/devices", () => ({ devices: { list: vi.fn(), pending: vi.fn(), review: vi.fn() } }));

const layouts = [
  { id: "l1", name: "Main hall", revision: 4 },
  { id: "l2", name: "Basement", revision: 2 },
];
const station = (id: string, name: string, deviceId: string, x: number) =>
  ({ id, name, x, y: 2, width: 10, height: 10, deviceId, deviceCode: deviceId.toUpperCase() });
const details: Record<string, unknown> = {
  "/layouts/l1": { ...layouts[0], stations: [station("s1", "Seat 1", "pc-1", 1)] },
  "/layouts/l2": { ...layouts[1], stations: [station("s2", "Seat 9", "pc-1", 40)] },
};

function serve() {
  const api: Record<string, unknown> = {
    "/dashboard": { totalDevices: 1, onlineDevices: 1, offlineDevices: 0, activeSessions: 0 },
    "/devices": [{ id: "pc-1", displayName: "PC 01", registrationStatus: "APPROVED", isOnline: true }],
    "/layouts": layouts,
    ...details,
  };
  vi.mocked(apiClient.get).mockImplementation(async (path: string) => ({ data: api[path] ?? (path === "/dashboard" ? {} : []) }) as never);
}

// Each render is a fresh browser: its own query cache, nothing carried over.
async function openInNewBrowser(role: Role) {
  useAuth.getState().signIn("operator", role);
  const cafe = await loadLiveCafe(emptyCafe());
  const client = new QueryClient({ defaultOptions: { queries: { retry: false } } });
  render(<QueryClientProvider client={client}><MemoryRouter><Floor data={cafe} /></MemoryRouter></QueryClientProvider>);
}

describe("floor layout persisted on the server", () => {
  beforeEach(() => {
    vi.resetAllMocks();
    vi.mocked(devices.pending).mockResolvedValue([]);
    vi.mocked(devices.list).mockResolvedValue([]);
    vi.stubGlobal("matchMedia", () => ({
      matches: false, addListener: vi.fn(), removeListener: vi.fn(), addEventListener: vi.fn(), removeEventListener: vi.fn(),
    }));
    localStorage.clear();
    serve();
  });
  afterEach(() => {
    cleanup();
    useAuth.getState().signOut();
    vi.unstubAllGlobals();
    localStorage.clear();
  });

  it("offers the layout editor to owners and managers only", async () => {
    await openInNewBrowser("Manager");
    expect(await screen.findByRole("button", { name: "Floor layout editor" })).toBeInTheDocument();
    cleanup();
    await openInNewBrowser("Cashier");
    await screen.findByRole("heading", { name: "Main hall" });
    expect(screen.queryByRole("button", { name: "Floor layout editor" })).toBeNull();
  });

  it("a second browser shows the saved layout fetched from the server", async () => {
    await openInNewBrowser("Manager");
    expect(await screen.findByRole("heading", { name: "Main hall" })).toBeInTheDocument();
    cleanup();
    await openInNewBrowser("Cashier");
    expect(await screen.findByRole("heading", { name: "Main hall" })).toBeInTheDocument();
    expect(apiClient.get).toHaveBeenCalledWith("/layouts/l1");
  });

  it("ignores layout choices kept in browser storage by older builds", async () => {
    localStorage.setItem("gcms-selected-layout", "l2");
    const write = vi.spyOn(Storage.prototype, "setItem");
    await openInNewBrowser("Manager");
    expect(await screen.findByRole("heading", { name: "Main hall" })).toBeInTheDocument();
    expect(screen.queryByRole("heading", { name: "Basement" })).toBeNull();
    expect(write.mock.calls.filter(([key]) => /layout/i.test(String(key)))).toEqual([]);
    write.mockRestore();
  });
});
