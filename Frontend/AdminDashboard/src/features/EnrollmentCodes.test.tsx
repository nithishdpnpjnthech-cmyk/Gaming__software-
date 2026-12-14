import { describe, expect, it, vi } from "vitest";
import { fireEvent, render, screen, waitFor } from "@testing-library/react";
import { QueryClient, QueryClientProvider } from "@tanstack/react-query";
import { EnrollmentCodes } from "./EnrollmentCodes";
import { apiClient } from "../../../src/services/api";

vi.mock("../../../src/services/api", () => ({ apiClient: { get: vi.fn(), post: vi.fn() } }));

describe("Device enrollment codes", () => {
  it("creates a single-use code, shows it once, and lists codes without the code itself", async () => {
    vi.mocked(apiClient.get).mockResolvedValue({ data: [
      { id: "c1", stationName: "VIP-07", createdAtUtc: "2026-12-13T10:00:00Z", expiresAtUtc: "2026-12-13T11:00:00Z", maxUses: 1, useCount: 0, status: "ACTIVE" },
    ] });
    vi.mocked(apiClient.post).mockResolvedValue({ data: { id: "c2", code: "7K3M-Q9PX-2HRT", stationName: "VIP-08", expiresAtUtc: "2026-12-13T12:00:00Z", maxUses: 1 } });
    render(<QueryClientProvider client={new QueryClient({ defaultOptions: { queries: { retry: false } } })}><EnrollmentCodes /></QueryClientProvider>);
    expect(await screen.findByText("VIP-07")).toBeTruthy();
    fireEvent.change(screen.getByLabelText("Station name for the new PC"), { target: { value: " VIP-08 " } });
    fireEvent.click(screen.getByRole("button", { name: "Create code" }));
    await waitFor(() => expect(apiClient.post).toHaveBeenCalledWith("/devices/enrollment-codes", { stationName: "VIP-08", validMinutes: 60, maxUses: 1 }));
    expect(await screen.findByText("7K3M-Q9PX-2HRT")).toBeTruthy();
    fireEvent.click(screen.getByRole("button", { name: "Revoke" }));
    await waitFor(() => expect(apiClient.post).toHaveBeenCalledWith("/devices/enrollment-codes/c1/revoke"));
  });
});
