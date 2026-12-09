using System;
using System.Collections.Generic;

namespace GamingCafe.Shared.DTOs;

public class DeviceRegistrationRequestDto
{
    public string DeviceCode { get; set; } = string.Empty;
    public string DisplayName { get; set; } = string.Empty;
    public string? Hostname { get; set; }
    public string? HardwareFingerprintHash { get; set; }
    public string? AgentVersion { get; set; }
    public string CertificateThumbprint { get; set; } = string.Empty;
    public string? CertificateSerialNumber { get; set; }
    public string? CertificateSubject { get; set; }
    public string? PublicKeyPem { get; set; }
    public List<NetworkInterfaceDto> NetworkInterfaces { get; set; } = new();
}

public class NetworkInterfaceDto
{
    public string? InterfaceName { get; set; }
    public string MacAddress { get; set; } = string.Empty;
    public string? IpAddress { get; set; }
    public string? SubnetCidr { get; set; }
    public bool IsPrimary { get; set; }
    public bool WolEnabled { get; set; }
    public bool? WolSupported { get; set; }
}

public class DeviceRegistrationResponseDto
{
    public Guid BackendDeviceId { get; set; }
    public string DeviceCode { get; set; } = string.Empty;
    public string RegistrationStatus { get; set; } = string.Empty;
    public string Message { get; set; } = string.Empty;
}

public class DeviceApprovalStatusDto
{
    public Guid BackendDeviceId { get; set; }
    public string DeviceCode { get; set; } = string.Empty;
    public string RegistrationStatus { get; set; } = string.Empty; // PENDING, APPROVED, REJECTED, REVOKED
    public string CredentialStatus { get; set; } = string.Empty;   // PENDING, ACTIVE, REVOKED
    public DateTime? ApprovedAt { get; set; }
    public string? Message { get; set; }
}

public class DeviceAuthChallengeRequestDto
{
    public Guid DeviceId { get; set; }
    public string DeviceCode { get; set; } = string.Empty;
    public string CertificateThumbprint { get; set; } = string.Empty;
}

public class DeviceAuthChallengeResponseDto
{
    public string Challenge { get; set; } = string.Empty;
    public DateTime ExpiresAtUtc { get; set; }
}

public class DeviceAuthRequestDto
{
    public Guid DeviceId { get; set; }
    public string DeviceCode { get; set; } = string.Empty;
    public string CertificateThumbprint { get; set; } = string.Empty;
    public string Challenge { get; set; } = string.Empty;
    public string ChallengeSignature { get; set; } = string.Empty;
    public string? CertificateBase64 { get; set; }
}

public class DeviceAuthResponseDto
{
    public string AccessToken { get; set; } = string.Empty;
    public int ExpiresInSeconds { get; set; }
    public string TokenType { get; set; } = "Bearer";
    public Guid DeviceId { get; set; }
    public string DeviceCode { get; set; } = string.Empty;
}

public class HeartbeatDto
{
    public Guid DeviceId { get; set; }
    public string ConnectionId { get; set; } = string.Empty;
    public long SequenceNumber { get; set; }
    public string? AgentVersion { get; set; }
    public string PowerState { get; set; } = "ON";
    public DateTimeOffset? MaintenanceExpiresAtUtc { get; set; }
    public double? CpuUsagePercent { get; set; }
    public double? RamUsagePercent { get; set; }
    public double? DiskUsagePercent { get; set; }
    public string? GpuName { get; set; }
    public double? GpuUsagePercent { get; set; }
    public string? ActiveWindowsUser { get; set; }
    public List<NetworkInterfaceDto> NetworkInterfaces { get; set; } = new();
}

public class HeartbeatAckDto
{
    public bool Accepted { get; set; }
    public string Status { get; set; } = string.Empty;
    public long SequenceNumber { get; set; }
    public DateTime ServerTimestampUtc { get; set; }
}

public class DeviceCommandDto
{
    public Guid CommandId { get; set; }
    public Guid DeviceId { get; set; }
    public string CommandType { get; set; } = string.Empty;
    public string? Reason { get; set; }
    public DateTime ExpiresAtUtc { get; set; }
}

