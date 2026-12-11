import { describe, it, expect, vi, beforeEach, afterEach } from "vitest";
import { render, screen, fireEvent, waitFor } from "@testing-library/react";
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
  posApi: { categories: vi.fn(), createCategory: vi.fn(), products: vi.fn(), createProduct: vi.fn(), updateProduct: vi.fn(), orders: vi.fn(), movements: vi.fn(), quote: vi.fn(), createOrder: vi.fn(), cancelOrder: vi.fn() },
  bookingsApi: { list: vi.fn(), availability: vi.fn(), create: vi.fn(), update: vi.fn(), confirm: vi.fn(), cancel: vi.fn(), convertToSession: vi.fn() },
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
    useAuth.getState().signOut();
  });

  it("explains standalone POS invoicing and payment linkage are pending", () => {
    wrap(<Food />);
    expect(screen.getByText(/Standalone POS invoices and linked payments are unavailable pending approval/)).toBeVisible();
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
    expect(await screen.findByText("No POS products have been added.")).toBeInTheDocument();
    expect(await screen.findByText("No POS orders recorded.")).toBeInTheDocument();

    wrap(<Bookings />);
    expect(await screen.findByText("Bookings")).toBeInTheDocument();

    wrap(<Games />);
    expect(await screen.findByText("Valorant")).toBeInTheDocument();

    wrap(<Tournaments />);
    expect(await screen.findByText("Lan Cup")).toBeInTheDocument();
  });

  it("quotes a valid cart, recovers the same order after the page reopens and refreshes persisted stock", async () => {
    useAuth.getState().signIn("staff", "Cashier");
    const product = { id: "p1", categoryId: "c1", name: "Tea", stockQuantity: 2, isAvailable: true, sellingPrice: 12 };
    const order = {
      id: "o1", orderNumber: "POS-123", totalAmount: 13, paymentStatus: "PAID" as const, paymentMethod: "CASH",
      createdAtUtc: "2026-12-10T12:00:00Z",
      items: [{ id: "l1", productId: "p1", productNameSnapshot: "Tea", quantity: 1, unitPriceSnapshot: 13, lineTotal: 13 }],
    };
    vi.mocked(posApi.categories).mockResolvedValue([]);
    vi.mocked(posApi.movements).mockResolvedValue([]);
    vi.mocked(posApi.products).mockResolvedValueOnce([product]).mockResolvedValue([{ ...product, stockQuantity: 0 }]);
    vi.mocked(posApi.orders).mockResolvedValueOnce([]).mockResolvedValue([order]);
    vi.mocked(posApi.quote).mockResolvedValue({
      items: [{ productId: "p1", productName: "Tea", quantity: 1, unitPrice: 13, lineTotal: 13 }],
      totalAmount: 13,
    });
    vi.mocked(posApi.createOrder)
      .mockRejectedValueOnce(new Error("Connection lost"))
      .mockResolvedValueOnce({ ...order, orderNumber: "" })
      .mockImplementationOnce(async ({ requestId }) => ({ ...order, id: requestId }));
    const { unmount } = wrap(<Food />);

    const quantity = await screen.findByRole("spinbutton", { name: "Quantity for Tea" });
    expect(screen.queryByRole("button", { name: "Restock" })).toBeNull();
    expect(screen.queryByRole("button", { name: "Add product" })).toBeNull();
    fireEvent.change(quantity, { target: { value: "3" } });
    expect(screen.getByRole("alert")).toHaveTextContent("within the available stock");
    expect(screen.getByRole("button", { name: "Create POS order" })).toBeDisabled();
    expect(posApi.quote).not.toHaveBeenCalled();
    fireEvent.change(quantity, { target: { value: "1" } });
    expect(await screen.findByText(/Order total/)).toHaveTextContent("13");
    const submit = screen.getByRole("button", { name: "Create POS order" });
    fireEvent.click(submit);
    fireEvent.click(submit);
    await screen.findByRole("button", { name: "Retry POS order" });
    unmount();
    wrap(<Food />);
    fireEvent.click(await screen.findByRole("button", { name: "Retry POS order" }));
    expect(await screen.findByText(/server did not confirm the POS order/i)).toBeInTheDocument();
    expect(screen.queryByText(/POS-123 · PAID/)).toBeNull();
    fireEvent.click(await screen.findByRole("button", { name: "Retry POS order" }));
    await waitFor(() => expect(posApi.createOrder).toHaveBeenCalledTimes(3));
    expect(vi.mocked(posApi.createOrder).mock.calls[1][0]).toEqual(vi.mocked(posApi.createOrder).mock.calls[0][0]);
    expect(vi.mocked(posApi.createOrder).mock.calls[2][0]).toEqual(vi.mocked(posApi.createOrder).mock.calls[0][0]);
    expect(vi.mocked(posApi.createOrder).mock.calls[0][0].expectedTotal).toBe(13);
    expect(await screen.findByText(/POS-123 · PAID/)).toBeInTheDocument();
    expect(await screen.findByText("Out of stock")).toBeInTheDocument();
    expect(screen.getByText("POS-123")).toBeInTheDocument();
    expect(screen.queryByRole("button", { name: "Cancel" })).toBeNull();
  });

  it("shows a loading state and an actionable permission failure for the POS catalog", async () => {
    vi.mocked(posApi.categories).mockResolvedValue([]);
    vi.mocked(posApi.orders).mockResolvedValue([]);
    vi.mocked(posApi.movements).mockResolvedValue([]);
    let rejectCatalog!: (error: unknown) => void;
    vi.mocked(posApi.products).mockReturnValueOnce(new Promise((_, reject) => { rejectCatalog = reject; }))
      .mockResolvedValueOnce([]);
    wrap(<Food />);
    expect(screen.getAllByRole("status", { name: "Loading" }).length).toBeGreaterThan(0);
    await waitFor(() => expect(rejectCatalog).toBeTypeOf("function"));
    rejectCatalog({ isAxiosError: true, response: { status: 403 } });
    expect(await screen.findByText(/Products · You don't have permission/)).toBeInTheDocument();
    fireEvent.click(screen.getByRole("button", { name: "Retry" }));
    expect(await screen.findByText("No POS products have been added.")).toBeInTheDocument();
  });

  it("restocks a product without resubmitting cached catalog fields", async () => {
    const product = { id: "p1", categoryId: "c1", name: "Tea", stockQuantity: 2, isAvailable: true, sellingPrice: 12 };
    vi.mocked(posApi.categories).mockResolvedValue([]);
    vi.mocked(posApi.orders).mockResolvedValue([]);
    vi.mocked(posApi.movements).mockResolvedValue([]);
    vi.mocked(posApi.products).mockResolvedValue([product]);
    vi.mocked(posApi.updateProduct).mockResolvedValue({ ...product, stockQuantity: 5 });
    const prompt = vi.spyOn(window, "prompt").mockReturnValueOnce("-3").mockReturnValueOnce("3");
    try {
      wrap(<Food />);
      fireEvent.click(await screen.findByRole("button", { name: "Restock" }));
      expect(screen.getByRole("alert")).toHaveTextContent("positive whole restock quantity");
      expect(posApi.updateProduct).not.toHaveBeenCalled();
      fireEvent.click(screen.getByRole("button", { name: "Restock" }));
      expect(await screen.findByText("Inventory updated.")).toBeInTheDocument();
      expect(posApi.updateProduct).toHaveBeenCalledExactlyOnceWith("p1", { restockDelta: 3, reason: "Manual restock" });
    } finally {
      prompt.mockRestore();
    }
  });

  it("requires a cancelled order in the response before reporting restored stock", async () => {
    const order = {
      id: "o1", orderNumber: "POS-CANCEL", totalAmount: 12, paymentStatus: "PAID" as const,
      paymentMethod: "CASH", createdAtUtc: "2026-12-10T12:00:00Z", items: [],
    };
    vi.mocked(posApi.categories).mockResolvedValue([]);
    vi.mocked(posApi.products).mockResolvedValue([]);
    vi.mocked(posApi.movements).mockResolvedValue([]);
    vi.mocked(posApi.orders).mockResolvedValue([order]);
    vi.mocked(posApi.cancelOrder).mockResolvedValueOnce(order);
    const prompt = vi.spyOn(window, "prompt").mockReturnValue("Customer cancelled");
    try {
      wrap(<Food />);
      fireEvent.click(await screen.findByRole("button", { name: "Cancel" }));
      expect(await screen.findByText(/Order cancellation could not be confirmed/)).toBeInTheDocument();
      expect(screen.queryByText("Order cancelled and stock restored.")).toBeNull();
      expect(posApi.cancelOrder).toHaveBeenCalledExactlyOnceWith("o1", "Customer cancelled");
    } finally {
      prompt.mockRestore();
    }
  });

  it("shows the server stock conflict and refreshes the catalog without confirming an order", async () => {
    const product = { id: "p1", categoryId: "c1", name: "Tea", stockQuantity: 1, isAvailable: true, sellingPrice: 12 };
    vi.mocked(posApi.categories).mockResolvedValue([]);
    vi.mocked(posApi.movements).mockResolvedValue([]);
    vi.mocked(posApi.products).mockResolvedValueOnce([product]).mockResolvedValue([{ ...product, stockQuantity: 0 }]);
    vi.mocked(posApi.orders).mockResolvedValue([]);
    vi.mocked(posApi.quote).mockResolvedValue({ items: [], totalAmount: 12 });
    vi.mocked(posApi.createOrder).mockRejectedValueOnce({
      isAxiosError: true,
      response: { status: 409, data: { code: "INSUFFICIENT_STOCK", message: "Insufficient stock for Tea (available: 0)." } },
    });
    wrap(<Food />);
    fireEvent.change(await screen.findByRole("spinbutton", { name: "Quantity for Tea" }), { target: { value: "1" } });
    await screen.findByText(/Order total/);
    fireEvent.click(screen.getByRole("button", { name: "Create POS order" }));
    expect(await screen.findByText("Insufficient stock for Tea (available: 0).")).toBeInTheDocument();
    expect(await screen.findByText("Out of stock")).toBeInTheDocument();
    expect(screen.getByRole("button", { name: "Create POS order" })).toBeDisabled();
    expect(screen.queryByText(/· PAID ·/)).toBeNull();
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

  it("Bookings checks availability, edits booking, and surfaces 409 conflict slots cleanly", async () => {
    const startIso = new Date(Date.now() + 2 * 3600_000).toISOString();
    const endIso = new Date(Date.now() + 3 * 3600_000).toISOString();
    const bookingRow = {
      id: "bk-1",
      customerId: "cust-1",
      customer: { name: "Alice" },
      deviceId: "dev-1",
      device: { displayName: "PC 01", deviceCode: "PC01" },
      startTimeUtc: startIso,
      durationMinutes: 60,
      endTimeUtc: endIso,
      status: "PENDING" as const,
      notes: "Window seat",
    };

    const { apiClient } = await import("../../../../src/services/api");
    vi.mocked(apiClient.get).mockImplementation((url: string) => {
      if (url === "/customers") return Promise.resolve({ data: [{ id: "cust-1", name: "Alice", isActive: true }] }) as never;
      if (url === "/devices") return Promise.resolve({ data: [{ id: "dev-1", deviceCode: "PC01", displayName: "PC 01", registrationStatus: "APPROVED" }] }) as never;
      return Promise.resolve({ data: [] }) as never;
    });

    vi.mocked(bookingsApi.list).mockResolvedValue([bookingRow]);
    vi.mocked(bookingsApi.availability).mockResolvedValue({
      startTimeUtc: startIso,
      endTimeUtc: endIso,
      durationMinutes: 60,
      stations: [
        {
          deviceId: "dev-1",
          deviceCode: "PC01",
          displayName: "PC 01",
          isMaintenance: false,
          available: false,
          unavailableReason: "Selected station already has a pending booking.",
          conflicts: [
            {
              source: "BOOKING",
              referenceId: "bk-1",
              deviceId: "dev-1",
              status: "PENDING",
              startTimeUtc: startIso,
              endTimeUtc: endIso,
              customerName: "Alice",
            },
          ],
        },
      ],
    });
    vi.mocked(bookingsApi.update).mockResolvedValue({ ...bookingRow, durationMinutes: 90, notes: "Extended" });

    wrap(<Bookings />);
    expect(await screen.findByRole("button", { name: "Edit" })).toBeInTheDocument();

    // Selecting PC 01 shows live conflict feedback before submit
    fireEvent.change(screen.getByLabelText("Station"), { target: { value: "dev-1" } });
    expect(await screen.findByText(/Slot conflict on PC 01/i)).toBeInTheDocument();

    // Attempting submit while station is unavailable blocks create call and alerts operator
    fireEvent.change(screen.getByLabelText("Customer"), { target: { value: "cust-1" } });
    expect(screen.getByRole("button", { name: "Create booking" })).toBeDisabled();
    fireEvent.click(screen.getByRole("button", { name: "Create booking" }));
    expect(bookingsApi.create).not.toHaveBeenCalled();

    vi.mocked(bookingsApi.availability).mockResolvedValueOnce({
      startTimeUtc: startIso, endTimeUtc: endIso, durationMinutes: 60, stations: [],
    });
    fireEvent.click(screen.getByRole("button", { name: "Check availability" }));
    expect(await screen.findByText(/Availability could not be confirmed/)).toBeInTheDocument();
    expect(screen.getByRole("button", { name: "Create booking" })).toBeDisabled();
    expect(bookingsApi.create).not.toHaveBeenCalled();

    // Edit existing booking when availability check excluding self passes
    vi.mocked(bookingsApi.availability).mockResolvedValue({
      startTimeUtc: startIso,
      endTimeUtc: endIso,
      durationMinutes: 90,
      stations: [{ deviceId: "dev-1", deviceCode: "PC01", displayName: "PC 01", isMaintenance: false, available: true, unavailableReason: null, conflicts: [] }],
    });
    fireEvent.click(screen.getByRole("button", { name: "Edit" }));
    fireEvent.change(screen.getByLabelText("Booking duration minutes"), { target: { value: "90" } });
    await waitFor(() => expect(screen.getByRole("button", { name: "Save booking changes" })).toBeEnabled());
    fireEvent.click(screen.getByRole("button", { name: "Save booking changes" }));

    await waitFor(() => expect(bookingsApi.update).toHaveBeenCalledWith("bk-1", expect.objectContaining({ durationMinutes: 90 })));
    expect(await screen.findByText(/Booking updated/i)).toBeInTheDocument();

    fireEvent.change(screen.getByLabelText("Filter bookings by customer"), { target: { value: "cust-1" } });
    fireEvent.change(screen.getByLabelText("Filter bookings by station"), { target: { value: "dev-1" } });
    await waitFor(() =>
      expect(bookingsApi.list).toHaveBeenCalledWith(expect.objectContaining({ customerId: "cust-1", deviceId: "dev-1" }))
    );
  });

  it("shows the order reference and the cancellation context on stock reversals", async () => {
    vi.mocked(posApi.categories).mockResolvedValue([]);
    vi.mocked(posApi.products).mockResolvedValue([]);
    vi.mocked(posApi.orders).mockResolvedValue([{
      id: "known-order", orderNumber: "POS-TRACE", totalAmount: 12, paymentStatus: "CANCELLED",
      paymentMethod: "CASH", createdAtUtc: "2026-12-10T12:00:00Z", items: [],
    }]);
    const reversal = { productId: "p1", movementType: "REVERSAL", quantityDelta: 1,
      reason: "Operator note", occurredAtUtc: "2026-12-10T12:00:00Z" };
    vi.mocked(posApi.movements).mockResolvedValue([
      { ...reversal, id: "m1", referenceId: "known-order" },
      { ...reversal, id: "m2", referenceId: "older-order" },
    ]);
    wrap(<Food />);
    expect(await screen.findByText("older-order")).toBeInTheDocument();
    expect(screen.getAllByText("POS-TRACE")).toHaveLength(2);
    expect(screen.getAllByText("Order cancellation · Operator note")).toHaveLength(2);
  });
});
