using System;
using System.Collections.Generic;
using System.ComponentModel.DataAnnotations;
using System.ComponentModel.DataAnnotations.Schema;

namespace GamingCafe.Api.Models;

public static class BranchDefaults
{
    public static readonly Guid DefaultBranchId = Guid.Parse("8d96b9bb-59c0-4ec9-8516-8fd899b79f31");
}

public class Branch
{
    // Compatibility alias for callers created before BranchDefaults was extracted.
    public static readonly Guid DefaultBranchId = BranchDefaults.DefaultBranchId;
    public Guid Id { get; set; } = Guid.NewGuid();
    public string Code { get; set; } = string.Empty;
    public string Name { get; set; } = string.Empty;
    public string TimeZone { get; set; } = "Asia/Kolkata";
    public decimal TaxPercent { get; set; } = 18.00m;
    public bool TaxInclusive { get; set; } = true;
    public bool IsActive { get; set; } = true;
    public DateTime CreatedAt { get; set; } = DateTime.UtcNow;
    public DateTime UpdatedAt { get; set; } = DateTime.UtcNow;
}

public class User
{
    public Guid Id { get; set; } = Guid.NewGuid();
    public Guid BranchId { get; set; } = BranchDefaults.DefaultBranchId;
    public Branch? Branch { get; set; }
    public string Username { get; set; } = string.Empty;
    public string? Email { get; set; }
    public string PasswordHash { get; set; } = string.Empty;
    public bool IsActive { get; set; } = true;
    public long SecurityRevision { get; set; } = 1;
    public int TokenVersion { get; set; } = 1;
    public DateTime CreatedAt { get; set; } = DateTime.UtcNow;
    public DateTime UpdatedAt { get; set; } = DateTime.UtcNow;

    public ICollection<UserRole> UserRoles { get; set; } = new List<UserRole>();
    public ICollection<StaffRefreshToken> RefreshTokens { get; set; } = new List<StaffRefreshToken>();
}

public class StaffRefreshToken
{
    public Guid Id { get; set; } = Guid.NewGuid();
    public Guid UserId { get; set; }
    public User? User { get; set; }
    public string TokenHash { get; set; } = string.Empty;
    public Guid FamilyId { get; set; }
    public DateTime CreatedAtUtc { get; set; } = DateTime.UtcNow;
    public DateTime ExpiresAtUtc { get; set; }
    public DateTime? RevokedAtUtc { get; set; }
    public string? ReplacedByTokenHash { get; set; }
    public string? RevokeReason { get; set; }
}

public class Role
{
    public Guid Id { get; set; } = Guid.NewGuid();
    public string Code { get; set; } = string.Empty;
    public string Name { get; set; } = string.Empty;
    public bool IsSystemRole { get; set; } = false;
    public DateTime CreatedAt { get; set; } = DateTime.UtcNow;

    public ICollection<UserRole> UserRoles { get; set; } = new List<UserRole>();
    public ICollection<RolePermission> RolePermissions { get; set; } = new List<RolePermission>();
}

public class Permission
{
    public Guid Id { get; set; } = Guid.NewGuid();
    public string Code { get; set; } = string.Empty;
    public string Module { get; set; } = string.Empty;
    public string Action { get; set; } = string.Empty;
    public string? Description { get; set; }

    public ICollection<RolePermission> RolePermissions { get; set; } = new List<RolePermission>();
}

public class UserRole
{
    public Guid UserId { get; set; }
    public User? User { get; set; }
    public Guid RoleId { get; set; }
    public Role? Role { get; set; }
    public DateTime AssignedAt { get; set; } = DateTime.UtcNow;
}

public class RolePermission
{
    public Guid RoleId { get; set; }
    public Role? Role { get; set; }
    public Guid PermissionId { get; set; }
    public Permission? Permission { get; set; }
}

public class AuditLog
{
    public long Id { get; set; }
    public Guid? UserId { get; set; }
    public User? User { get; set; }
    public string Action { get; set; } = string.Empty;
    public string? TargetType { get; set; }
    public Guid? TargetId { get; set; }
    public string? Details { get; set; } // jsonb
    public DateTime OccurredAt { get; set; } = DateTime.UtcNow;
}

