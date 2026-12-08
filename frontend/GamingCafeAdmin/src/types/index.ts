export interface User {
  id: string;
  username: string;
  email?: string;
  isActive: boolean;
  createdAt: string;
  updatedAt: string;
  roles: string[];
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
  deviceCode: string;
  displayName: string;
  hostname?: string;
  hardwareFingerprintHash?: string;
  agentVersion?: string;
  registrationStatus: 'PENDING' | 'APPROVED' | 'REJECTED' | 'REVOKED';
  approvedBy?: string;
  approvedByUsername?: string;
  approvedAt?: string;
  isMaintenance?: boolean;
  maintenanceReason?: string;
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
  customerName: string;
  customerPhone?: string;
  sessionStatus: 'CREATED' | 'ACTIVE' | 'PAUSED' | 'COMPLETED' | 'CANCELLED' | 'TERMINATED';
  pricingType: 'HOURLY' | 'PACKAGE' | 'CUSTOM';
  packageId?: string;
  packageName?: string;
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
