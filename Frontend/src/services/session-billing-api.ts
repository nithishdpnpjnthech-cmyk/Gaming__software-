import { apiClient } from './api';
import type { Receipt } from '../../shared-ui/src/ReceiptDialog';
import type {
  CustomerSummary,
  GamingSession,
  InvoiceDetail,
  PaymentHistoryRecord,
  PriceQuote,
  SessionPackage,
  SessionRate,
  StartSessionRequest,
} from '../types';

export type QuoteValidationResult = {
  valid: boolean;
  expired: boolean;
  reason: string | null;
  secondsRemaining: number | null;
};

export const PREPAID_WALLET_STATUS = {
  available: true,
  label: 'Prepaid Wallet',
  detail: 'Prepaid customer wallets are persisted in PostgreSQL with idempotent cash top-ups, invoice debits, and refunds.',
} as const;

export function createIdempotencyKey(): string {
  if (typeof crypto !== 'undefined' && typeof crypto.randomUUID === 'function') {
    return crypto.randomUUID();
  }
  return `${Date.now()}-${Math.random().toString(36).slice(2)}`;
}

export function validateServerQuote(
  quote: PriceQuote | null,
  expected: {
    pricingType: 'HOURLY' | 'PACKAGE';
    durationMinutes: number;
    rateId?: string | null;
    packageId?: string | null;
  },
  nowMs: number,
): QuoteValidationResult {
  if (expected.pricingType === 'HOURLY' && (!Number.isFinite(expected.durationMinutes) || expected.durationMinutes < 1 || expected.durationMinutes > 720)) {
    return {
      valid: false,
      expired: false,
      reason: 'Duration must be between 1 and 720 minutes.',
      secondsRemaining: null,
    };
  }
  if (expected.pricingType === 'HOURLY' && !Number.isInteger(expected.durationMinutes)) {
    return {
      valid: false,
      expired: false,
      reason: 'Duration must be a whole number of minutes.',
      secondsRemaining: null,
    };
  }

  if (!quote || typeof quote.totalAmount !== 'number' || !Number.isFinite(quote.totalAmount)) {
    return { valid: false, expired: false, reason: 'A valid server price quote is required.', secondsRemaining: null };
  }

  if (!quote.quoteReference || !quote.quoteReference.trim()) {
    return {
      valid: false,
      expired: false,
      reason: 'Quote reference is missing. Refresh the quote before starting the session.',
      secondsRemaining: null,
    };
  }

  if (quote.pricingType && quote.pricingType.toUpperCase() !== expected.pricingType) {
    return { valid: false, expired: false, reason: 'Quote pricing type does not match selection.', secondsRemaining: null };
  }
  if (quote.rateTypeApplied) {
    const isPackageQuote = quote.rateTypeApplied.toUpperCase() === 'PACKAGE';
    if ((expected.pricingType === 'PACKAGE') !== isPackageQuote) {
      return { valid: false, expired: false, reason: 'Quote pricing type does not match selection.', secondsRemaining: null };
    }
  }

  if (expected.pricingType === 'HOURLY' && expected.rateId && quote.rateId && quote.rateId !== expected.rateId) {
    return { valid: false, expired: false, reason: 'Selected hourly rate no longer matches the quote. Refresh the quote before starting.', secondsRemaining: null };
  }

  if (expected.pricingType === 'PACKAGE' && expected.packageId && quote.packageId && quote.packageId !== expected.packageId) {
    return { valid: false, expired: false, reason: 'Selected package no longer matches the quote. Refresh the quote before starting.', secondsRemaining: null };
  }

  if (typeof quote.durationMinutes === 'number' && quote.durationMinutes !== expected.durationMinutes) {
    return { valid: false, expired: false, reason: 'Quote duration does not match selection.', secondsRemaining: null };
  }

  if (quote.quoteExpiresAtUtc) {
    const expiresMs = Date.parse(quote.quoteExpiresAtUtc);
    if (Number.isFinite(expiresMs)) {
      const remainingSeconds = Math.floor((expiresMs - nowMs) / 1000);
      if (remainingSeconds <= 0) {
        return {
          valid: false,
          expired: true,
          reason: 'Quote expired. Refresh the quote before starting the session.',
          secondsRemaining: 0,
        };
      }
      return { valid: true, expired: false, reason: null, secondsRemaining: remainingSeconds };
    }
  }

  return { valid: true, expired: false, reason: null, secondsRemaining: null };
}