public class CommandAckDto
{
    public Guid CommandId { get; set; }
    public Guid DeviceId { get; set; }
    public string Status { get; set; } = string.Empty; // ACKNOWLEDGED, SUCCEEDED, FAILED, CANCELLED, REJECTED, EXPIRED, UNKNOWN
    public string? ErrorMessage { get; set; }
    public string? ResultPayload { get; set; }
    public DateTime ExecutedAtUtc { get; set; } = DateTime.UtcNow;
    public Guid? SessionId { get; set; }
    public long? DeviceRevision { get; set; }
    public long? SessionRevision { get; set; }
    public string? ObservationEpoch { get; set; }
    public string? ObservedKioskState { get; set; }
    public DateTime? ObservedAtUtc { get; set; }
}

public sealed class SessionCompletionLockDto : DeviceCommandDto
{
    public Guid SessionId { get; init; }
    public long DeviceRevision { get; init; }
    public long? SessionRevision { get; init; }
}

public class AgentLogDto
{
    public Guid EventId { get; set; } = Guid.NewGuid();
    public Guid DeviceId { get; set; }
    public string LogLevel { get; set; } = "Information";
    public string EventType { get; set; } = string.Empty;
    public string Message { get; set; } = string.Empty;
    public string? ExceptionDetails { get; set; }
    public Guid? CorrelationId { get; set; }
    public DateTime OccurredAt { get; set; } = DateTime.UtcNow;
}

public class ServerHealthResponseDto
{
    public string Status { get; set; } = "Healthy";
    public string ServerTimeUtc { get; set; } = string.Empty;
    public string Version { get; set; } = "1.0.0";
    public bool DatabaseConnected { get; set; }
    public int ActiveConnections { get; set; }
}

// -------------------------------------------------------------
// Gaming Session Management DTOs
// -------------------------------------------------------------

public class StartSessionRequestDto
{
    public Guid? StationId { get; set; }
    public Guid DeviceId { get; set; }
    public Guid? CustomerId { get; set; }
    public string CustomerName { get; set; } = string.Empty;
    public string? CustomerPhone { get; set; }
    public string PricingType { get; set; } = "HOURLY"; // HOURLY, PACKAGE, CUSTOM
    public Guid? RateId { get; set; }
    public Guid? PackageId { get; set; }
    public int DurationMinutes { get; set; }
    public decimal DiscountAmount { get; set; }
    public Guid? QuoteId { get; set; }
    public string PaymentMethod { get; set; } = "CASH"; // CASH, UPI, CARD, WALLET
    public string? QuoteReference { get; set; }
    public string? Notes { get; set; }
}

public class CreateQuoteRequestDto
{
    public string PricingType { get; set; } = string.Empty; // HOURLY, PACKAGE
    public int DurationMinutes { get; set; }
    public Guid? PackageId { get; set; }
    public decimal DiscountAmount { get; set; }
    public Guid? CustomerId { get; set; }
}

public class GamingSessionDto
{
    public Guid Id { get; set; }
    public Guid DeviceId { get; set; }
    public Guid? CustomerId { get; set; }
    public string DeviceCode { get; set; } = string.Empty;
    public string DeviceDisplayName { get; set; } = string.Empty;
    public string CustomerName { get; set; } = string.Empty;
    public string? CustomerPhone { get; set; }
    public string SessionStatus { get; set; } = string.Empty;
    public string PricingType { get; set; } = string.Empty;
    public Guid? PackageId { get; set; }
    public string? PackageName { get; set; }
    public Guid? RateId { get; set; }
    public string AppliedRateName { get; set; } = string.Empty;
    public decimal AppliedHourlyRate { get; set; }
    
    public int AllocatedDurationMinutes { get; set; }
    public int ElapsedSeconds { get; set; }
    public int RemainingSeconds { get; set; }
    
