import { describe, it, expect, vi, beforeEach, afterEach } from "vitest";
import { act, render, screen, fireEvent, waitFor } from "@testing-library/react";
import { QueryClient, QueryClientProvider } from "@tanstack/react-query";
import { MemoryRouter } from "react-router-dom";
import { useAuth } from "../../../../shared-ui/src/store";
import { CashDrawer } from "../operations/CashDrawer";
import { Expenses } from "../operations/Expenses";
import { OffersPage } from "../settings/pages/OffersPage";
import { Food } from "../food/pages/Food";
import { Bookings } from "../bookings/pages/Bookings";
import { Games } from "../games/pages/Games";
import { Tournaments } from "../tournaments/pages/Tournaments";
import {
  cashDrawerApi,
  expensesApi,
  offersApi,
  posApi,
  bookingsApi,
  gamesApi,
  tournamentsApi,
} from "../../services/modulesApi";

vi.mock("../../services/modulesApi", () => ({
  cashDrawerApi: { current: vi.fn(), shifts: vi.fn(), reconciliation: vi.fn().mockResolvedValue(null), open: vi.fn(), move: vi.fn(), close: vi.fn() },
  expensesApi: { categories: vi.fn(), createCategory: vi.fn(), list: vi.fn(), create: vi.fn(), reverse: vi.fn() },
  offersApi: { list: vi.fn(), create: vi.fn(), toggle: vi.fn(), applyToInvoice: vi.fn() },
  posApi: { categories: vi.fn(), createCategory: vi.fn(), products: vi.fn(), createProduct: vi.fn(), updateProduct: vi.fn(), orders: vi.fn(), movements: vi.fn(), createOrder: vi.fn(), cancelOrder: vi.fn() },
  bookingsApi: { list: vi.fn(), create: vi.fn(), confirm: vi.fn(), cancel: vi.fn(), convertToSession: vi.fn() },
  gamesApi: { list: vi.fn(), create: vi.fn(), update: vi.fn() },
  tournamentsApi: { list: vi.fn(), create: vi.fn(), registerParticipant: vi.fn(), removeParticipant: vi.fn(), updateStatus: vi.fn(), recordResult: vi.fn() },
}));

vi.mock("../../../../src/services/api", () => ({
  apiClient: { get: vi.fn().mockResolvedValue({ data: [] }) },
}));

function wrap(ui: React.ReactElement) {
  const client = new QueryClient({ defaultOptions: { queries: { retry: false } } });
  return render(
    <MemoryRouter>
      <QueryClientProvider client={client}>{ui}</QueryClientProvider>
    </MemoryRouter>,
  );
}