// A legacy discount is a negative PAID adjustment row from before discounts had their own field. It lowers what is
// owed; it is not money collected. (Same rule as the Backend's InvoiceBalance.)
function isLegacyDiscount(p: { paymentType?: string; paymentStatus?: string; amount?: number }): boolean {
  return p.paymentType === 'ADJUSTMENT' && p.paymentStatus === 'PAID' && Number(p.amount ?? 0) < 0;
}

export function resolveInvoicePaidAmount(invoice: InvoiceDetail): number {
  if (typeof invoice.paidAmount === 'number' && Number.isFinite(invoice.paidAmount)) {
    return invoice.paidAmount;
  }
  return (invoice.payments ?? [])
    .filter(p => (p.paymentStatus === 'PAID' || p.paymentStatus === 'REFUNDED') && !isLegacyDiscount(p))
    .reduce((sum, p) => sum + Number(p.amount ?? 0), 0);
}

export function resolveInvoiceRemainingBalance(invoice: InvoiceDetail): number {
  if (typeof invoice.remainingBalance === 'number' && Number.isFinite(invoice.remainingBalance)) {
    return invoice.remainingBalance;
  }
  // Same rule as the Backend: a voided or refunded invoice is closed and owes nothing.
  if (invoice.invoiceStatus === 'CANCELLED' || invoice.invoiceStatus === 'REFUNDED') return 0;
  const legacyDiscounts = -(invoice.payments ?? [])
    .filter(isLegacyDiscount)
    .reduce((sum, p) => sum + Number(p.amount ?? 0), 0);
  return Math.max(0, Number(invoice.totalAmount) - legacyDiscounts - resolveInvoicePaidAmount(invoice));
}

export function toInvoiceReceipt(invoice: InvoiceDetail): Receipt {
  const settledPayments = (invoice.payments ?? []).filter(
    p => p.paymentStatus === 'PAID' || p.paymentStatus === 'REFUNDED',
  );
  const paidAmount = resolveInvoicePaidAmount(invoice);
  const remaining = resolveInvoiceRemainingBalance(invoice);
  const planLabel = [
    invoice.appliedRateName ?? invoice.packageName ?? invoice.pricingType ?? 'Gaming session',
    invoice.allocatedDurationMinutes ? `(${invoice.allocatedDurationMinutes}m)` : '',
  ].filter(Boolean).join(' ');

  const paymentLines = settledPayments.map(p => ({
    method: p.paymentReference
      ? `${p.paymentMethod} (${p.paymentStatus} · Ref: ${p.paymentReference})`
      : `${p.paymentMethod} (${p.paymentStatus})`,
    amount: p.amount,
    paidAt: p.paidAt ? Date.parse(p.paidAt) : undefined,
  }));

  return {
    id: invoice.invoiceNumber,
    name: invoice.customerName ?? 'Guest',
    phone: invoice.customerPhone ?? undefined,
    sessionId: invoice.sessionId,
    station: invoice.deviceDisplayName ?? invoice.deviceCode ?? undefined,
    lines: [{ label: planLabel, amount: Number(invoice.subtotal) }],
    subtotal: Number(invoice.subtotal),
    discount: Number(invoice.discountAmount),
    tax: Number(invoice.taxAmount),
    taxPolicy: invoice.taxPercentageSnapshot != null
      ? `Tax ${invoice.taxMethod === 'EXCLUSIVE' ? 'added' : 'inclusive'} (${invoice.taxPercentageSnapshot}%)`
      : undefined,
    total: Number(invoice.totalAmount),
    paidAmount,
    remainingBalance: remaining,
    invoiceStatus: invoice.invoiceStatus,
    payments: paymentLines,
    time: settledPayments[0]?.paidAt ? Date.parse(settledPayments[0].paidAt) : Date.parse(invoice.createdAtUtc),
  };
}

export async function searchCustomers(search: string, signal?: AbortSignal): Promise<CustomerSummary[]> {
  const { data } = await apiClient.get<CustomerSummary[]>('/customers', {
    params: { search, offset: 0, limit: 20 },
    signal,
  });
  return Array.isArray(data) ? data : [];
}

export async function listSessionRates(signal?: AbortSignal): Promise<SessionRate[]> {
  const { data } = await apiClient.get<SessionRate[]>('/sessions/rates', { signal });
  return Array.isArray(data) ? data : [];
}

export async function listSessionPackages(signal?: AbortSignal): Promise<SessionPackage[]> {
  const { data } = await apiClient.get<SessionPackage[]>('/sessions/packages', { signal });
  return Array.isArray(data) ? data : [];
}

