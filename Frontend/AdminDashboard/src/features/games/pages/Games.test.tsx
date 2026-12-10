import { beforeEach, describe, expect, it, vi } from "vitest";
import { fireEvent, render, screen, waitFor } from "@testing-library/react";
import { QueryClient, QueryClientProvider } from "@tanstack/react-query";
import { Games } from "./Games";
import { gamesApi } from "../../../services/modulesApi";
import { apiClient } from "../../../../../src/services/api";

vi.mock("../../../services/modulesApi", () => ({ gamesApi: { list: vi.fn(), create: vi.fn(), update: vi.fn() } }));
vi.mock("../../../../../src/services/api", () => ({ apiClient: { get: vi.fn() } }));

const game = { id: "game-1", title: "Puzzle", category: "Strategy", publisher: null, isAvailable: false, supportedDevices: [] };
function renderGames() {
  const client = new QueryClient({ defaultOptions: { queries: { retry: false } } });
  return render(<QueryClientProvider client={client}><Games /></QueryClientProvider>);
}

describe("Game library form", () => {
  beforeEach(() => {
    vi.resetAllMocks();
    vi.mocked(gamesApi.list).mockResolvedValue([game]);
    vi.mocked(gamesApi.update).mockResolvedValue(game);
    vi.mocked(apiClient.get).mockResolvedValue({ data: [] });
  });

  it.each(["cancel", "save"])("clears the edited game's availability and category after %s", async action => {
    renderGames();
    fireEvent.click(await screen.findByRole("button", { name: "Edit" }));
    expect(screen.getByLabelText("Available")).not.toBeChecked();
    expect(screen.getByPlaceholderText("Category (e.g. FPS, MOBA)")).toHaveValue("Strategy");
    fireEvent.click(screen.getByRole("button", { name: action === "save" ? "Save game" : "Cancel edit" }));
    await waitFor(() => expect(screen.getByRole("button", { name: "Add game" })).toBeInTheDocument());
    expect(screen.getByLabelText("Available")).toBeChecked();
    expect(screen.getByPlaceholderText("Category (e.g. FPS, MOBA)")).toHaveValue("FPS");
    expect(screen.getByPlaceholderText("Game title")).toHaveValue("");
  });

  it("does not save game mappings when the approved PC list failed to load, and permits retry", async () => {
    vi.mocked(apiClient.get).mockRejectedValueOnce(new Error("offline")).mockResolvedValueOnce({ data: [] });
    renderGames();
    expect(await screen.findByRole("alert")).toHaveTextContent("Could not load supported PCs");
    expect(screen.getByRole("button", { name: "Add game" })).toBeDisabled();
    fireEvent.click(screen.getByRole("button", { name: "Retry supported PCs" }));
    await waitFor(() => expect(screen.getByRole("button", { name: "Add game" })).toBeEnabled());
  });

  it("blocks an edit that would silently remove an assignment missing from the approved PC list", async () => {
    vi.mocked(gamesApi.list).mockResolvedValue([{ ...game, supportedDevices: [{ deviceId: "previous-pc" }] }]);
    renderGames();
    fireEvent.click(await screen.findByRole("button", { name: "Edit" }));
    expect(await screen.findByRole("alert")).toHaveTextContent("assignments to PCs");
    expect(screen.getByRole("button", { name: "Save game" })).toBeDisabled();
    expect(gamesApi.update).not.toHaveBeenCalled();
  });
});
