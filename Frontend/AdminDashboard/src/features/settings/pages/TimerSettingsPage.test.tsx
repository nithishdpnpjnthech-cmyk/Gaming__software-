import { describe, expect, it, vi } from "vitest";
import { fireEvent, render, screen, waitFor } from "@testing-library/react";
import { QueryClient, QueryClientProvider } from "@tanstack/react-query";
import { TimerSettingsPage, parseWarningMinutes } from "./TimerSettingsPage";
import { apiClient } from "../../../../../src/services/api";

vi.mock("../../../../../src/services/api", () => ({ apiClient: { get: vi.fn(), put: vi.fn() } }));

const defaults = { warningMinutes: [15, 10, 5, 4, 3, 2, 1], warningDisplaySeconds: 8, hudAutoShow: true, hudStartExpanded: false, hudShortcut: "Ctrl+Shift+G", hudPosition: "TopRight", hudOpacity: 0.94 };

function renderPage() {
  return render(<QueryClientProvider client={new QueryClient({ defaultOptions: { queries: { retry: false } } })}><TimerSettingsPage /></QueryClientProvider>);
}

describe("Gamer PC timer settings", () => {
  it("parses warning minutes strictly", () => {
    expect(parseWarningMinutes("2, 15,10")).toEqual([15, 10, 2]);
    expect(parseWarningMinutes("")).toEqual([]);
    expect(parseWarningMinutes("5, 5")).toBeNull();
    expect(parseWarningMinutes("0")).toBeNull();
    expect(parseWarningMinutes("1.5")).toBeNull();
  });

  it("loads the current settings and saves the edited schedule and position", async () => {
    vi.mocked(apiClient.get).mockResolvedValue({ data: defaults });
    vi.mocked(apiClient.put).mockImplementation(async (_url, body) => ({ data: body }));
    renderPage();
    const minutes = await screen.findByLabelText("Warning times");
    expect((minutes as HTMLInputElement).value).toBe("15, 10, 5, 4, 3, 2, 1");
    fireEvent.change(minutes, { target: { value: "20, 5, 1" } });
    fireEvent.change(screen.getByLabelText("Default position"), { target: { value: "BottomLeft" } });
    fireEvent.click(screen.getByRole("button", { name: "Save timer settings" }));
    await waitFor(() => expect(apiClient.put).toHaveBeenCalledWith("/settings/timer", expect.objectContaining({ warningMinutes: [20, 5, 1], hudPosition: "BottomLeft", hudShortcut: "Ctrl+Shift+G" })));
    expect(await screen.findByText(/apply the new settings/)).toBeTruthy();
  });

  it("refuses an invalid schedule without calling the server and shows server validation errors", async () => {
    vi.mocked(apiClient.get).mockResolvedValue({ data: defaults });
    vi.mocked(apiClient.put).mockReset();
    vi.mocked(apiClient.put).mockRejectedValue({ isAxiosError: true, response: { status: 400, data: { message: "The shortcut must be one or more of Ctrl, Alt, Shift or Win plus a letter." } } });
    renderPage();
    const minutes = await screen.findByLabelText("Warning times");
    fireEvent.change(minutes, { target: { value: "5, 5" } });
    fireEvent.click(screen.getByRole("button", { name: "Save timer settings" }));
    expect(await screen.findByText(/different whole minutes/)).toBeTruthy();
    expect(apiClient.put).not.toHaveBeenCalled();
    fireEvent.change(minutes, { target: { value: "5" } });
    fireEvent.change(screen.getByLabelText("Shortcut"), { target: { value: "G" } });
    fireEvent.click(screen.getByRole("button", { name: "Save timer settings" }));
    expect(await screen.findByText(/shortcut must be/)).toBeTruthy();
  });
});