export async function fetchSessionPriceQuote(
  params: {
    pricingType: 'HOURLY' | 'PACKAGE';
    durationMinutes: number;
    packageId?: string;
    rateId?: string;
    discount?: number;
    deviceId?: string;
    customerId?: string;
  },
  signal?: AbortSignal,
): Promise<PriceQuote> {
  const { data } = await apiClient.get<PriceQuote>('/sessions/calculate-price', {
    params: {
      pricingType: params.pricingType,
      durationMinutes: params.durationMinutes,
      packageId: params.packageId || undefined,
      rateId: params.rateId || undefined,
      discount: params.discount ?? 0,
      deviceId: params.deviceId || undefined,
      customerId: params.customerId || undefined,
    },
    signal,
  });
  return data;
}

export async function startGamingSession(payload: StartSessionRequest): Promise<GamingSession> {
  const { data } = await apiClient.post<GamingSession>('/sessions/start', payload);
  return data;
}

function parseTotalCountHeader(headers?: Record<string, unknown>): number | null {
  const raw = headers?.['x-total-count'];
  if (raw === undefined || raw === null || raw === '') return null;
  const parsed = Number(raw);
  return Number.isFinite(parsed) && parsed >= 0 ? parsed : null;
}

export async function listInvoices(
  params?: {
    offset?: number;
    limit?: number;
    status?: string;
    sessionId?: string;
    customerId?: string;
    search?: string;
    fromUtc?: string;
    toUtc?: string;
  },
  signal?: AbortSignal,
  onTotalCount?: (total: number | null) => void,
): Promise<InvoiceDetail[]> {
  const res = await apiClient.get<InvoiceDetail[]>('/billing/invoices', { params, signal });
  onTotalCount?.(parseTotalCountHeader(res.headers as Record<string, unknown>));
  return Array.isArray(res.data) ? res.data : [];
}

export async function listPaymentHistory(
  params?: {
    offset?: number;
    limit?: number;
    invoiceId?: string;
    sessionId?: string;
    customerId?: string;
    status?: string;
    paymentMethod?: string;
    search?: string;
    fromUtc?: string;
    toUtc?: string;
  },
  signal?: AbortSignal,
  onTotalCount?: (total: number | null) => void,
): Promise<PaymentHistoryRecord[]> {
  const res = await apiClient.get<PaymentHistoryRecord[]>('/billing/invoices/payments', { params, signal });
  onTotalCount?.(parseTotalCountHeader(res.headers as Record<string, unknown>));
  return Array.isArray(res.data) ? res.data : [];
}

export async function getInvoice(invoiceId: string, signal?: AbortSignal): Promise<InvoiceDetail> {
  const { data } = await apiClient.get<InvoiceDetail>(`/billing/invoices/${invoiceId}`, { signal });
  return data;
}

export async function confirmCashPayment(
  invoiceId: string,
  payload: { amount?: number; allowPartial?: boolean; idempotencyKey: string; reference?: string; notes?: string },
): Promise<InvoiceDetail> {
  const { data } = await apiClient.post<InvoiceDetail>(`/billing/invoices/${invoiceId}/cash-confirmations`, payload);
  return data;
}

export async function recordPaymentFailure(
  invoiceId: string,
  payload: { reason: string; amount?: number; idempotencyKey?: string; notes?: string },
): Promise<InvoiceDetail> {
  const { data } = await apiClient.post<InvoiceDetail>(`/billing/invoices/${invoiceId}/payment-failures`, payload);
  return data;
}

export async function confirmCashRefund(
  invoiceId: string,
  payload: { amount: number; idempotencyKey: string; reason?: string; reference?: string },
): Promise<InvoiceDetail> {
  const { data } = await apiClient.post<InvoiceDetail>(`/billing/invoices/${invoiceId}/cash-refunds`, payload);
  return data;
}

export async function voidInvoice(
  invoiceId: string,
  reason: string,
): Promise<InvoiceDetail> {
  const { data } = await apiClient.post<InvoiceDetail>(`/billing/invoices/${invoiceId}/void`, { reason });
  return data;
}

export async function applyOfferToInvoice(
  invoiceId: string,
  code: string,
): Promise<InvoiceDetail> {
  const { data } = await apiClient.post<InvoiceDetail>(`/billing/invoices/${invoiceId}/apply-offer`, { code });
  return data;
}
