export interface User {
  id: string;
  branchId?: string;
  username: string;
  email?: string;
  isActive: boolean;
  tokenVersion?: number;
  createdAt: string;
  updatedAt: string;
  roles: string[];
}

export interface BranchSummary {
  id: string;
  code: string;
  name: string;
  timeZone: string;
  taxPercent: number;
  taxInclusive: boolean;
  isActive: boolean;
  createdAt: string;
  updatedAt: string;
  deviceCount: number;
  stationCount: number;
  staffCount: number;
}

export interface NetworkInterface {
  interfaceName?: string;
  macAddress: string;
  ipAddress?: string;
  subnetCidr?: string;
  isPrimary: boolean;
  wolEnabled: boolean;
  wolSupported?: boolean;
}

export interface LatestCompletionLock {
  commandId: string;
  completionSessionId: string;
  completionDeviceRevision?: number | null;
  commandStatus: string;
  dispatchAttempts: number;
  nextAttemptUtc?: string | null;
  errorMessage?: string | null;
  completedAt?: string | null;
  expiresAt: string;
}

export interface Device {
  id: string;
  branchId?: string;
  deviceCode: string;
  displayName: string;
  hostname?: string;
  hardwareFingerprintHash?: string;
  agentVersion?: string;
  registrationStatus: 'PENDING' | 'APPROVED' | 'REJECTED' | 'REVOKED';
  enrollmentRevision?: number;
  hasPendingCredential?: boolean;
  approvedBy?: string;
  approvedByUsername?: string;
  approvedAt?: string;
  isMaintenance?: boolean;
  maintenanceReason?: string;
  /** A power command the server is holding this PC for (no session can start yet). */
  heldByCommand?: string | null;
  adminLocked?: boolean;
  desiredKioskState?: string;
  observedKioskState?: string;
  kioskStateUpdatedAtUtc?: string;
  lockState?: string;
  latestCompletionLock?: LatestCompletionLock | null;
  createdAt: string;
  updatedAt: string;
  isOnline?: boolean;
  status?: {
    lastSeenAt?: string;
    lastIpAddress?: string;
    reportedPowerState?: string;
    lastStatusChangeAt?: string;
  };
  networkInterfaces?: NetworkInterface[];
}

export interface DeviceTelemetrySummary {
  isInMaintenance?: boolean;
  id: string;
  deviceCode: string;
  displayName: string;
  registrationStatus: string;
  isOnline: boolean;
  lastSeenAt?: string;
  lastIpAddress?: string;
  reportedPowerState?: string;
  agentVersion?: string;
}

export interface SecurityEvent {
  id: number;
  deviceId?: string;
  deviceCode?: string;
  eventType: string;
  outcome?: 'SUCCESS' | 'FAILURE' | 'DENIED';
  details?: string;
  occurredAt: string;
}

export interface AuditLog {
  id: number;
  userId?: string;
  username?: string;
  action: string;
  targetType?: string;
  targetId?: string;
  details?: string;
  occurredAt: string;
}

export interface DeviceCommand {
  id: string;
  deviceId: string;
  commandType: string;
  commandStatus: string;
  reason?: string;
  requestedAt: string;
  expiresAt: string;
  acknowledgedAt?: string | null;
  dispatchedAt?: string;
  completedAt?: string;
  errorMessage?: string;
  resultPayload?: string;
  completionSessionId?: string | null;
  completionDeviceRevision?: number | null;
  completionDispatchAttempts?: number;
  completionNextAttemptUtc?: string | null;
  requestedByUsername?: string;
}

export interface DashboardSummary {
  totalDevices: number;
  onlineDevices: number;
  offlineDevices: number;
  pendingApprovals: number;
  activeSessions: number;
  devices: DeviceTelemetrySummary[];
  recentSecurityEvents: SecurityEvent[];
}

export interface GamingSession {
  id: string;
  deviceId: string;
  deviceCode: string;
  deviceDisplayName: string;
  customerId?: string;
  customerName: string;
  customerPhone?: string;
  sessionStatus: 'CREATED' | 'ACTIVE' | 'PAUSED' | 'COMPLETED' | 'CANCELLED' | 'TERMINATED';
  pricingType: 'HOURLY' | 'PACKAGE' | 'CUSTOM';
  packageId?: string;
  packageName?: string;
  appliedRateName?: string;
  allocatedDurationMinutes: number;
  elapsedSeconds: number;
  remainingSeconds: number;
  startTimeUtc?: string;
  endTimeUtc?: string;
  actualEndTimeUtc?: string;
  pausedAtUtc?: string;
  totalPausedSeconds: number;
  baseAmount: number;
  discountAmount: number;
  taxAmount: number;
  totalAmount: number;
  paymentStatus: 'PENDING' | 'PARTIALLY_PAID' | 'PAID' | 'REFUNDED' | 'FAILED';
  paymentMethod: string;
  notes?: string;
  createdAt: string;
}

