import { apiClient } from "../../../src/services/api";

export interface CashDrawerMovementDto {
  id: string;
  shiftId: string;
  movementType: "ADDITION" | "WITHDRAWAL" | "PAYMENT";
  amount: number;
  reason: string;
  occurredAtUtc: string;
}

export interface CashDrawerShiftDto {
  id: string;
  openingBalance: number;
  expectedClosingCash: number;
  actualClosingCash: number | null;
  discrepancy: number | null;
  status: "OPEN" | "CLOSED";
  notes: string | null;
  openedAtUtc: string;
  closedAtUtc: string | null;
  openedByUser?: { username: string };
  closedByUser?: { username: string };
  movements: CashDrawerMovementDto[];
}

export interface ExpenseCategoryDto { id: string; name: string; isActive: boolean; }
export interface ExpenseDto {
  id: string;
  categoryId: string;
  category?: { name: string };
  amount: number;
  description: string;
  expenseDateUtc: string;
  status: "RECORDED" | "REVERSED";
  reversalReason?: string | null;
  staffUser?: { username: string };
}

export interface OfferDto {
  id: string;
  name: string;
  code: string;
  discountType: "PERCENTAGE" | "FIXED";
  discountValue: number;
  validFromUtc: string;
  validToUtc: string;
  isActive: boolean;
}

export interface PosCategoryDto { id: string; name: string; isActive: boolean; }
export interface PosProductDto {
  id: string;
  categoryId: string;
  category?: { name: string; isActive?: boolean };
  name: string;
  sellingPrice: number;
  stockQuantity: number;
  isAvailable: boolean;
}
export interface PosOrderItemDto {
  id: string;
  productId: string;
  productNameSnapshot: string;
  unitPriceSnapshot: number;
  quantity: number;
  lineTotal: number;
}
export interface PosOrderDto {
  id: string;
  customerId?: string | null;
  customer?: { name: string } | null;
  orderNumber: string;
  totalAmount: number;
  paymentMethod: string;
  paymentStatus: "PAID" | "CANCELLED";
  cancellationReason?: string | null;
  createdAtUtc: string;
  items: PosOrderItemDto[];
}
export interface PosOrderLineInput { productId: string; quantity: number; }
export interface PosOrderInput {
  items: PosOrderLineInput[];
  paymentMethod: string;
  customerId?: string;
  requestId: string;
  expectedTotal: number;
}
export interface PosQuoteDto {
  items: { productId: string; productName: string; quantity: number; unitPrice: number; lineTotal: number }[];
  totalAmount: number;
}
export interface PosStockMovementDto {
  id: string;
  productId: string;
  product?: { name: string };
  movementType: string;
  quantityDelta: number;
  reason: string;
  referenceId?: string | null;
  occurredAtUtc: string;
}

export interface StationBookingDto {
  id: string;
  customerId: string;
  customer?: { name: string; phone?: string | null };
  deviceId: string;
  device?: { displayName: string; deviceCode: string };
  startTimeUtc: string;
  durationMinutes: number;
  endTimeUtc: string;
  status: "PENDING" | "CONFIRMED" | "CANCELLED" | "CONVERTED";
  convertedSessionId?: string | null;
  notes?: string | null;
}

export interface BookingConflictSlotDto {
  source: "BOOKING" | "ACTIVE_SESSION" | string;
  referenceId: string;
  deviceId: string;
  status: string;
  startTimeUtc: string;
  endTimeUtc: string;
  customerName?: string | null;
}

export interface StationAvailabilityDto {
  deviceId: string;
  deviceCode: string;
  displayName: string;
  isMaintenance: boolean;
  available: boolean;
  unavailableReason?: string | null;
  conflicts: BookingConflictSlotDto[];
}

export interface BookingAvailabilityResponseDto {
  startTimeUtc: string;
  endTimeUtc: string;
  durationMinutes: number;
  stations: StationAvailabilityDto[];
}

export interface GameDto {
  id: string;
  title: string;
  category: string;
  publisher?: string | null;
  isAvailable: boolean;
  supportedDevices: { deviceId: string; device?: { displayName: string; deviceCode: string } }[];
}

export interface TournamentParticipantDto {
  id: string;
  customerId?: string | null;
  participantName: string;
  placement?: number | null;
  scoreNotes?: string | null;
}
export interface TournamentDto {
  id: string;
  name: string;
  gameId: string;
  game?: { title: string };
  scheduledAtUtc: string;
  maxParticipants: number;
  status: "SCHEDULED" | "OPEN" | "IN_PROGRESS" | "COMPLETED" | "CANCELLED";
  winnerParticipantId?: string | null;
  resultNotes?: string | null;
  participants: TournamentParticipantDto[];
}

