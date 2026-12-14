import { describe, expect, it, vi } from "vitest";
import { fireEvent, render, screen, waitFor } from "@testing-library/react";
import { QueryClient, QueryClientProvider } from "@tanstack/react-query";
import { Kitchen, minutesAgo } from "./Kitchen";
import { bytesToBase64, cropRect } from "../ProductPhotos";
import { apiClient } from "../../../../../src/services/api";

vi.mock("../../../../../src/services/api", () => ({ apiClient: { get: vi.fn(), post: vi.fn(), put: vi.fn(), delete: vi.fn() } }));

const order = {
  id: "o1", orderNumber: "FOOD-20261214-ABC123", status: "NEW", total: 110, placedAtUtc: new Date(Date.now() - 4 * 60000).toISOString(),
  lines: [{ name: "Burger", quantity: 1, lineTotal: 80 }, { name: "Cola", quantity: 1, lineTotal: 30 }], note: "no onions", stationName: "PC-07", customerName: "Arjun",
};

function renderKitchen() {
  return render(<QueryClientProvider client={new QueryClient({ defaultOptions: { queries: { retry: false } } })}><Kitchen /></QueryClientProvider>);
}

describe("Kitchen display", () => {
  it("shows the seat, items and note, and moves an order forward or cancels it with a reason", async () => {
    vi.mocked(apiClient.get).mockResolvedValue({ data: [order] });
    vi.mocked(apiClient.post).mockResolvedValue({ data: {} });
    renderKitchen();
    expect(await screen.findByText("PC-07 · Arjun")).toBeTruthy();
    expect(screen.getByText("1 × Burger")).toBeTruthy();
    expect(screen.getByText("Note: no onions")).toBeTruthy();
    fireEvent.click(screen.getByRole("button", { name: "Start preparing" }));
    await waitFor(() => expect(apiClient.post).toHaveBeenCalledWith("/food/orders/o1/status", { status: "PREPARING" }));
    vi.spyOn(window, "prompt").mockReturnValue("Out of buns");
    fireEvent.click(await screen.findByRole("button", { name: "Cancel order" }));
    await waitFor(() => expect(apiClient.post).toHaveBeenCalledWith("/food/orders/o1/cancel", { reason: "Out of buns" }));
  });

  it("computes the age of an order in whole minutes", () => {
    expect(minutesAgo("2026-12-14T10:00:00Z", Date.parse("2026-12-14T10:07:59Z"))).toBe(7);
  });
});

describe("Menu photo framing", () => {
  it("covers the 4:3 frame and slides inside the picture", () => {
    expect(cropRect(1600, 900, 1, 0.5, 0.5)).toEqual({ sx: 200, sy: 0, sw: 1200, sh: 900 });
    expect(cropRect(900, 1600, 1, 0, 1)).toEqual({ sx: 0, sy: 925, sw: 900, sh: 675 });
    const zoomed = cropRect(800, 600, 2, 1, 1);
    expect(zoomed).toEqual({ sx: 400, sy: 300, sw: 400, sh: 300 });
    expect(cropRect(800, 600, 2, 5, -3)).toEqual({ sx: 400, sy: 0, sw: 400, sh: 300 });
  });

  it("encodes bytes for upload", () => {
    expect(bytesToBase64(new Uint8Array([0xff, 0xd8, 0xff]))).toBe("/9j/");
  });
});
