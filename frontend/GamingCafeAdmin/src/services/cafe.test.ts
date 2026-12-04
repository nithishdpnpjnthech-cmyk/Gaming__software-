import { afterEach, describe, expect, it, vi } from "vitest";
import { getCafe } from "../../AdminDashboard/src/services/cafe";
import { loadLiveCafe } from "../../AdminDashboard/src/services/live";
vi.mock("../../AdminDashboard/src/services/live", () => ({ loadLiveCafe: vi.fn(async data => data) }));

describe("cafe initialization", () => {
  afterEach(() => { localStorage.clear(); vi.clearAllMocks(); });
  it("starts without seeded business records and does not write a demo snapshot", async () => {
    localStorage.setItem("gcms_token", "test");
    const data = await getCafe("central");
    expect(data.stations).toEqual([]);
    expect(data.members).toEqual([]);
    expect(data.invoices).toEqual([]);
    expect(data.settings.business).toBe("");
    expect(localStorage.getItem("gcms-cafe-v1")).toBeNull();
    expect(loadLiveCafe).toHaveBeenCalledOnce();
  });
});