public class SystemSetting
{
    public string SettingKey { get; set; } = string.Empty;
    public string SettingValue { get; set; } = "{}"; // jsonb
    public Guid? UpdatedBy { get; set; }
    public User? UpdatedByUser { get; set; }
    public DateTime UpdatedAt { get; set; } = DateTime.UtcNow;
}

public class Device
{
    public Guid Id { get; set; } = Guid.NewGuid();
    public Guid BranchId { get; set; } = BranchDefaults.DefaultBranchId;
    public Branch? Branch { get; set; }
    public string DeviceCode { get; set; } = string.Empty;
    public string DisplayName { get; set; } = string.Empty;
    public string? Hostname { get; set; }
    public string? HardwareFingerprintHash { get; set; }
    public string? AgentVersion { get; set; }
    public string RegistrationStatus { get; set; } = "PENDING"; // PENDING, APPROVED, REJECTED, REVOKED
    public int EnrollmentRevision { get; set; } = 1;
    public Guid? ApprovedBy { get; set; }
    public User? ApprovedByUser { get; set; }
    public DateTime? ApprovedAt { get; set; }
    public bool IsMaintenance { get; set; }
    public DateTime? MaintenanceUntilUtc { get; set; }
    public string? MaintenanceReason { get; set; }
    public string DesiredKioskState { get; set; } = "LOCKED";
    public string ObservedKioskState { get; set; } = "UNKNOWN";
    public DateTime? KioskStateUpdatedAtUtc { get; set; }
    public DateTime CreatedAt { get; set; } = DateTime.UtcNow;
    public DateTime UpdatedAt { get; set; } = DateTime.UtcNow;

    public DeviceStatus? Status { get; set; }
    public ICollection<DeviceCredential> Credentials { get; set; } = new List<DeviceCredential>();
    public ICollection<DeviceNetworkInterface> NetworkInterfaces { get; set; } = new List<DeviceNetworkInterface>();
    public ICollection<DeviceHeartbeat> Heartbeats { get; set; } = new List<DeviceHeartbeat>();
    public ICollection<DeviceConnectionLog> ConnectionLogs { get; set; } = new List<DeviceConnectionLog>();
    public ICollection<AgentLog> AgentLogs { get; set; } = new List<AgentLog>();
    public ICollection<DeviceCommand> Commands { get; set; } = new List<DeviceCommand>();
}

public class DeviceCredential
{
    public Guid Id { get; set; } = Guid.NewGuid();
    public Guid DeviceId { get; set; }
    public Device? Device { get; set; }
    public string CertificateThumbprint { get; set; } = string.Empty;
    public string? CertificateSerialNumber { get; set; }
    public string? CertificateSubject { get; set; }
    public string CredentialStatus { get; set; } = "PENDING"; // PENDING, ACTIVE, REVOKED, EXPIRED
    public DateTime? IssuedAt { get; set; }
    public DateTime? ExpiresAt { get; set; }
    public DateTime? RevokedAt { get; set; }
    public DateTime CreatedAt { get; set; } = DateTime.UtcNow;
}

public class DeviceStatus
{
    public DateTimeOffset? MaintenanceExpiresAtUtc { get; set; }
    public Guid DeviceId { get; set; }
    public Device? Device { get; set; }
    public DateTime? LastSeenAt { get; set; }
    public string? ObservationEpoch { get; set; }
    public string? LastIpAddress { get; set; } // inet
    public string? ReportedPowerState { get; set; } // ON, SLEEP, HIBERNATE, SHUTDOWN, UNKNOWN
    public DateTime? LastStatusChangeAt { get; set; }
    public DateTime UpdatedAt { get; set; } = DateTime.UtcNow;
}

