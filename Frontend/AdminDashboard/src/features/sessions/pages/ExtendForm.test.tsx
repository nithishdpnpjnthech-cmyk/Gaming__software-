import { describe, expect, it, vi } from "vitest";
import { render, screen } from "@testing-library/react";
import { QueryClient, QueryClientProvider } from "@tanstack/react-query";
import { MemoryRouter } from "react-router-dom";
import { ExtendForm } from "./Sessions";
import { apiClient } from "../../../../../src/services/api";
import type { Session } from "../../../types";

vi.mock("../../../../../src/services/api", () => ({ apiClient: { get: vi.fn(), post: vi.fn() } }));

const session = { id: "s-1", station: "pc-1", member: "m-1", state: "Active", ends: Date.now() + 30 * 60_000, started: new Date().toISOString(), amount: 100, mode: "Hourly" } as unknown as Session;

function renderForm() {
  render(
    <MemoryRouter>
      <QueryClientProvider client={new QueryClient({ defaultOptions: { queries: { retry: false } } })}>
        <ExtendForm session={session} close={() => {}} />
      </QueryClientProvider>
    </MemoryRouter>,
  );
}

describe("Extend session reservation limits", () => {
  it("caps the minutes at the permitted maximum and explains why", async () => {
    vi.mocked(apiClient.get).mockResolvedValue({
      data: { currentEndUtc: "2026-12-13T16:00:00Z", latestPermittedEndUtc: "2026-12-13T16:25:00Z", maxAdditionalMinutes: 25, preparationBufferMinutes: 5,
              restriction: "This station is reserved after your session; you can extend by up to 25 minutes." },
    });
    renderForm();
    expect(await screen.findByText(/extend by up to 25 minutes/)).toBeTruthy();
    const input = screen.getByRole("spinbutton") as HTMLInputElement;
    expect(input.max).toBe("25");
    expect(input.defaultValue).toBe("25");
    expect(vi.mocked(apiClient.get)).toHaveBeenCalledWith("/sessions/s-1/extension-limits");
  });

  it("disables extending when the next reservation leaves no time", async () => {
    vi.mocked(apiClient.get).mockResolvedValue({
      data: { currentEndUtc: "2026-12-13T16:00:00Z", latestPermittedEndUtc: "2026-12-13T16:00:00Z", maxAdditionalMinutes: 0, preparationBufferMinutes: 5,
              restriction: "This station is reserved after your session; it cannot be extended. Ask staff about another station." },
    });
    renderForm();
    expect(await screen.findByText(/cannot be extended/)).toBeTruthy();
    const submit = screen.getAllByRole("button").find((b) => b.className.includes("primary")) as HTMLButtonElement;
    expect(submit.disabled).toBe(true);
  });
});
