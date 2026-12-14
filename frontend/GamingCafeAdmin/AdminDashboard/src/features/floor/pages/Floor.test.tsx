import { act, cleanup, fireEvent, render, screen, waitFor, within } from "@testing-library/react";
import { QueryClient, QueryClientProvider } from "@tanstack/react-query";
import { AxiosError } from "axios";
import { MemoryRouter, Route, Routes } from "react-router-dom";
import { afterEach, beforeEach, describe, expect, it, vi } from "vitest";
import { devices } from "../../../../../src/services/devices";
import { commands } from "../../../../../src/services/commands";
import { useAuth, useToasts } from "../../../../../shared-ui/src/store";
import type { Device } from "../../../../../src/types";
import { DeviceApproval } from "../../device-operations";
import { seed } from "../../../test-fixtures/cafe";
import { deviceOperationsKeys } from "../../../services/device-operations";
import { Floor } from "./Floor";

const auth = vi.hoisted(() => ({ roles: ["ADMIN"] }));
vi.mock("../../../../../src/contexts/AuthContext", () => ({
  useAuth: () => ({ user: { roles: auth.roles } }),
}));
vi.mock("../../../../../src/services/devices", () => ({
  devices: { list: vi.fn(), pending: vi.fn(), review: vi.fn() },
}));
vi.mock("../../../../../src/services/commands", () => ({ commands: { dispatch: vi.fn() } }));

const registered = "2026-12-02T03:00:00Z";
const lastSeen = "2026-12-03T05:00:00Z";
const pending = [
  { id: "pending-1", deviceCode: "PC-01", displayName: "Waiting PC", hostname: "waiting-host", createdAt: registered },
  { id: "pending-2", deviceCode: "PC-02", displayName: "New PC", hostname: null, createdAt: registered },
].map(device => ({ ...device, enrollmentRevision: 1, hardwareFingerprintHash: null, agentVersion: null, thumbprint: null, networkInterfaces: [] }));

function show(content = <DeviceApproval />, cache = new QueryClient({ defaultOptions: { queries: { retry: false } } })) {
  const invalidations = vi.spyOn(cache, "invalidateQueries");
  render(<QueryClientProvider client={cache}><MemoryRouter>{content}</MemoryRouter></QueryClientProvider>);
  return invalidations;
}

function statusError(status: number) {
  return new AxiosError("Review failed", undefined, undefined, undefined, {
    status, statusText: "Review failed", headers: {}, config: {} as never, data: {},
  });
}