public class DeviceNetworkInterface
{
    public Guid Id { get; set; } = Guid.NewGuid();
    public Guid DeviceId { get; set; }
    public Device? Device { get; set; }
    public string? InterfaceName { get; set; }
    public string MacAddress { get; set; } = string.Empty; // macaddr
    public string? IpAddress { get; set; } // inet
    public string? SubnetCidr { get; set; } // cidr
    public bool IsPrimary { get; set; } = false;
    public bool WolEnabled { get; set; } = false;
    public bool? WolSupported { get; set; }
    public DateTime? LastReportedAt { get; set; }
}

public class DeviceHeartbeat
{
    public long Id { get; set; }
    public Guid DeviceId { get; set; }
    public Device? Device { get; set; }
    public DateTime ReceivedAt { get; set; } = DateTime.UtcNow;
    public string? AgentVersion { get; set; }
    public string? SourceIp { get; set; } // inet
}

public class DeviceConnectionLog
{
    public long Id { get; set; }
    public Guid DeviceId { get; set; }
    public Device? Device { get; set; }
    public string EventType { get; set; } = string.Empty; // CONNECTED, DISCONNECTED, TIMEOUT, RECONNECTED
    public DateTime EventTime { get; set; } = DateTime.UtcNow;
    public string? Details { get; set; }
}

public class AgentLog
{
    public long Id { get; set; }
    public Guid EventId { get; set; } = Guid.NewGuid();
    public Guid DeviceId { get; set; }
    public Device? Device { get; set; }
    public string LogLevel { get; set; } = "Information"; // Verbose, Debug, Information, Warning, Error, Fatal
    public string EventType { get; set; } = string.Empty;
    public string Message { get; set; } = string.Empty;
    public string? ExceptionDetails { get; set; }
    public Guid? CorrelationId { get; set; }
    public DateTime OccurredAt { get; set; } = DateTime.UtcNow;
    public DateTime ReceivedAt { get; set; } = DateTime.UtcNow;
}

public class DeviceCommand
{
    public Guid Id { get; set; } = Guid.NewGuid();
    public Guid DeviceId { get; set; }
    public Device? Device { get; set; }
    public Guid? RequestedBy { get; set; }
    public User? RequestedByUser { get; set; }
    public string CommandType { get; set; } = string.Empty; // WAKE, SHUTDOWN, RESTART, SLEEP, HIBERNATE, LOCK, GET_STATUS
    public string CommandStatus { get; set; } = "PENDING"; // PENDING, DISPATCHED, ACKNOWLEDGED, SUCCEEDED, FAILED, EXPIRED, CANCELLED
    public string? Reason { get; set; }
    public string? PayloadJson { get; set; }
    public DateTime RequestedAt { get; set; } = DateTime.UtcNow;
    public DateTime ExpiresAt { get; set; }
    public DateTime? DispatchedAt { get; set; }
    public DateTime? CompletedAt { get; set; }
    public string? ErrorMessage { get; set; }
    // Sanitised structured observation returned by GET_STATUS.  This is kept
    // separately from ErrorMessage so an acknowledgement can be both useful
    // and truthful without overloading a failure field.
    public string? ResultPayload { get; set; }
    public Guid? CompletionSessionId { get; set; }
    public long? CompletionDeviceRevision { get; set; }
    public int CompletionDispatchAttempts { get; set; }
    public DateTime? CompletionNextAttemptUtc { get; set; }

    public ICollection<DeviceCommandLog> CommandLogs { get; set; } = new List<DeviceCommandLog>();
}

public class DeviceCommandLog
{
    public const string AgentReceipt = "Agent confirmed receipt before execution.";
    public long Id { get; set; }
    public Guid CommandId { get; set; }
    public DeviceCommand? Command { get; set; }
    public string EventType { get; set; } = string.Empty; // CREATED, DISPATCHED, ACKNOWLEDGED, EXECUTING, SUCCEEDED, FAILED, EXPIRED, CANCELLED
    public string? Details { get; set; }
    public DateTime EventTime { get; set; } = DateTime.UtcNow;
}

public class SecurityEvent
{
    public long Id { get; set; }
    public Guid? DeviceId { get; set; }
    public Device? Device { get; set; }
    public string EventType { get; set; } = string.Empty;
    public string Outcome { get; set; } = "SUCCESS"; // SUCCESS, FAILURE, DENIED
    public string? Details { get; set; }
    public DateTime OccurredAt { get; set; } = DateTime.UtcNow;
}

