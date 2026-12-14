import { act, cleanup, fireEvent, getNodeText, render, screen, waitFor, within } from "@testing-library/react";
import { QueryClient, QueryClientProvider } from "@tanstack/react-query";
import { AxiosError } from "axios";
import { MemoryRouter, Route, Routes } from "react-router-dom";
import { afterEach, beforeEach, describe, expect, it, vi } from "vitest";
import { devices } from "../../../../../src/services/devices";
import { commands } from "../../../../../src/services/commands";
import { useAuth, useToasts } from "../../../../../shared-ui/src/store";
import type { Device } from "../../../../../src/types";
import { DeviceApproval, PendingPcReviewPanel } from "../../device-operations";
import { seed } from "../../../test-fixtures/cafe";
import { deviceOperationsKeys } from "../../../services/device-operations";
import { Floor } from "./Floor";

const auth = vi.hoisted(() => ({ roles: ["ADMIN"] }));
vi.mock("../../../../../src/contexts/AuthContext", () => ({
  useAuth: () => ({ user: { roles: auth.roles } }),
}));
vi.mock("../../../../../src/services/devices", () => ({
  devices: { list: vi.fn(), pending: vi.fn(), review: vi.fn(), authorizeReenrollment: vi.fn() },
}));
vi.mock("../../../../../src/services/commands", () => ({ commands: { dispatch: vi.fn() } }));

const registered = "2026-12-02T03:00:00Z";
const lastSeen = "2026-12-03T05:00:00Z";
const pending = [
  { id: "pending-1", deviceCode: "PC-01", displayName: "Waiting PC", hostname: "waiting-host", createdAt: registered },
  { id: "pending-2", deviceCode: "PC-02", displayName: "New PC", hostname: null, createdAt: registered },
].map(device => ({ ...device, enrollmentRevision: 1, hardwareFingerprintHash: null, agentVersion: null, thumbprint: null, networkInterfaces: [] }));