export interface CashDrawerShiftReconciliationDto {
  shiftId: string;
  status: string;
  openedAtUtc: string;
  closedAtUtc: string | null;
  openedByUsername?: string | null;
  closedByUsername?: string | null;
  openingBalance: number;
  cashReceived: number;
  cashRefunded: number;
  additions: number;
  withdrawals: number;
  expectedClosingCash: number;
  actualClosingCash: number | null;
  discrepancy: number | null;
}

export interface CashDrawerReconciliationDto {
  dateUtc: string;
  activeShift: CashDrawerShiftReconciliationDto | null;
  shiftsCount: number;
  openShiftsCount: number;
  closedShiftsCount: number;
  totalOpeningCash: number;
  totalCashReceived: number;
  totalCashRefunded: number;
  totalAdditions: number;
  totalWithdrawals: number;
  expectedNetCash: number;
  totalActualClosingCash: number;
  totalDiscrepancy: number;
}

export const cashDrawerApi = {
  current: () => apiClient.get<CashDrawerShiftDto | null>("/cash-drawer/current").then(r => r.data),
  shifts: () => apiClient.get<CashDrawerShiftDto[]>("/cash-drawer/shifts").then(r => r.data),
  reconciliation: (shiftId?: string, dateUtc?: string) =>
    apiClient.get<CashDrawerReconciliationDto>("/cash-drawer/reconciliation", { params: { shiftId, dateUtc } }).then(r => r.data),
  open: (openingBalance: number, notes?: string) => apiClient.post<CashDrawerShiftDto>("/cash-drawer/shifts/open", { openingBalance, notes }).then(r => r.data),
  move: (id: string, movementType: "ADDITION" | "WITHDRAWAL", amount: number, reason: string) =>
    apiClient.post(`/cash-drawer/shifts/${id}/movements`, { movementType, amount, reason }).then(r => r.data),
  close: (id: string, actualClosingCash: number, notes?: string) =>
    apiClient.post<CashDrawerShiftDto>(`/cash-drawer/shifts/${id}/close`, { actualClosingCash, notes }).then(r => r.data),
};

export const expensesApi = {
  categories: () => apiClient.get<ExpenseCategoryDto[]>("/expenses/categories").then(r => r.data),
  createCategory: (name: string) => apiClient.post<ExpenseCategoryDto>("/expenses/categories", { name }).then(r => r.data),
  list: (fromUtc?: string, toUtc?: string) => apiClient.get<ExpenseDto[]>("/expenses", { params: { fromUtc, toUtc } }).then(r => r.data),
  create: (payload: { categoryId: string; amount: number; description: string; expenseDateUtc?: string }) =>
    apiClient.post<ExpenseDto>("/expenses", payload).then(r => r.data),
  reverse: (id: string, reason: string) => apiClient.post<ExpenseDto>(`/expenses/${id}/reverse`, { reason }).then(r => r.data),
};

export const offersApi = {
  list: () => apiClient.get<OfferDto[]>("/offers").then(r => r.data),
  create: (payload: { name: string; code: string; discountType: "PERCENTAGE" | "FIXED"; discountValue: number; validFromUtc: string; validToUtc: string }) =>
    apiClient.post<OfferDto>("/offers", payload).then(r => r.data),
  toggle: (id: string, isActive: boolean) => apiClient.patch<OfferDto>(`/offers/${id}/active`, { isActive }).then(r => r.data),
  applyToInvoice: (invoiceId: string, code: string) => apiClient.post(`/billing/invoices/${invoiceId}/apply-offer`, { code }).then(r => r.data),
};

export const posApi = {
  categories: () => apiClient.get<PosCategoryDto[]>("/pos/categories").then(r => r.data),
  createCategory: (name: string) => apiClient.post<PosCategoryDto>("/pos/categories", { name }).then(r => r.data),
  products: () => apiClient.get<PosProductDto[]>("/pos/products").then(r => r.data),
  createProduct: (payload: { categoryId: string; name: string; sellingPrice: number; stockQuantity: number; isAvailable: boolean }) =>
    apiClient.post<PosProductDto>("/pos/products", payload).then(r => r.data),
  updateProduct: (id: string, payload:
    | { name: string; sellingPrice: number; isAvailable: boolean; restockDelta?: number; reason?: string }
    | { restockDelta: number; reason: string }) =>
    apiClient.put<PosProductDto>(`/pos/products/${id}`, payload).then(r => r.data),
  orders: () => apiClient.get<PosOrderDto[]>("/pos/orders").then(r => r.data),
  movements: (productId?: string) => apiClient.get<PosStockMovementDto[]>("/pos/stock-movements", { params: { productId } }).then(r => r.data),
  quote: (items: PosOrderLineInput[], signal?: AbortSignal) =>
    apiClient.post<PosQuoteDto>("/pos/orders/quote", { items }, { signal }).then(r => r.data),
  createOrder: (payload: PosOrderInput) =>
    apiClient.post<PosOrderDto>("/pos/orders", payload).then(r => r.data),
  cancelOrder: (id: string, reason: string) => apiClient.post<PosOrderDto>(`/pos/orders/${id}/cancel`, { reason }).then(r => r.data),
};