// -------------------------------------------------------------
// Gaming Session Management Entities
// -------------------------------------------------------------

public class Customer
{
    public Guid Id { get; set; } = Guid.NewGuid();
    public Guid BranchId { get; set; } = BranchDefaults.DefaultBranchId;
    public Branch? Branch { get; set; }
    public string CustomerCode { get; set; } = string.Empty;
    public string Name { get; set; } = string.Empty;
    public string? Phone { get; set; }
    public string? Email { get; set; }
    public bool IsActive { get; set; } = true;
    public string? Notes { get; set; }
    public DateTime CreatedAtUtc { get; set; } = DateTime.UtcNow;
    public DateTime UpdatedAtUtc { get; set; } = DateTime.UtcNow;

    public ICollection<GamingSession> Sessions { get; set; } = new List<GamingSession>();
}

public class SessionRate
{
    public Guid Id { get; set; } = Guid.NewGuid();
    public Guid BranchId { get; set; } = BranchDefaults.DefaultBranchId;
    public Branch? Branch { get; set; }
    public string Name { get; set; } = string.Empty;
    public string? Description { get; set; }
    public decimal HourlyRate { get; set; }
    public decimal? WeekendRate { get; set; }
    public decimal? PeakRate { get; set; }
    public int? PeakStartHour { get; set; }
    public int? PeakEndHour { get; set; }
    public bool IsActive { get; set; } = true;
    public bool IsDefault { get; set; } = false;
    /// <summary>Optional minimum charge for an HOURLY session on this rate. Null means no minimum.</summary>
    public decimal? MinimumCharge { get; set; }
    public DateTime CreatedAt { get; set; } = DateTime.UtcNow;
    public DateTime UpdatedAt { get; set; } = DateTime.UtcNow;
}

public class SessionPackage
{
    public Guid Id { get; set; } = Guid.NewGuid();
    public Guid BranchId { get; set; } = BranchDefaults.DefaultBranchId;
    public Branch? Branch { get; set; }
    public string Name { get; set; } = string.Empty;
    public string? Description { get; set; }
    public int DurationMinutes { get; set; }
    public decimal Price { get; set; }
    public bool IsActive { get; set; } = true;
    public int SortOrder { get; set; } = 0;
    public DateTime CreatedAt { get; set; } = DateTime.UtcNow;
    public DateTime UpdatedAt { get; set; } = DateTime.UtcNow;
}

public class Station
{
    public Guid Id { get; set; }
    public Guid BranchId { get; set; }
    public string Code { get; set; } = string.Empty;
    public string DisplayName { get; set; } = string.Empty;
    public string StationType { get; set; } = "PC_STANDARD";
    public bool NeedsTypeReview { get; set; } = true;
    public bool IsActive { get; set; } = true;
    public Guid? DeviceId { get; set; }
    public DateTime CreatedAt { get; set; }
    public DateTime UpdatedAt { get; set; }
}

public class GamingSession
{
    public Guid? StationId { get; set; }
    public Guid BranchId { get; set; } = BranchDefaults.DefaultBranchId;
    public Branch? Branch { get; set; }
    public Guid Id { get; set; } = Guid.NewGuid();
    public Guid DeviceId { get; set; }
    public Device? Device { get; set; }

    public Guid? CustomerId { get; set; }
    public Customer? Customer { get; set; }
    public string CustomerName { get; set; } = string.Empty;
    public string? CustomerPhone { get; set; }
    public string SessionStatus { get; set; } = "CREATED"; // CREATED, ACTIVE, PAUSED, COMPLETED, CANCELLED, TERMINATED
    public string PricingType { get; set; } = "HOURLY"; // HOURLY, PACKAGE, CUSTOM
    
    // Rate configuration & snapshot
    public Guid? RateId { get; set; }
    public SessionRate? Rate { get; set; }
    public string AppliedRateName { get; set; } = string.Empty;
    public decimal AppliedHourlyRate { get; set; }