    public DateTime? StartTimeUtc { get; set; }
    public DateTime? EndTimeUtc { get; set; }
    public DateTime? ActualEndTimeUtc { get; set; }
    public DateTime? PausedAtUtc { get; set; }
    public int TotalPausedSeconds { get; set; }
    
    public decimal BaseAmount { get; set; }
    public decimal DiscountAmount { get; set; }
    public decimal GstPercentage { get; set; }
    public string? TaxMethod { get; set; }
    public string? RateTypeApplied { get; set; }
    public Guid? QuoteId { get; set; }
    public decimal TaxAmount { get; set; }
    public decimal TotalAmount { get; set; }
    public string PaymentStatus { get; set; } = string.Empty;
    public string PaymentMethod { get; set; } = string.Empty;
    
    public string? Notes { get; set; }
    public DateTime CreatedAt { get; set; }
}

public class SessionEventDto
{
    public long Id { get; set; }
    public Guid SessionId { get; set; }
    public Guid DeviceId { get; set; }
    public string EventType { get; set; } = string.Empty;
    public int ElapsedSecondsAtEvent { get; set; }
    public int RemainingSecondsAtEvent { get; set; }
    public string ActorType { get; set; } = "SYSTEM";
    public string? EventData { get; set; }
    public DateTime OccurredAt { get; set; }
}

public class ExtendSessionRequestDto
{
    public int AdditionalMinutes { get; set; }
    public decimal? CustomPrice { get; set; }
    public string PaymentMethod { get; set; } = "CASH";
    public string? Notes { get; set; }
}

public class ApplyDiscountRequestDto
{
    public decimal DiscountAmount { get; set; }
    public string? Reason { get; set; }
}

public class SessionPackageDto
{
    public Guid Id { get; set; }
    public string Name { get; set; } = string.Empty;
    public string? Description { get; set; }
    public int DurationMinutes { get; set; }
    public decimal Price { get; set; }
    public bool IsActive { get; set; }
}

public class SessionRateDto
{
    public Guid Id { get; set; }
    public string Name { get; set; } = string.Empty;
    public string? Description { get; set; }
    public decimal HourlyRate { get; set; }
    public decimal? WeekendRate { get; set; }
    public decimal? PeakRate { get; set; }
    public int? PeakStartHour { get; set; }
    public int? PeakEndHour { get; set; }
    public bool IsActive { get; set; }
    public bool IsDefault { get; set; }
    public decimal? MinimumCharge { get; set; }
}

public class PriceCalculationResultDto
{
    public decimal BaseAmount { get; set; }
    public decimal DiscountAmount { get; set; }
    public decimal AdditionalCharges { get; set; }
    public decimal TaxAmount { get; set; }
    public decimal TotalAmount { get; set; }
    public string Currency { get; set; } = "INR";
    public string RateTypeApplied { get; set; } = "STANDARD"; // STANDARD, PEAK, WEEKEND, PACKAGE
    public int DurationMinutes { get; set; }
    public Guid? RateId { get; set; }
    public string AppliedRateName { get; set; } = string.Empty;
    public string? RateDescription { get; set; }
    public decimal AppliedHourlyRate { get; set; }
    public Guid? PackageId { get; set; }
    public string? PackageName { get; set; }
    public decimal GstPercentage { get; set; }
    public string TaxMethod { get; set; } = string.Empty; // INCLUSIVE, EXCLUSIVE
    public string RoundingRule { get; set; } = string.Empty;
    public decimal? MinimumCharge { get; set; }
    public bool MinimumChargeApplied { get; set; }
    public decimal? ExtensionHourlyRate { get; set; }
    public string? CustomerType { get; set; }
    public DateTime CalculatedAtUtc { get; set; }
    public Guid? QuoteId { get; set; }
    public DateTime? QuoteExpiresAtUtc { get; set; }
    // A03 signed-quote fields (Dev-amr). Merge 5723525 kept these in the tests and the admin UI but dropped the
    // code that fills them; restored as contract fields only until the A03 owner reconciles the two quote designs.
    public string TaxPolicy { get; set; } = string.Empty;
    public string? QuoteReference { get; set; }
    public DateTime QuotedAtUtc { get; set; }
}