export interface SessionPackage {
  id: string;
  name: string;
  description?: string;
  durationMinutes: number;
  price: number;
  isActive: boolean;
}

export interface CustomerSummary {
  id: string;
  customerCode: string;
  name: string;
  phone: string | null;
  email: string | null;
  isActive: boolean;
}

export interface SessionRate {
  id: string;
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

export interface PriceQuote {
  pricingType?: string;
  rateTypeApplied?: string;
  rateId?: string | null;
  packageId?: string | null;
  currency?: string;
  durationMinutes?: number;
  baseAmount?: number;
  additionalCharges?: number;
  discountAmount?: number;
  taxAmount?: number;
  taxPercentage?: number;
  gstPercentage?: number;
  totalAmount: number;
  appliedRateName?: string | null;
  rateDescription?: string | null;
  taxPolicy?: string | null;
  taxMethod?: string;
  roundingRule?: string;
  quoteId?: string | null;
  quoteReference?: string | null;
  quotedAtUtc?: string | null;
  quoteExpiresAtUtc?: string | null;
}

export interface StartSessionRequest {
  deviceId: string;
  customerId?: string;
  customerName: string;
  customerPhone?: string | null;
  pricingType: 'HOURLY' | 'PACKAGE';
  packageId?: string | null;
  rateId?: string | null;
  durationMinutes: number;
  discountAmount: number;
  quoteId?: string | null;
  quoteReference?: string | null;
  notes?: string | null;
}

export interface InvoicePayment {
  id: string;
  paymentType?: string;
  amount: number;
  paymentMethod: string;
  paymentStatus: string;
  paymentReference?: string | null;
  recordedByUserId?: string | null;
  recordedByUsername?: string | null;
  paidAt: string;
  createdAt?: string;
}

export interface PaymentHistoryRecord {
  id: string;
  invoiceId: string;
  invoiceNumber?: string | null;
  sessionId: string;
  customerId?: string | null;
  customerName?: string | null;
  customerPhone?: string | null;
  deviceCode?: string | null;
  deviceDisplayName?: string | null;
  paymentType: string;
  paymentMethod: string;
  paymentReference?: string | null;
  amount: number;
  currency: string;
  paymentStatus: string;
  recordedByUserId?: string | null;
  recordedByUsername?: string | null;
  paidAt: string;
  createdAt: string;
}

export interface InvoiceDetail {
  id: string;
  invoiceNumber: string;
  sessionId: string;
  subtotal: number;
  discountAmount: number;
  taxAmount: number;
  taxPercentageSnapshot: number | null;
  /** INCLUSIVE: tax is inside the total. EXCLUSIVE: tax is added on top. Older servers do not send it (inclusive). */
  taxMethod?: 'INCLUSIVE' | 'EXCLUSIVE' | string;
  totalAmount: number;
  paidAmount?: number;
  remainingBalance?: number;
  currency: string;
  invoiceStatus: string;
  createdAtUtc: string;
  customerId?: string | null;
  customerName?: string | null;
  customerPhone?: string | null;
  deviceCode?: string | null;
  deviceDisplayName?: string | null;
  pricingType?: string | null;
  appliedRateName?: string | null;
  packageName?: string | null;
  allocatedDurationMinutes?: number | null;
  sessionStatus?: string | null;
  sessionPaymentStatus?: string | null;
  paymentReference?: string | null;
  payments?: InvoicePayment[];
}

export interface SessionExtensionRequest {
  id: string;
  sessionId: string;
  deviceId: string;
  deviceCode: string;
  customerName: string;
  requestedDurationMinutes: number;
  calculatedAmount: number;
  requestStatus: 'PENDING' | 'APPROVED' | 'REJECTED' | 'EXPIRED' | 'CANCELLED';
  adminNotes?: string;
  requestedAt: string;
  reviewedAt?: string;
}
