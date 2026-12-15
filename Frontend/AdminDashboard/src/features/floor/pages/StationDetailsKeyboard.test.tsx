import { cleanup, fireEvent, render, screen, within } from "@testing-library/react";
import { QueryClient, QueryClientProvider } from "@tanstack/react-query";
import { MemoryRouter, Route, Routes } from "react-router-dom";
import { afterEach, beforeEach, describe, expect, it, vi } from "vitest";
import { useAuth, useToasts } from "../../../../../shared-ui/src/store";
import { seed } from "../../../test-fixtures/cafe";
import type { Cafe } from "../../../types";
import { devices } from "../../../../../src/services/devices";
import { Floor } from "./Floor";

vi.mock("../../../../../src/contexts/AuthContext", () => ({ useAuth: () => ({ user: { roles: ["ADMIN"] } }) }));
vi.mock("../../../../../src/services/devices", () => ({ devices: { list: vi.fn(), pending: vi.fn(), review: vi.fn() } }));
vi.mock("../../../../../src/services/commands", () => ({ commands: { dispatch: vi.fn() } }));

type Status = "Available" | "In Use" | "Offline";

function cafe(statuses: Status[]): Cafe {
  const data = seed();
  data.stations = statuses.map((status, i) => ({ ...data.stations[i], status, locked: false }));
  data.sessions = data.stations
    .filter(s => s.status === "In Use")
    .map(s => ({ ...data.sessions[0], station: s.id, state: "Active" as const, awaitingCheckout: false, ends: Date.now() + 60_000 }));
  return data;
}

function show(data: Cafe, path = "/floor") {
  const cache = new QueryClient({ defaultOptions: { queries: { retry: false } } });
  render(<QueryClientProvider client={cache}>
    <MemoryRouter initialEntries={[path]}>
      {/* Same single route the app uses, so opening a station does not remount the page. */}
      <Routes><Route path="/floor/:stationId?" element={<Floor data={data} />} /></Routes>
    </MemoryRouter>
  </QueryClientProvider>);
}

const panel = () => within(screen.getByRole("complementary", { name: "Station details" }));

describe("Station details: keyboard and labels", () => {
  beforeEach(() => {
    vi.stubGlobal("matchMedia", () => ({ matches: true, addListener: vi.fn(), removeListener: vi.fn(), addEventListener: vi.fn(), removeEventListener: vi.fn() }));
    // The Floor includes the pending-device panel. Return its real empty-state
    // contract so React Query never receives an invalid undefined test value.
    vi.mocked(devices.pending).mockResolvedValue([]);
    vi.mocked(devices.list).mockResolvedValue([]);
    useAuth.getState().signIn("operator", "Manager");
    useToasts.setState({ messages: [] });
  });
  afterEach(() => {
    cleanup();
    useAuth.getState().signOut();
    vi.unstubAllGlobals();
  });

  it("moves focus into the panel on open, closes on Escape and returns focus to the station", () => {
    const data = cafe(["Available", "Offline"]);
    show(data);
    const name = data.stations[0].name;
    fireEvent.click(screen.getByRole("button", { name: "Cards" }));
    const opener = screen.getByRole("button", { name: "Details for " + name });
    opener.focus();
    fireEvent.click(opener);
    const heading = panel().getByRole("heading", { level: 2, name });
    expect(heading).toHaveFocus();
    fireEvent.keyDown(heading, { key: "Escape" });
    expect(panel().queryByRole("heading", { level: 2, name })).toBeNull();
    expect(opener).toHaveFocus();
  });

  it("labels the available-station controls and shows phone numbers, not database ids", () => {
    const data = cafe(["Available"]);
    data.members[0] = { ...data.members[0], name: "Asha Kumar", phone: "9000000001", banned: false };
    show(data, `/floor/${data.stations[0].id}`);
    expect(panel().getByRole("group", { name: "Session duration" })).toBeInTheDocument();
    expect(panel().getByRole("group", { name: "Billing mode" })).toBeInTheDocument();
    fireEvent.change(panel().getByLabelText("Find a member"), { target: { value: "Asha" } });
    const option = panel().getByRole("button", { name: /Asha Kumar/ });
    expect(option).toHaveTextContent("Asha Kumar · 9000000001");
    expect(option).not.toHaveTextContent(data.members[0].id);
    expect(panel().getByRole("button", { name: "Start session" })).toBeEnabled();
  });

  it("keeps every live-session control reachable", () => {
    const data = cafe(["In Use"]);
    show(data, `/floor/${data.stations[0].id}`);
    for (const name of ["Extend", "Pause", "Transfer", "Message", "Lock", "End session"]) {
      expect(panel().getByRole("button", { name })).toBeEnabled();
    }
  });

  it("explains in visible text why an offline PC cannot be marked available", () => {
    const data = cafe(["Offline"]);
    show(data, `/floor/${data.stations[0].id}`);
    const button = panel().getByRole("button", { name: "Mark as available" });
    expect(button).toBeDisabled();
    expect(button).toHaveAccessibleDescription("An offline PC can't be marked available by hand.");
  });

  it("names each Details button after its station in the cards view", () => {
    const data = cafe(["Available", "Offline"]);
    show(data);
    fireEvent.click(screen.getByRole("button", { name: "Cards" }));
    for (const station of data.stations) {
      expect(screen.getByRole("button", { name: "Details for " + station.name })).toBeInTheDocument();
    }
  });
});