describe("Server-backed business modules", () => {
  beforeEach(() => {
    vi.clearAllMocks();
    useAuth.getState().signIn("manager", "Manager");
  });

  afterEach(() => {
    // The mounted CashDrawer subscribes to this store. Keep the test-only
    // logout inside React's update boundary so it cannot leak an act warning.
    act(() => useAuth.getState().signOut());
  });

  it("CashDrawer opens a shift via API", async () => {
    vi.mocked(cashDrawerApi.current).mockResolvedValue(null);
    vi.mocked(cashDrawerApi.shifts).mockResolvedValue([]);
    vi.mocked(cashDrawerApi.open).mockResolvedValue({
      id: "s1", openingBalance: 500, expectedClosingCash: 500, actualClosingCash: null, discrepancy: null,
      status: "OPEN", notes: null, openedAtUtc: new Date().toISOString(), closedAtUtc: null, movements: [],
    });

    wrap(<CashDrawer />);
    fireEvent.click(await screen.findByRole("button", { name: "Open shift" }));
    await waitFor(() => expect(cashDrawerApi.open).toHaveBeenCalledWith(500, undefined));
    await screen.findByText("Cash drawer shift opened.");
  });

  it("Expenses renders server data and filters", async () => {
    vi.mocked(expensesApi.categories).mockResolvedValue([{ id: "c1", name: "Power", isActive: true }]);
    vi.mocked(expensesApi.list).mockResolvedValue([
      { id: "e1", categoryId: "c1", category: { name: "Power" }, amount: 1500, description: "UPS", expenseDateUtc: new Date().toISOString(), status: "RECORDED" },
    ]);

    wrap(<Expenses />);
    expect(await screen.findByText("UPS")).toBeInTheDocument();
  });

  it("OffersPage toggles active status via API", async () => {
    vi.mocked(offersApi.list).mockResolvedValue([
      { id: "o1", name: "Weekend", code: "WKND", discountType: "PERCENTAGE", discountValue: 10, validFromUtc: new Date().toISOString(), validToUtc: new Date().toISOString(), isActive: true },
    ]);
    vi.mocked(offersApi.toggle).mockResolvedValue({
      id: "o1", name: "Weekend", code: "WKND", discountType: "PERCENTAGE", discountValue: 10, validFromUtc: new Date().toISOString(), validToUtc: new Date().toISOString(), isActive: false,
    });

    wrap(<OffersPage />);
    fireEvent.click(await screen.findByRole("button", { name: "Disable" }));
    await waitFor(() => expect(offersApi.toggle).toHaveBeenCalledWith("o1", false));
  });

  it("Food, Bookings, Games, and Tournaments render server records cleanly", async () => {
    vi.mocked(posApi.categories).mockResolvedValue([]);
    vi.mocked(posApi.products).mockResolvedValue([]);
    vi.mocked(posApi.orders).mockResolvedValue([]);
    vi.mocked(posApi.movements).mockResolvedValue([]);
    vi.mocked(bookingsApi.list).mockResolvedValue([]);
    vi.mocked(gamesApi.list).mockResolvedValue([{ id: "g1", title: "Valorant", category: "FPS", publisher: "Riot", isAvailable: true, supportedDevices: [] }]);
    vi.mocked(tournamentsApi.list).mockResolvedValue([{ id: "t1", name: "Lan Cup", gameId: "g1", game: { title: "Valorant" }, scheduledAtUtc: new Date().toISOString(), maxParticipants: 16, status: "OPEN", participants: [] }]);

    wrap(<Food />);
    expect(await screen.findByText("Food & POS")).toBeInTheDocument();

    wrap(<Bookings />);
    expect(await screen.findByText("Bookings")).toBeInTheDocument();

    wrap(<Games />);
    expect(await screen.findByText("Valorant")).toBeInTheDocument();

    wrap(<Tournaments />);
    expect(await screen.findByText("Lan Cup")).toBeInTheDocument();
  });

  it("CashDrawer shows daily reconciliation totals and blocks duplicate close on cancel", async () => {
    vi.spyOn(window, "confirm").mockReturnValue(false);
    vi.mocked(cashDrawerApi.current).mockResolvedValue({
      id: "shift-1",
      openingBalance: 500,
      expectedClosingCash: 750,
      actualClosingCash: null,
      discrepancy: null,
      status: "OPEN",
      notes: null,
      openedAtUtc: new Date().toISOString(),
      closedAtUtc: null,
      openedByUser: { username: "cashier" },
      movements: [],
    });
    vi.mocked(cashDrawerApi.shifts).mockResolvedValue([]);
    vi.mocked(cashDrawerApi.reconciliation).mockResolvedValue({
      dateUtc: new Date().toISOString(),
      activeShift: {
        shiftId: "shift-1",
        status: "OPEN",
        openedAtUtc: new Date().toISOString(),
        closedAtUtc: null,
        openingBalance: 500,
        cashReceived: 300,
        cashRefunded: 50,
        additions: 0,
        withdrawals: 0,
        expectedClosingCash: 750,
        actualClosingCash: null,
        discrepancy: null,
      },
      shiftsCount: 1,
      openShiftsCount: 1,
      closedShiftsCount: 0,
      totalOpeningCash: 500,
      totalCashReceived: 300,
      totalCashRefunded: 50,
      totalAdditions: 0,
      totalWithdrawals: 0,
      expectedNetCash: 750,
      totalActualClosingCash: 0,
      totalDiscrepancy: 0,
    });

    wrap(<CashDrawer />);
    expect(await screen.findByText("Today cash received")).toBeInTheDocument();
    await screen.findByPlaceholderText("Actual counted cash");
    expect(screen.getAllByText(/750/).length).toBeGreaterThan(0);

    fireEvent.change(screen.getByPlaceholderText("Actual counted cash"), { target: { value: "750" } });
    fireEvent.click(screen.getByRole("button", { name: "Close shift" }));
    expect(cashDrawerApi.close).not.toHaveBeenCalled();
  });

  it("CashDrawer hides movement adjustments for Cashier role", async () => {
    useAuth.getState().signIn("cashier1", "Cashier");
    vi.mocked(cashDrawerApi.current).mockResolvedValue({
      id: "shift-2",
      openingBalance: 500,
      expectedClosingCash: 500,
      actualClosingCash: null,
      discrepancy: null,
      status: "OPEN",
      notes: null,
      openedAtUtc: new Date().toISOString(),
      closedAtUtc: null,
      openedByUser: { username: "cashier1" },
      movements: [],
    });
    vi.mocked(cashDrawerApi.shifts).mockResolvedValue([]);
    vi.mocked(cashDrawerApi.reconciliation).mockResolvedValue(null as never);

    wrap(<CashDrawer />);
    expect(await screen.findByText(/Cash adjustments \(additions\/withdrawals\) require Manager or Owner authorization/)).toBeInTheDocument();
    expect(screen.queryByRole("button", { name: "Record movement" })).not.toBeInTheDocument();
  });
});
