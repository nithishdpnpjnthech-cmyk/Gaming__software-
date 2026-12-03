import { describe, it, expect, vi } from "vitest";
import { seed } from "../mock-data/cafe";
import { loadLiveCafe } from "./live";
import { apiClient } from "../../../src/services/api";

vi.mock("../../../src/services/api", () => ({ apiClient: { get: vi.fn() }, API_BASE: "https://test.invalid" }));

describe("live floor mapping", () => {
  it("adds real approved stations to the layout and respects maintenance", async () => {
    vi.mocked(apiClient.get).mockImplementation(async (path: string) => ({ data: path === "/devices" ? [
      { id: "pc-1", displayName: "Station 1", registrationStatus: "APPROVED", isOnline: true, isMaintenance: true },
      { id: "pc-2", displayName: "Station 2", registrationStatus: "APPROVED", isOnline: true },
      { id: "pc-3", registrationStatus: "PENDING", isOnline: true },
    ] : path === "/dashboard" ? {} : [] }) as never);
    const result = await loadLiveCafe(seed());
    expect(result.stations.map(station => station.id)).toEqual(["pc-1", "pc-2"]);
    expect(result.stations[0].status).toBe("Maintenance");
    const seats = result.floorLayout!.flatMap(zone => zone.rows.flatMap(row => row.seats));
    expect(seats).toContain("pc-1");
    expect(seats).toContain("pc-2");
    expect(seats).not.toContain("pc-3");
  });
});