describe("Floor operational entry points", () => {
  function showStation(active: boolean) {
    const cafe = seed();
    const station = { ...cafe.stations[0], status: active ? "In Use" as const : "Available" as const, locked: false };
    cafe.stations = [station];
    cafe.sessions = active ? [{ ...cafe.sessions[0], station: station.id, state: "Active", awaitingCheckout: false, ends: Date.now() + 60_000 }] : [];
    const cache = new QueryClient({ defaultOptions: { queries: { retry: false } } });
    render(<QueryClientProvider client={cache}>
      <MemoryRouter initialEntries={[`/floor/${station.id}`]}>
        <Routes><Route path="/floor/:stationId" element={<Floor data={cafe} />} /></Routes>
      </MemoryRouter>
    </QueryClientProvider>);
    return station;
  }

  beforeEach(() => {
    vi.resetAllMocks();
    vi.stubGlobal("matchMedia", () => ({
      matches: true, addListener: vi.fn(), removeListener: vi.fn(), addEventListener: vi.fn(), removeEventListener: vi.fn(),
    }));
    useAuth.getState().signIn("operator", "Manager");
    useToasts.setState({ messages: [] });
  });

  afterEach(() => {
    cleanup();
    useAuth.getState().signOut();
    useToasts.setState({ messages: [] });
    vi.unstubAllGlobals();
  });

  it("shows the map and floor summary without a pending device queue", () => {
    vi.mocked(devices.pending).mockResolvedValue(pending);
    show(<Floor data={seed()} />);
    fireEvent.click(screen.getByRole("button", { name: "Floor Plan" }));
    expect(screen.getByRole("region", { name: "Arena floor plan" })).toBeInTheDocument();
    expect(screen.getByRole("heading", { name: "Floor summary" })).toBeInTheDocument();
    expect(screen.queryByText("Pending PC approvals")).not.toBeInTheDocument();
    expect(screen.queryByRole("button", { name: /^(Approve|Reject)$/ })).not.toBeInTheDocument();
    expect(devices.pending).not.toHaveBeenCalled();
  });

  it("shows Start session on an available station only for a permitted role", () => {
    showStation(false);
    const details = within(screen.getByRole("complementary", { name: "Station details" }));
    expect(details.getByRole("button", { name: "Start session" })).toBeInTheDocument();
    act(() => useAuth.getState().signIn("operator", "Cashier"));
    expect(details.queryByRole("button", { name: "Start session" })).not.toBeInTheDocument();
  });

  it("keeps the station details entry point without advertising demo group checkout", () => {
    showStation(false);
    expect(screen.getByRole("complementary", { name: "Station details" })).toBeInTheDocument();
    expect(screen.queryByText(/create a group|group checkout|book \d+ stations/i)).toBeNull();
  });

  it("hides lock controls from cashiers without hiding session actions", () => {
    showStation(true);
    const details = within(screen.getByRole("complementary", { name: "Station details" }));
    expect(details.getByRole("button", { name: "Lock" })).toBeInTheDocument();
    act(() => useAuth.getState().signIn("operator", "Cashier"));
    expect(details.queryByRole("button", { name: "Lock" })).not.toBeInTheDocument();
    expect(details.getByRole("button", { name: "End session" })).toBeInTheDocument();
  });

  it.each([
    ["FAILED", "The agent could not apply the lock.", "The agent could not apply the lock."],
    ["DISPATCHED", undefined, "Dispatch attempted. Check command history for the device outcome."],
  ])("shows the server outcome for a resolved %s dispatch", async (commandStatus, errorMessage, feedback) => {
    const station = showStation(true);
    vi.mocked(commands.dispatch).mockResolvedValue({
      commandId: "command-1", deviceId: station.id, commandType: "LOCK", commandStatus: commandStatus!,
      requestedAt: new Date().toISOString(), expiresAt: new Date(Date.now() + 30_000).toISOString(), errorMessage,
    });
    const details = within(screen.getByRole("complementary", { name: "Station details" }));
    fireEvent.click(details.getByRole("button", { name: "Lock" }));
    await waitFor(() => expect(useToasts.getState().messages.map(message => message.text)).toEqual([feedback]));
    expect(commands.dispatch).toHaveBeenCalledTimes(1);
    expect(details.getByRole("button", { name: "Lock" })).toBeInTheDocument();
  });

  it("shows the server rejection without changing the station state", async () => {
    showStation(true);
    const error = new AxiosError("Rejected", undefined, undefined, undefined, {
      status: 400, statusText: "Bad Request", headers: {}, config: {} as never, data: { message: "Station no longer approved." },
    });
    vi.mocked(commands.dispatch).mockRejectedValue(error);
    const details = within(screen.getByRole("complementary", { name: "Station details" }));
    fireEvent.click(details.getByRole("button", { name: "Lock" }));
    await waitFor(() => expect(useToasts.getState().messages.map(message => message.text)).toEqual(["Station no longer approved."]));
    expect(commands.dispatch).toHaveBeenCalledTimes(1);
    expect(details.getByRole("button", { name: "Lock" })).toBeInTheDocument();
  });
});

