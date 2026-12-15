import { describe, expect, it, vi } from "vitest";
import { apiClient } from "../../../src/services/api";
import { layoutRows, layoutsApi, type LayoutDetails } from "./layouts";

vi.mock("../../../src/services/api", () => ({ apiClient: { get: vi.fn(), post: vi.fn(), put: vi.fn(), delete: vi.fn() } }));

describe("server layout adapter", () => {
  it("orders saved positions and retains unassigned approved devices", () => {
    const layout: LayoutDetails = { id: "layout", name: "Arena", revision: 2, stations: [
      { id: "one", name: "One", x: 20, y: 2, width: 10, height: 10, deviceId: "d1" },
      { id: "two", name: "Two", x: 1, y: 2, width: 10, height: 10, deviceId: "d2" },
      { id: "three", name: "Three", x: 0, y: 1, width: 10, height: 10, deviceId: "unknown" },
    ] };
    const result = layoutRows(layout, ["d1", "d2", "d3"]);
    expect(result[0].rows.map(row => row.seats)).toEqual([["d2", "d1"], ["d3"]]);
  });
  it("sends the current revision with each mutation and propagates conflicts", async () => {
    vi.mocked(apiClient.put).mockRejectedValueOnce({ response: { status: 409 } });
    await expect(layoutsApi.assign("l", "s", "d", 4)).rejects.toMatchObject({ response: { status: 409 } });
    expect(apiClient.put).toHaveBeenCalledWith("/layouts/l/stations/s/device", { deviceId: "d", revision: 4 });
    vi.mocked(apiClient.delete).mockResolvedValueOnce({} as never);
    await layoutsApi.unassign("l", "s", 5);
    expect(apiClient.delete).toHaveBeenCalledWith("/layouts/l/stations/s/device", { params: { revision: 5 } });
  });
});
