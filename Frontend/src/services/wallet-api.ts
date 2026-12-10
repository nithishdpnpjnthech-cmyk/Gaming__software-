import { apiClient } from './api';

export interface CustomerWalletStatus {
  provisioned: boolean;
  walletId?: string | null;
  customerId: string;
  customerCode: string;
  customerName: string;
  customerIsActive: boolean;
  currency: string;
  balance: number;
  status: string;
  createdAtUtc?: string | null;
  updatedAtUtc?: string | null;
}

export interface WalletTransactionItem {
  id: string;
  walletId: string;
  customerId: string;
  transactionType: 'TOP_UP' | 'DEBIT' | 'REFUND' | 'REVERSAL' | string;
  amount: number;
  balanceBefore: number;
  balanceAfter: number;
  currency: string;
  paymentMethod: string;
  referenceCode?: string | null;
  reason?: string | null;
  idempotencyKey: string;
  invoiceId?: string | null;
  sessionId?: string | null;
  sessionPaymentId?: string | null;
  relatedWalletTransactionId?: string | null;
  recordedByUserId?: string | null;
  recordedByUsername?: string | null;
  createdAtUtc: string;
}

export interface WalletTransactionPage {
  totalCount: number;
  offset: number;
  limit: number;
  items: WalletTransactionItem[];
}

export interface WalletMutationResult {
  wallet: CustomerWalletStatus;
  transaction: WalletTransactionItem;
  idempotentReplay: boolean;
}

export interface WalletInvoiceSettlementResult {
  wallet: CustomerWalletStatus;
  transaction: WalletTransactionItem;
  sessionPaymentId: string;
  invoiceTotalAmount: number;
  invoicePaidAmount: number;
  invoiceRemainingBalance: number;
  invoiceStatus: string;
  idempotentReplay: boolean;
}

export async function getCustomerWallet(customerId: string, signal?: AbortSignal): Promise<CustomerWalletStatus | null> {
  const res = await apiClient.get<CustomerWalletStatus>(`/customers/${customerId}/wallet`, { signal });
  return res?.data ?? null;
}

export async function provisionCustomerWallet(customerId: string, currency = 'INR'): Promise<CustomerWalletStatus> {
  const res = await apiClient.post<CustomerWalletStatus>(`/customers/${customerId}/wallet`, { currency });
  return res.data;
}

export async function listWalletTransactions(
  customerId: string,
  params?: { offset?: number; limit?: number; type?: string },
  signal?: AbortSignal,
): Promise<WalletTransactionPage> {
  const res = await apiClient.get<WalletTransactionPage>(`/customers/${customerId}/wallet/transactions`, { params, signal });
  const data = res?.data;
  if (!data || !Array.isArray(data.items)) {
    return { totalCount: 0, offset: params?.offset ?? 0, limit: params?.limit ?? 25, items: [] };
  }
  return data;
}

export async function topUpCustomerWalletCash(
  customerId: string,
  body: { amount: number; idempotencyKey: string; reference?: string; reason?: string },
): Promise<WalletMutationResult> {
  const res = await apiClient.post<WalletMutationResult>(`/customers/${customerId}/wallet/top-ups`, body);
  return res.data;
}

export async function debitWalletForInvoice(
  invoiceId: string,
  body: { amount: number; idempotencyKey: string; allowPartial?: boolean; reference?: string },
): Promise<WalletInvoiceSettlementResult> {
  const res = await apiClient.post<WalletInvoiceSettlementResult>(`/billing/invoices/${invoiceId}/wallet-debits`, body);
  return res.data;
}

export async function refundInvoiceToWallet(
  invoiceId: string,
  body: { amount: number; idempotencyKey: string; reason: string; reference?: string },
): Promise<WalletInvoiceSettlementResult> {
  const res = await apiClient.post<WalletInvoiceSettlementResult>(`/billing/invoices/${invoiceId}/wallet-refunds`, body);
  return res.data;
}