    // Package configuration & snapshot
    public Guid? PackageId { get; set; }
    public SessionPackage? Package { get; set; }
    public string? PackageNameSnapshot { get; set; }
    public int? PackageDurationMinutesSnapshot { get; set; }
    public decimal? PackagePriceSnapshot { get; set; }
    
    public int AllocatedDurationMinutes { get; set; }
    public int ElapsedSeconds { get; set; }
    
    public DateTime? StartTimeUtc { get; set; }
    public DateTime? EndTimeUtc { get; set; }
    public DateTime? ActualEndTimeUtc { get; set; }
    
    public DateTime? PausedAtUtc { get; set; }
    public int TotalPausedSeconds { get; set; }
    
    public decimal BaseAmount { get; set; }
    public decimal DiscountAmount { get; set; }
    public decimal GstPercentageSnapshot { get; set; }
    public decimal TaxAmount { get; set; }
    public decimal TotalAmount { get; set; }

    // Immutable pricing snapshot (agreed at start; later admin changes must not alter it)
    public string? TaxMethodSnapshot { get; set; }
    public string? RateTypeSnapshot { get; set; }
    public string? RoundingRuleSnapshot { get; set; }
    public decimal? MinimumChargeSnapshot { get; set; }
    public decimal? ExtensionHourlyRateSnapshot { get; set; }
    public string? CustomerTypeSnapshot { get; set; }
    public DateTime? PricingCalculatedAtUtc { get; set; }
    public Guid? QuoteId { get; set; }
    
    public string PaymentStatus { get; set; } = "PENDING"; // PENDING, PAID, PARTIALLY_PAID, REFUNDED
    public string PaymentMethod { get; set; } = "CASH"; // CASH, UPI, CARD, WALLET, SPLIT
    
    public Guid? CreatedByUserId { get; set; }
    public User? CreatedByUser { get; set; }
    public string? Notes { get; set; }
    public DateTime CreatedAt { get; set; } = DateTime.UtcNow;
    public DateTime UpdatedAt { get; set; } = DateTime.UtcNow;
    
    public ICollection<SessionExtensionRequest> ExtensionRequests { get; set; } = new List<SessionExtensionRequest>();
    public ICollection<SessionInvoice> Invoices { get; set; } = new List<SessionInvoice>();
    public ICollection<SessionPayment> Payments { get; set; } = new List<SessionPayment>();
    public ICollection<SessionTransaction> Transactions { get; set; } = new List<SessionTransaction>();
    public ICollection<SessionEvent> Events { get; set; } = new List<SessionEvent>();
}

public class SessionInvoice
{
    public Guid Id { get; set; } = Guid.NewGuid();
    public Guid SessionId { get; set; }
    public GamingSession? Session { get; set; }
    public string InvoiceNumber { get; set; } = string.Empty;
    public decimal Subtotal { get; set; }
    public decimal DiscountAmount { get; set; }
    public decimal TaxAmount { get; set; }
    public decimal? TaxPercentageSnapshot { get; set; }
    public string? TaxMethodSnapshot { get; set; }
    public decimal TotalAmount { get; set; }
    public string Currency { get; set; } = "INR";
    public string InvoiceStatus { get; set; } = "ISSUED"; // DRAFT, ISSUED, PAID, PARTIALLY_PAID, CANCELLED, REFUNDED
    public DateTime CreatedAtUtc { get; set; } = DateTime.UtcNow;
    public DateTime UpdatedAtUtc { get; set; } = DateTime.UtcNow;

    public ICollection<SessionPayment> Payments { get; set; } = new List<SessionPayment>();
}