function show(content = <PendingPcReviewPanel />, cache = new QueryClient({ defaultOptions: { queries: { retry: false } } })) {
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
    // The station-detail tests render the same pending-device queries as the
    // live floor. An empty API response is valid; an undefined mock result is
    // not and causes React Query to emit a misleading runtime warning.
    vi.mocked(devices.pending).mockResolvedValue([]);
    vi.mocked(devices.list).mockResolvedValue([]);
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

  it("shows Start session on an available station only for a permitted role", () => {
    showStation(false);
    const details = within(screen.getByRole("complementary", { name: "Station details" }));
    expect(details.getByRole("button", { name: "Start session" })).toBeInTheDocument();
    act(() => useAuth.getState().signIn("operator", "Cashier"));
    expect(details.queryByRole("button", { name: "Start session" })).not.toBeInTheDocument();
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

describe("Live floor pending PC reviews", () => {
  beforeEach(() => {
    vi.resetAllMocks();
    auth.roles = ["ADMIN"];
    vi.mocked(devices.pending).mockResolvedValue(pending);
    vi.mocked(devices.list).mockResolvedValue([
      { id: "pending-1", registrationStatus: "PENDING", status: { lastSeenAt: lastSeen } },
      { id: "pending-2", registrationStatus: "PENDING", status: null },
    ] as Device[]);
  });

  it("renders identity and timestamps in the floor review panel without adding a station tile", async () => {
    vi.stubGlobal("matchMedia", () => ({
      matches: false, addListener: vi.fn(), removeListener: vi.fn(), addEventListener: vi.fn(), removeEventListener: vi.fn(),
    }));
    try {
      const cafe = seed();
      cafe.stations = [];
      cafe.floorLayout = [];
      show(<Floor data={cafe} />);
      const panel = within(await screen.findByRole("region", { name: "Pending PC approvals" }));
      const row = within(await panel.findByRole("row", { name: /Waiting PC/ }));
      expect(row.getByText("PC-01")).toBeInTheDocument();
      expect(row.getByText("waiting-host")).toBeInTheDocument();
      expect(await row.findByText(new Date(lastSeen).toLocaleString())).toBeInTheDocument();
      expect(row.getByText(new Date(registered).toLocaleString())).toBeInTheDocument();
      expect(panel.getByText("No heartbeat recorded")).toBeInTheDocument();
      expect(screen.getAllByText("Waiting PC")).toHaveLength(1);
    } finally {
      vi.unstubAllGlobals();
    }
  });

  it.each([
    { hostname: null, expected: "Unavailable" },
    { hostname: "", expected: "Unavailable" },
    { hostname: "  ", expected: "Unavailable" },
    { hostname: "  waiting-host  ", expected: "waiting-host" },
  ])("renders Hostname for $hostname", async ({ hostname, expected }) => {
    vi.mocked(devices.pending).mockResolvedValue([{ ...pending[0], hostname }]);
    show();

    const table = within(await screen.findByRole("table"));
    const hostnameColumn = table.getAllByRole("columnheader").indexOf(table.getByRole("columnheader", { name: "Hostname" }));
    const row = within(await table.findByRole("row", { name: /Waiting PC/ }));
    expect(getNodeText(row.getAllByRole("cell")[hostnameColumn])).toBe(expected);
  });

  it("shows Loading... until inventory arrives", async () => {
    let resolveInventory!: (inventory: Device[]) => void;
    vi.mocked(devices.list).mockReturnValue(new Promise(resolve => { resolveInventory = resolve; }));
    show();

    const row = within(await screen.findByRole("row", { name: /Waiting PC/ }));
    expect(row.getByRole("cell", { name: "Loading..." })).toBeInTheDocument();

    await act(async () => resolveInventory([]));
    expect(await row.findByRole("cell", { name: "Unavailable" })).toBeInTheDocument();
  });

  it("shows Unavailable when inventory completes without a matching device", async () => {
    vi.mocked(devices.list).mockResolvedValue([
      { id: "pending-2", status: { lastSeenAt: lastSeen } },
    ] as Device[]);
    show();

    const row = within(await screen.findByRole("row", { name: /Waiting PC/ }));
    expect(await row.findByRole("cell", { name: "Unavailable" })).toBeInTheDocument();
  });

  it.each([
    { timestamp: null, expected: "No heartbeat recorded" },
    { timestamp: undefined, expected: "No heartbeat recorded" },
    { timestamp: lastSeen, expected: new Date(lastSeen).toLocaleString() },
    { timestamp: "", expected: "No heartbeat recorded" },
    { timestamp: "  ", expected: "No heartbeat recorded" },
    { timestamp: "invalid timestamp", expected: "Unavailable" },
  ])("renders Last seen for timestamp $timestamp", async ({ timestamp, expected }) => {
    vi.mocked(devices.list).mockResolvedValue([
      { id: "pending-1", status: { lastSeenAt: timestamp } },
    ] as Device[]);
    show();

    const row = within(await screen.findByRole("row", { name: /Waiting PC/ }));
    expect(await row.findByRole("cell", { name: expected })).toBeInTheDocument();
  });

  it("shows an inventory failure and lets the operator retry", async () => {
    vi.mocked(devices.list).mockRejectedValueOnce(new Error("Inventory request failed"));
    show();

    const row = within(await screen.findByRole("row", { name: /Waiting PC/ }));
    expect(await row.findByRole("cell", { name: "Could not load" })).toBeInTheDocument();
    const alert = within(await screen.findByRole("alert"));
    fireEvent.click(alert.getByRole("button", { name: "Retry" }));
    expect(await row.findByRole("cell", { name: new Date(lastSeen).toLocaleString() })).toBeInTheDocument();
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
    show(<PendingPcReviewPanel />, cache);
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
    const view = render(<QueryClientProvider client={new QueryClient()}><PendingPcReviewPanel /></QueryClientProvider>);
    expect(await screen.findByText("Waiting PC")).toBeInTheDocument();
    expect(screen.queryByRole("button", { name: "Approve" })).not.toBeInTheDocument();
    view.unmount();
    auth.roles = ["SUPER_ADMIN"];
    show(<DeviceApproval />);
    fireEvent.click((await screen.findAllByRole("button", { name: "Approve" }))[0]);
    expect(within(await screen.findByRole("dialog")).getByLabelText("Display name (optional)")).toBeInTheDocument();
  });

  it("exposes Authorize re-enrollment for REVOKED devices to ADMIN/SUPER_ADMIN and disables Approve while awaiting client key", async () => {
    auth.roles = ["ADMIN"];
    const revokedPc = {
      id: "pc-02",
      deviceCode: "PC-02",
      displayName: "PC-02",
      registrationStatus: "REVOKED" as const,
      enrollmentRevision: 1,
      createdAt: registered,
      updatedAt: registered,
      isOnline: false,
      networkInterfaces: [],
    };
    const awaitingPending = {
      ...pending[0],
      id: "pc-02",
      deviceCode: "PC-02",
      displayName: "PC-02",
      enrollmentRevision: 2,
      awaitingClientReenrollment: true,
    };
    vi.mocked(devices.pending).mockResolvedValue([awaitingPending]);
    vi.mocked(devices.list).mockResolvedValue([revokedPc] as Device[]);
    vi.mocked(devices.authorizeReenrollment).mockResolvedValue({
      deviceId: "pc-02",
      deviceCode: "PC-02",
      registrationStatus: "PENDING",
      enrollmentRevision: 2,
      message: "Controlled re-enrollment unlocked.",
    });

    show(<DeviceApproval />);
    expect(await screen.findByText(/Re-enrollment authorized — awaiting workstation replacement key submission/i)).toBeInTheDocument();
    expect(screen.getByRole("button", { name: "Approve" })).toBeDisabled();

    fireEvent.click(screen.getByRole("button", { name: /Rejected and Revoked/i }));
    const row = within(await screen.findByRole("row", { name: /PC-02/ }));
    const reenrollButton = row.getByRole("button", { name: "Authorize re-enrollment" });
    fireEvent.click(reenrollButton);
    const dialog = within(await screen.findByRole("dialog"));
    fireEvent.click(dialog.getByRole("button", { name: "Confirm" }));
    await waitFor(() => expect(devices.authorizeReenrollment).toHaveBeenCalledExactlyOnceWith("pc-02"));

    cleanup();
    auth.roles = ["STAFF"];
    show(<DeviceApproval />);
    fireEvent.click(screen.getByRole("button", { name: /Rejected and Revoked/i }));
    expect(screen.queryByRole("button", { name: "Authorize re-enrollment" })).not.toBeInTheDocument();
  });

  it("surfaces the explicit server 409 conflict explanation instead of hiding why approval is blocked", async () => {
    const conflict = new AxiosError("Conflict", undefined, undefined, undefined, {
      status: 409,
      statusText: "Conflict",
      headers: {},
      config: {} as never,
      data: { message: "Re-enrollment is authorized, but this workstation has not submitted a replacement certificate yet." },
    });
    vi.mocked(devices.review).mockRejectedValueOnce(conflict);
    show();
    fireEvent.click((await screen.findAllByRole("button", { name: "Approve" }))[0]);
    const dialog = within(await screen.findByRole("dialog"));
    fireEvent.click(dialog.getByRole("button", { name: "Confirm" }));
    expect(await dialog.findByRole("alert")).toHaveTextContent(/replacement certificate yet/i);
  });
});