export const bookingsApi = {
  list: (filter?: string | { status?: string; fromUtc?: string; toUtc?: string; deviceId?: string; customerId?: string }) => {
    const params = typeof filter === "string" ? { status: filter } : filter;
    return apiClient.get<StationBookingDto[]>("/bookings", { params }).then(r => r.data);
  },
  availability: (params: { startTimeUtc: string; durationMinutes: number; deviceId?: string; excludeBookingId?: string }) =>
    apiClient.get<BookingAvailabilityResponseDto>("/bookings/availability", { params }).then(r => r.data),
  create: (payload: { customerId: string; deviceId: string; startTimeUtc: string; durationMinutes: number; notes?: string }) =>
    apiClient.post<StationBookingDto>("/bookings", payload).then(r => r.data),
  update: (id: string, payload: { customerId: string; deviceId: string; startTimeUtc: string; durationMinutes: number; notes?: string }) =>
    apiClient.put<StationBookingDto>(`/bookings/${id}`, payload).then(r => r.data),
  confirm: (id: string) => apiClient.post<StationBookingDto>(`/bookings/${id}/confirm`).then(r => r.data),
  cancel: (id: string, reason?: string) => apiClient.post<StationBookingDto>(`/bookings/${id}/cancel`, { reason }).then(r => r.data),
  convertToSession: (id: string) => apiClient.post(`/bookings/${id}/convert-session`).then(r => r.data),
};

export const gamesApi = {
  list: (params?: { search?: string; category?: string; availableOnly?: boolean }) =>
    apiClient.get<GameDto[]>("/games", { params }).then(r => r.data),
  create: (payload: { title: string; category: string; publisher?: string; isAvailable: boolean; deviceIds: string[] }) =>
    apiClient.post<GameDto>("/games", payload).then(r => r.data),
  update: (id: string, payload: { title: string; category: string; publisher?: string; isAvailable: boolean; deviceIds: string[] }) =>
    apiClient.put<GameDto>(`/games/${id}`, payload).then(r => r.data),
};

export const tournamentsApi = {
  list: () => apiClient.get<TournamentDto[]>("/tournaments").then(r => r.data),
  create: (payload: { name: string; gameId: string; scheduledAtUtc: string; maxParticipants: number }) =>
    apiClient.post<TournamentDto>("/tournaments", payload).then(r => r.data),
  registerParticipant: (id: string, participantName: string, customerId?: string) =>
    apiClient.post<TournamentParticipantDto>(`/tournaments/${id}/participants`, { participantName, customerId }).then(r => r.data),
  removeParticipant: (id: string, participantId: string) =>
    apiClient.delete(`/tournaments/${id}/participants/${participantId}`),
  updateStatus: (id: string, status: string) =>
    apiClient.patch<TournamentDto>(`/tournaments/${id}/status`, { status }).then(r => r.data),
  recordResult: (id: string, winnerParticipantId?: string, resultNotes?: string) =>
    apiClient.post<TournamentDto>(`/tournaments/${id}/results`, { winnerParticipantId, resultNotes }).then(r => r.data),
};

export const arenaApi = {
  transfers: () => apiClient.get("/arena/transfers").then(r => r.data),
  transfer: (sessionId: string, targetDeviceId: string, reason?: string) =>
    apiClient.post("/arena/transfers", { sessionId, targetDeviceId, reason }).then(r => r.data),
  messages: (deviceId?: string) => apiClient.get("/arena/messages", { params: { deviceId } }).then(r => r.data),
  sendMessage: (deviceId: string, messageText: string) =>
    apiClient.post<{ id: string; deliveryStatus: "DELIVERED" | "FAILED"; failureReason?: string | null }>("/arena/messages", { deviceId, messageText }).then(r => r.data),
};