describe("Device approval pending PC reviews", () => {
  beforeEach(() => {
    vi.resetAllMocks();
    auth.roles = ["ADMIN"];
    vi.mocked(devices.pending).mockResolvedValue(pending);
    vi.mocked(devices.list).mockResolvedValue([
      { id: "pending-1", registrationStatus: "PENDING", status: { lastSeenAt: lastSeen } },
      { id: "pending-2", registrationStatus: "PENDING", status: null },
    ] as Device[]);
  });

  it("lists pending devices and their hostnames on Device approval", async () => {
    show();
    expect(await screen.findByText("Waiting PC")).toBeInTheDocument();
    expect(screen.getByText("waiting-host")).toBeInTheDocument();
    expect(screen.getByText("New PC")).toBeInTheDocument();
  });

  it.each(["approve", "reject"] as const)("confirms or cancels %s and refreshes all data once", async decision => {
    let resolve!: () => void;
    vi.mocked(devices.review).mockImplementation(() => new Promise<void>(done => { resolve = done; }));
    const refresh = show();
    const label = decision === "approve" ? "Approve" : "Reject";
    const open = async () => fireEvent.click((await screen.findAllByRole("button", { name: label }))[0]);
    await open();
    fireEvent.click(within(await screen.findByRole("dialog")).getByRole("button", { name: "Cancel" }));
    expect(devices.review).not.toHaveBeenCalled();
    await open();
    const dialog = within(await screen.findByRole("dialog"));
    const confirm = dialog.getByRole("button", { name: "Confirm" });
    fireEvent.click(confirm);
    fireEvent.click(confirm);
    expect(dialog.getByRole("button", { name: /Saving/ })).toBeDisabled();
    expect(devices.review).toHaveBeenCalledExactlyOnceWith("pending-1", decision, 1);
    vi.mocked(devices.pending).mockResolvedValue([pending[1]]);
    await act(async () => resolve());
    await waitFor(() => expect(screen.queryByText("Waiting PC")).not.toBeInTheDocument());
    for (const queryKey of [deviceOperationsKeys.pending, deviceOperationsKeys.devices, ["cafe"]]) {
      expect(refresh).toHaveBeenCalledWith({ queryKey });
    }
  });

  it("does not submit a confirmation opened for a previous enrollment revision", async () => {
    const cache = new QueryClient();
    show(<DeviceApproval />, cache);
    fireEvent.click((await screen.findAllByRole("button", { name: "Approve" }))[0]);
    const dialog = within(await screen.findByRole("dialog"));
    const resubmitted = [{ ...pending[0], enrollmentRevision: 2 }, pending[1]];
    vi.mocked(devices.pending).mockResolvedValue(resubmitted);
    await act(async () => { cache.setQueryData(deviceOperationsKeys.pending, resubmitted); });
    fireEvent.click(dialog.getByRole("button", { name: "Confirm" }));
    await waitFor(() => expect(screen.queryByRole("dialog")).not.toBeInTheDocument());
    expect(devices.review).not.toHaveBeenCalled();
  });

  it.each([
    [401, "Your session expired"],
    [403, "You don't have permission"],
    [404, "This device is no longer available"],
    [409, "This device is no longer available"],
  ])("handles HTTP %s and prevents retrying the same confirmation", async (status, message) => {
    vi.mocked(devices.review).mockRejectedValue(statusError(status));
    show();
    fireEvent.click((await screen.findAllByRole("button", { name: "Reject" }))[0]);
    const dialog = within(await screen.findByRole("dialog"));
    fireEvent.click(dialog.getByRole("button", { name: "Confirm" }));
    expect(await dialog.findByRole("alert")).toHaveTextContent(message);
    expect(dialog.getByRole("button", { name: "Confirm" })).toBeDisabled();
  });

  it("shows STAFF the queue without actions and keeps the Device approval flow available to SUPER_ADMIN", async () => {
    auth.roles = ["STAFF"];
    const view = render(<QueryClientProvider client={new QueryClient()}><MemoryRouter><DeviceApproval /></MemoryRouter></QueryClientProvider>);
    expect(await screen.findByText("Waiting PC")).toBeInTheDocument();
    expect(screen.queryByRole("button", { name: "Approve" })).not.toBeInTheDocument();
    view.unmount();
    auth.roles = ["SUPER_ADMIN"];
    show(<DeviceApproval />);
    fireEvent.click((await screen.findAllByRole("button", { name: "Approve" }))[0]);
    expect(within(await screen.findByRole("dialog")).getByLabelText("Display name (optional)")).toBeInTheDocument();
  });
});