public class SessionPayment
{
    public Guid Id { get; set; } = Guid.NewGuid();
    public Guid InvoiceId { get; set; }
    public SessionInvoice? Invoice { get; set; }
    public Guid SessionId { get; set; }
    public GamingSession? Session { get; set; }
    public string PaymentType { get; set; } = "INITIAL_PAYMENT"; // INITIAL_PAYMENT, EXTENSION_PAYMENT, ADJUSTMENT, REFUND
    public decimal Amount { get; set; }
    public string Currency { get; set; } = "INR";
    public string PaymentMethod { get; set; } = "CASH"; // CASH, UPI, CARD, WALLET
    public string? PaymentReference { get; set; }
    public string PaymentStatus { get; set; } = "PAID"; // PENDING, PAID, FAILED, REFUNDED
    public string IdempotencyKey { get; set; } = Guid.NewGuid().ToString();
    public Guid? RecordedByUserId { get; set; }
    public User? RecordedByUser { get; set; }
    public DateTime PaidAt { get; set; } = DateTime.UtcNow;
    public DateTime CreatedAt { get; set; } = DateTime.UtcNow;
}

public class SessionExtensionRequest
{
    public Guid Id { get; set; } = Guid.NewGuid();
    public Guid SessionId { get; set; }
    public GamingSession? Session { get; set; }
    public Guid DeviceId { get; set; }
    public Device? Device { get; set; }
    public int RequestedDurationMinutes { get; set; }
    public decimal CalculatedAmount { get; set; }
    public string RequestStatus { get; set; } = "PENDING"; // PENDING, APPROVED, REJECTED, EXPIRED, CANCELLED
    public string? AdminNotes { get; set; }
    public Guid? ReviewedByUserId { get; set; }
    public User? ReviewedByUser { get; set; }
    public DateTime RequestedAt { get; set; } = DateTime.UtcNow;
    public DateTime? ReviewedAt { get; set; }
}

public class SessionTransaction
{
    public Guid Id { get; set; } = Guid.NewGuid();
    public Guid SessionId { get; set; }
    public GamingSession? Session { get; set; }
    public string TransactionType { get; set; } = string.Empty; // INITIAL_PAYMENT, EXTENSION_PAYMENT, ADJUSTMENT, REFUND
    public decimal Amount { get; set; }
    public string Currency { get; set; } = "INR";
    public string PaymentStatus { get; set; } = "PAID"; // PENDING, PAID, FAILED, REFUNDED
    public string PaymentMethod { get; set; } = "CASH";
    public string? ReferenceId { get; set; }
    public string IdempotencyKey { get; set; } = Guid.NewGuid().ToString();
    public Guid? ProcessedByUserId { get; set; }
    public User? ProcessedByUser { get; set; }
    public string? Notes { get; set; }
    public DateTime CreatedAt { get; set; } = DateTime.UtcNow;
}

public class SessionEvent
{
    public long Id { get; set; }
    public Guid SessionId { get; set; }
    public GamingSession? Session { get; set; }
    public Guid DeviceId { get; set; }
    public Device? Device { get; set; }
    public string EventType { get; set; } = string.Empty;
    public int ElapsedSecondsAtEvent { get; set; }
    public int RemainingSecondsAtEvent { get; set; }
    public Guid? TriggeredByUserId { get; set; }
    public User? TriggeredByUser { get; set; }
    public string ActorType { get; set; } = "SYSTEM"; // ADMIN, CUSTOMER, AGENT, SYSTEM
    public string? EventData { get; set; }
    public DateTime OccurredAt { get; set; } = DateTime.UtcNow;
}

public class NotificationOutbox
{
    public Guid Id { get; set; } = Guid.NewGuid();
    public string EventType { get; set; } = string.Empty;
    public string TargetGroup { get; set; } = string.Empty;
    public string MethodName { get; set; } = string.Empty;
    public string PayloadJson { get; set; } = "{}";
    public string Status { get; set; } = "PENDING"; // PENDING, DELIVERED, FAILED
    public int AttemptCount { get; set; }
    public int MaxAttempts { get; set; } = 5;
    public DateTime NextAttemptAtUtc { get; set; } = DateTime.UtcNow;
    public string? LastError { get; set; }
    public DateTime CreatedAtUtc { get; set; } = DateTime.UtcNow;
    public DateTime? DeliveredAtUtc { get; set; }
}

