import { act, fireEvent, render, screen, waitFor, within } from "@testing-library/react";
import { QueryClient, QueryClientProvider } from "@tanstack/react-query";
import { AxiosError } from "axios";
import { MemoryRouter } from "react-router-dom";
import { beforeEach, describe, expect, it, vi } from "vitest";
import { devices } from "../../../../../src/services/devices";
import type { Device } from "../../../../../src/types";
import { DeviceApproval, PendingPcReviewPanel } from "../../device-operations";
import { seed } from "../../../mock-data/cafe";
import { deviceOperationsKeys } from "../../../services/device-operations";
import { Floor } from "./Floor";

const auth = vi.hoisted(() => ({ roles: ["ADMIN"] }));
vi.mock("../../../../../src/contexts/AuthContext", () => ({
  useAuth: () => ({ user: { roles: auth.roles } }),
}));
vi.mock("../../../../../src/services/devices", () => ({
  devices: { list: vi.fn(), pending: vi.fn(), review: vi.fn() },
}));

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
});