public class SessionExtensionRequestDto
{
    public Guid Id { get; set; }
    public Guid SessionId { get; set; }
    public Guid DeviceId { get; set; }
    public string DeviceCode { get; set; } = string.Empty;
    public string CustomerName { get; set; } = string.Empty;
    public int RequestedDurationMinutes { get; set; }
    public decimal CalculatedAmount { get; set; }
    public string RequestStatus { get; set; } = string.Empty;
    public string? AdminNotes { get; set; }
    public DateTime RequestedAt { get; set; }
    public DateTime? ReviewedAt { get; set; }
}

public class ReviewExtensionRequestDto
{
    public bool Approved { get; set; }
    public string? AdminNotes { get; set; }
    public string PaymentMethod { get; set; } = "CASH";
}

public class ClientExtensionRequestDto
{
    public Guid SessionId { get; set; }
    public int AdditionalMinutes { get; set; }
}

public class ExtensionReviewNotificationDto
{
    public Guid RequestId { get; set; }
    public Guid SessionId { get; set; }
    public Guid DeviceId { get; set; }
    public string Status { get; set; } = string.Empty;
    public int AdditionalMinutes { get; set; }
}

public class ClientSessionNotificationDto
{
    public Guid SessionId { get; set; }
    public Guid DeviceId { get; set; }
    public string CustomerName { get; set; } = string.Empty;
    public string SessionStatus { get; set; } = string.Empty;
    public int AllocatedDurationMinutes { get; set; }
    public int ElapsedSeconds { get; set; }
    public int RemainingSeconds { get; set; }
    public DateTime? StartTimeUtc { get; set; }
    public DateTime? EndTimeUtc { get; set; }
    public DateTime? PausedAtUtc { get; set; }
}

public class ClientSessionEndedNotificationDto
{
    public Guid SessionId { get; set; }
    public Guid DeviceId { get; set; }
    public string Reason { get; set; } = string.Empty;
    public DateTime EndedAtUtc { get; set; }
}

// Versioned authoritative snapshot. A null Session represents an ordered idle
// state; legacy GetCurrentSession remains available to older clients.
public sealed class OrderedSessionSnapshotDto
{
    public Guid DeviceId { get; set; }
    public bool TemporarilyUnavailable { get; set; }
    public long DeviceRevision { get; set; }
    public long SessionRevision { get; set; }
    public ClientSessionNotificationDto? Session { get; set; }
}

public class CustomerDto
{
    public Guid Id { get; set; }
    public string CustomerCode { get; set; } = string.Empty;
    public string Name { get; set; } = string.Empty;
    public string? Phone { get; set; }
    public string? Email { get; set; }
    public bool IsActive { get; set; }
    public string? Notes { get; set; }
    public DateTime CreatedAtUtc { get; set; }
}

public class SessionInvoiceDto
{
    public Guid Id { get; set; }
    public Guid SessionId { get; set; }
    public string InvoiceNumber { get; set; } = string.Empty;
    public decimal Subtotal { get; set; }
    public decimal DiscountAmount { get; set; }
    public decimal TaxAmount { get; set; }
    public decimal TotalAmount { get; set; }
    public string Currency { get; set; } = "INR";
    public string InvoiceStatus { get; set; } = string.Empty;
    public DateTime CreatedAtUtc { get; set; }
}

public class SessionPaymentDto
{
    public Guid Id { get; set; }
    public Guid InvoiceId { get; set; }
    public Guid SessionId { get; set; }
    public string PaymentType { get; set; } = string.Empty;
    public decimal Amount { get; set; }
    public string Currency { get; set; } = "INR";
    public string PaymentMethod { get; set; } = string.Empty;
    public string? PaymentReference { get; set; }
    public string PaymentStatus { get; set; } = string.Empty;
    public string IdempotencyKey { get; set; } = string.Empty;
    public DateTime PaidAt { get; set; }
}
