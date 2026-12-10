import { apiClient } from './api';
import type { SessionPackage, SessionRate } from '../types';

export interface SaveSessionRatePayload {
  name: string;
  description?: string | null;
  hourlyRate: number;
  weekendRate?: number | null;
  peakRate?: number | null;
  peakStartHour?: number | null;
  peakEndHour?: number | null;
  minimumCharge?: number | null;
  isActive: boolean;
  isDefault: boolean;
}

export interface SaveSessionPackagePayload {
  name: string;
  description?: string | null;
  durationMinutes: number;
  price: number;
  isActive: boolean;
  sortOrder?: number;
}

export async function listPricingRates(): Promise<SessionRate[]> {
  const res = await apiClient.get<SessionRate[]>('/pricing/rates');
  return Array.isArray(res?.data) ? res.data : [];
}

export async function createPricingRate(payload: SaveSessionRatePayload): Promise<SessionRate> {
  const res = await apiClient.post<SessionRate>('/pricing/rates', payload);
  return res.data;
}

export async function updatePricingRate(id: string, payload: SaveSessionRatePayload): Promise<SessionRate> {
  const res = await apiClient.put<SessionRate>(`/pricing/rates/${encodeURIComponent(id)}`, payload);
  return res.data;
}

export async function listPricingPackages(): Promise<SessionPackage[]> {
  const res = await apiClient.get<SessionPackage[]>('/pricing/packages');
  return Array.isArray(res?.data) ? res.data : [];
}

export async function createPricingPackage(payload: SaveSessionPackagePayload): Promise<SessionPackage> {
  const res = await apiClient.post<SessionPackage>('/pricing/packages', payload);
  return res.data;
}

export async function updatePricingPackage(id: string, payload: SaveSessionPackagePayload): Promise<SessionPackage> {
  const res = await apiClient.put<SessionPackage>(`/pricing/packages/${encodeURIComponent(id)}`, payload);
  return res.data;
}

