import { fireEvent, render, screen, waitFor } from "@testing-library/react";
import { QueryClient, QueryClientProvider } from "@tanstack/react-query";
import { beforeEach, describe, expect, it, vi } from "vitest";
import { ServerLayoutEditor } from "./ServerLayoutEditor";
import { layoutsApi } from "../../../services/layouts";

vi.mock("../../../services/layouts", async (original) => ({ ...(await original<typeof import("../../../services/layouts")>()), layoutsApi: {
  list: vi.fn(), get: vi.fn(), available: vi.fn(), create: vi.fn(), addStation: vi.fn(), updateStation: vi.fn(), deleteStation: vi.fn(), assign: vi.fn(), unassign: vi.fn(),
} }));
const layout = { id: "l", name: "Arena", revision: 7, stations: [{ id: "s", name: "PC 1", x: 1, y: 2, width: 10, height: 10, deviceId: null }] };
function show() {
  const client = new QueryClient({ defaultOptions: { queries: { retry: false } } });
  return render(<QueryClientProvider client={client}><ServerLayoutEditor selectedId="l" onSelect={vi.fn()} close={vi.fn()} /></QueryClientProvider>);
}
describe("server layout editor", () => {
  beforeEach(() => {
    vi.clearAllMocks();
    vi.mocked(layoutsApi.list).mockResolvedValue([{ id: "l", name: "Arena", revision: 7 }]);
    vi.mocked(layoutsApi.get).mockResolvedValue(layout);
    vi.mocked(layoutsApi.available).mockResolvedValue([{ id: "d", displayName: "PC", deviceCode: "PC", isOnline: true }]);
  });
  it("updates a selected station with its server revision", async () => {
    vi.mocked(layoutsApi.updateStation).mockResolvedValue();
    show();
    fireEvent.click((await screen.findAllByRole("button", { name: "PC 1" }))[0]);
    fireEvent.change(screen.getByLabelText("X"), { target: { value: "8" } });
    fireEvent.click(screen.getByRole("button", { name: "Save station" }));
    await waitFor(() => expect(layoutsApi.updateStation).toHaveBeenCalledWith("l", "s", { name: "PC 1", x: 8, y: 2, width: 10, height: 10, revision: 7 }));
    expect(await screen.findByText("Station saved on the server.")).toBeTruthy();
  });
  it("does not report success when the server rejects assignment", async () => {
    vi.mocked(layoutsApi.assign).mockRejectedValue({ isAxiosError: true, response: { status: 409 } });
    show();
    fireEvent.click((await screen.findAllByRole("button", { name: "PC 1" }))[0]);
    fireEvent.change(await screen.findByLabelText("Available device"), { target: { value: "d" } });
    fireEvent.click(screen.getByRole("button", { name: "Assign device" }));
    expect(await screen.findByRole("alert")).toHaveTextContent(/layout changed on the server.*reloaded/i);
    expect(layoutsApi.assign).toHaveBeenCalledWith("l", "s", "d", 7);
  });
  it("shows the server's conflict reason and drops the unsaved local edit", async () => {
    vi.mocked(layoutsApi.updateStation).mockRejectedValue({ isAxiosError: true, response: { status: 409, data: { code: "STATION_OVERLAP", message: "The station overlaps another station in this layout." } } });
    show();
    fireEvent.click((await screen.findAllByRole("button", { name: "PC 1" }))[0]);
    fireEvent.change(screen.getByLabelText("X"), { target: { value: "8" } });
    fireEvent.click(screen.getByRole("button", { name: "Save station" }));
    expect(await screen.findByRole("alert")).toHaveTextContent("The station overlaps another station in this layout. The latest saved layout has been reloaded");
    expect(screen.getByRole("button", { name: "Create station" })).toBeTruthy();
    expect(layoutsApi.get).toHaveBeenCalledTimes(2);
  });
  it("explains a permission failure without claiming success", async () => {
    vi.mocked(layoutsApi.updateStation).mockRejectedValue({ isAxiosError: true, response: { status: 403 } });
    show();
    fireEvent.click((await screen.findAllByRole("button", { name: "PC 1" }))[0]);
    fireEvent.click(screen.getByRole("button", { name: "Save station" }));
    expect(await screen.findByRole("alert")).toHaveTextContent("You are not allowed to change the floor layout. Nothing was saved.");
    expect(screen.queryByText("Station saved on the server.")).toBeNull();
  });
  it("rejects a duplicate station name before sending it", async () => {
    vi.mocked(layoutsApi.get).mockResolvedValue({ ...layout, stations: [...layout.stations, { id: "s2", name: "PC 2", x: 30, y: 2, width: 10, height: 10, deviceId: null }] });
    show();
    fireEvent.click((await screen.findAllByRole("button", { name: "PC 2" }))[0]);
    fireEvent.change(screen.getByLabelText("Station name"), { target: { value: "pc 1" } });
    fireEvent.click(screen.getByRole("button", { name: "Save station" }));
    expect(await screen.findByRole("alert")).toHaveTextContent("Another station in this layout already has that name.");
    expect(layoutsApi.updateStation).not.toHaveBeenCalled();
  });
  it("supports drag resize and never offers to import old browser layout data", async () => {
    localStorage.setItem("gcms-cafe-v1", JSON.stringify({ stations: [{ name: "Local PC 1", x: 2, y: 3, width: 12, height: 10 }] }));
    vi.mocked(layoutsApi.create).mockResolvedValue({ id: "l-import" });
    vi.mocked(layoutsApi.addStation).mockResolvedValue({ id: "st-1" });
    show();
    fireEvent.click((await screen.findAllByRole("button", { name: "PC 1" }))[0]);
    const handle = screen.getByRole("button", { name: "Resize PC 1" });
    fireEvent.mouseDown(handle, { clientX: 100, clientY: 100 });
    fireEvent.mouseMove(window, { clientX: 116, clientY: 108 });
    fireEvent.mouseUp(window);
    expect((screen.getByLabelText("WIDTH") as HTMLInputElement).value).toBe("14");
    expect((screen.getByLabelText("HEIGHT") as HTMLInputElement).value).toBe("12");
    expect(screen.queryByRole("button", { name: /Import local layout/i })).toBeNull();
    expect(layoutsApi.create).not.toHaveBeenCalled();
    expect(layoutsApi.addStation).not.toHaveBeenCalled();
    localStorage.removeItem("gcms-cafe-v1");
  });
});