/// <summary>A persisted, immutable price quote. Session start can consume it so the agreed price is charged.</summary>
public class PricingQuote
{
    public Guid Id { get; set; } = Guid.NewGuid();
    public string QuoteStatus { get; set; } = "ISSUED"; // ISSUED, CONSUMED
    public string PricingType { get; set; } = "HOURLY";
    public int DurationMinutes { get; set; }
    public Guid? RateId { get; set; }
    public Guid? PackageId { get; set; }
    public string? PackageNameSnapshot { get; set; }
    public string AppliedRateName { get; set; } = string.Empty;
    public decimal AppliedHourlyRate { get; set; }
    public string RateTypeApplied { get; set; } = string.Empty;
    public decimal? MinimumCharge { get; set; }
    public bool MinimumChargeApplied { get; set; }
    public decimal? ExtensionHourlyRate { get; set; }
    public decimal BaseAmount { get; set; }
    public decimal DiscountAmount { get; set; }
    public decimal TaxPercent { get; set; }
    public string TaxMethod { get; set; } = string.Empty;
    public decimal TaxAmount { get; set; }
    public decimal TotalAmount { get; set; }
    public string Currency { get; set; } = "INR";
    public string RoundingRule { get; set; } = string.Empty;
    public Guid? CustomerId { get; set; }
    public string CustomerType { get; set; } = "GUEST";
    public DateTime CalculatedAtUtc { get; set; }
    public DateTime ExpiresAtUtc { get; set; }
    public Guid? CreatedByUserId { get; set; }
    public Guid? ConsumedBySessionId { get; set; }
    public DateTime? ConsumedAtUtc { get; set; }
}

public class UserNotification
{
    public Guid Id { get; set; } = Guid.NewGuid();
    public Guid RecipientUserId { get; set; }
    public User? RecipientUser { get; set; }
    public Guid? SourceOutboxId { get; set; }
    public string Title { get; set; } = string.Empty;
    public string Message { get; set; } = string.Empty;
    public string NotificationType { get; set; } = "SYSTEM";
    public string? EntityType { get; set; }
    public Guid? EntityId { get; set; }
    public string? MetadataJson { get; set; }
    public string Status { get; set; } = "UNREAD"; // UNREAD, READ
    public bool IsRead { get; set; }
    public DateTime CreatedAtUtc { get; set; } = DateTime.UtcNow;
    public DateTime? ReadAtUtc { get; set; }
}

public class CustomerWallet
{
    public Guid Id { get; set; } = Guid.NewGuid();
    public Guid CustomerId { get; set; }
    public Customer? Customer { get; set; }
    public string Currency { get; set; } = "INR";
    public decimal Balance { get; set; }
    public string Status { get; set; } = "ACTIVE"; // ACTIVE, FROZEN
    public DateTime CreatedAtUtc { get; set; } = DateTime.UtcNow;
    public DateTime UpdatedAtUtc { get; set; } = DateTime.UtcNow;
    public int RowVersion { get; set; } = 1;

    public ICollection<WalletTransaction> Transactions { get; set; } = new List<WalletTransaction>();
}

public class WalletTransaction
{
    public Guid Id { get; set; } = Guid.NewGuid();
    public Guid WalletId { get; set; }
    public CustomerWallet? Wallet { get; set; }
    public Guid CustomerId { get; set; }
    public Customer? Customer { get; set; }
    public string TransactionType { get; set; } = "TOP_UP"; // TOP_UP, DEBIT, REFUND, REVERSAL
    public decimal Amount { get; set; }
    public decimal BalanceBefore { get; set; }
    public decimal BalanceAfter { get; set; }
    public string Currency { get; set; } = "INR";
    public string PaymentMethod { get; set; } = "WALLET"; // CASH, WALLET
    public string? ReferenceCode { get; set; }
    public string? Reason { get; set; }
    public string IdempotencyKey { get; set; } = string.Empty;
    public Guid? InvoiceId { get; set; }
    public Guid? SessionId { get; set; }
    public Guid? SessionPaymentId { get; set; }
    public Guid? RelatedWalletTransactionId { get; set; }
    public Guid? RecordedByUserId { get; set; }
    public User? RecordedByUser { get; set; }
    public DateTime CreatedAtUtc { get; set; } = DateTime.UtcNow;
}
