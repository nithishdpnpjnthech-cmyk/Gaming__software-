import { describe, expect, it, vi } from "vitest";
import { fireEvent, render, screen, waitFor } from "@testing-library/react";
import { QueryClient, QueryClientProvider } from "@tanstack/react-query";
import { MemoryRouter } from "react-router-dom";
import { Bookings } from "./Bookings";
import { toLocalDateTimeInput } from "../../../services/localDateTime";
import { bookingsApi } from "../../../services/modulesApi";
import { apiClient } from "../../../../../src/services/api";

vi.mock("../../../services/modulesApi", () => ({
  bookingsApi: { list: vi.fn(), create: vi.fn(), confirm: vi.fn(), cancel: vi.fn(), convertToSession: vi.fn() },
}));
vi.mock("../../../../../src/services/api", () => ({ apiClient: { get: vi.fn() } }));

describe("Booking local times", () => {
  it.each([
    [-330, "2026-12-09T04:00"],
    [300, "2026-12-08T17:30"],
  ])("renders the correct wall time for UTC offset %i", (offset, expected) => {
    const date = new Date("2026-12-08T22:30:00.000Z");
    vi.spyOn(date, "getTimezoneOffset").mockReturnValue(offset);
    expect(toLocalDateTimeInput(date)).toBe(expected);
  });

  it("sends the chosen local time as its UTC instant", async () => {
    vi.mocked(bookingsApi.list).mockResolvedValue([]);
    vi.mocked(bookingsApi.create).mockResolvedValue({} as Awaited<ReturnType<typeof bookingsApi.create>>);
    vi.mocked(apiClient.get).mockImplementation(async url => ({
      data: url === "/customers"
        ? [{ id: "customer-1", name: "Customer", isActive: true }]
        : [{ id: "pc-1", displayName: "PC 1", deviceCode: "PC-1", registrationStatus: "APPROVED" }],
    }));
    render(<MemoryRouter><QueryClientProvider client={new QueryClient({ defaultOptions: { queries: { retry: false } } })}><Bookings /></QueryClientProvider></MemoryRouter>);
    await screen.findByRole("option", { name: "Customer" });
    await screen.findByRole("option", { name: "PC 1" });
    fireEvent.change(screen.getByLabelText("Customer"), { target: { value: "customer-1" } });
    fireEvent.change(screen.getByLabelText("Station"), { target: { value: "pc-1" } });
    fireEvent.change(screen.getByLabelText("Start time"), { target: { value: "2026-12-09T15:30" } });
    fireEvent.click(screen.getByRole("button", { name: "Create booking" }));
    await waitFor(() => expect(bookingsApi.create).toHaveBeenCalledWith(expect.objectContaining({
      customerId: "customer-1", deviceId: "pc-1", startTimeUtc: new Date("2026-12-09T15:30").toISOString(), durationMinutes: 60,
    })));
  });
});
