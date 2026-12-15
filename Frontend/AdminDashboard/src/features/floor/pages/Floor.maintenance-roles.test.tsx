// A button must only be offered to a role the server will accept it from.
// Clearing maintenance is PATCH /api/devices/{id}/maintenance, which the server allows for
// SUPER_ADMIN and ADMIN only (Owner and Manager here), not for STAFF (Cashier).
import { act, cleanup, render, screen, within } from "@testing-library/react";
import { QueryClient, QueryClientProvider } from "@tanstack/react-query";
import { MemoryRouter, Route, Routes } from "react-router-dom";
import { afterEach, beforeEach, describe, expect, it, vi } from "vitest";
import { devices } from "../../../../../src/services/devices";
import { useAuth, useToasts } from "../../../../../shared-ui/src/store";
import { seed } from "../../../test-fixtures/cafe";
import { Floor } from "./Floor";

vi.mock("../../../../../src/contexts/AuthContext", () => ({
  useAuth: () => ({ user: { roles: ["ADMIN"] } }),
}));
vi.mock("../../../../../src/services/devices", () => ({
  devices: { list: vi.fn(), pending: vi.fn(), review: vi.fn(), authorizeReenrollment: vi.fn() },
}));
vi.mock("../../../../../src/services/commands", () => ({ commands: { dispatch: vi.fn() } }));

function showStationInMaintenance() {
  const cafe = seed();
  const station = { ...cafe.stations[0], status: "Maintenance" as const, locked: false, notes: "Cleaning" };
  cafe.stations = [station];
  cafe.sessions = [];
  const cache = new QueryClient({ defaultOptions: { queries: { retry: false } } });
  render(<QueryClientProvider client={cache}>
    <MemoryRouter initialEntries={[`/floor/${station.id}`]}>
      <Routes><Route path="/floor/:stationId" element={<Floor data={cafe} />} /></Routes>
    </MemoryRouter>
  </QueryClientProvider>);
  return within(screen.getByRole("complementary", { name: "Station details" }));
}

describe("Floor: returning a station from maintenance", () => {
  beforeEach(() => {
    vi.resetAllMocks();
    vi.mocked(devices.pending).mockResolvedValue([]);
    vi.mocked(devices.list).mockResolvedValue([]);
    vi.stubGlobal("matchMedia", () => ({
      matches: true, addListener: vi.fn(), removeListener: vi.fn(), addEventListener: vi.fn(), removeEventListener: vi.fn(),
    }));
    useToasts.setState({ messages: [] });
  });
  afterEach(() => {
    cleanup();
    act(() => useAuth.getState().signOut());
    vi.unstubAllGlobals();
  });

  it.each(["Owner", "Manager"] as const)("offers 'Mark as available' to a %s", (role) => {
    useAuth.getState().signIn("operator", role);
    const details = showStationInMaintenance();
    expect(details.getByRole("button", { name: "Mark as available" })).toBeEnabled();
  });

  it("does not offer a button the server would refuse to a cashier, and says who can do it", () => {
    useAuth.getState().signIn("operator", "Cashier");
    const details = showStationInMaintenance();
    expect(details.queryByRole("button", { name: "Mark as available" })).not.toBeInTheDocument();
    expect(details.getByText(/only an owner or manager can return this station to service/i)).toBeInTheDocument();
    expect(details.getByText("This station is undergoing maintenance.")).toBeInTheDocument();
  });

  it("follows a change of role without reloading", () => {
    useAuth.getState().signIn("operator", "Manager");
    const details = showStationInMaintenance();
    expect(details.getByRole("button", { name: "Mark as available" })).toBeInTheDocument();
    act(() => useAuth.getState().signIn("operator", "Cashier"));
    expect(details.queryByRole("button", { name: "Mark as available" })).not.toBeInTheDocument();
  });
});
