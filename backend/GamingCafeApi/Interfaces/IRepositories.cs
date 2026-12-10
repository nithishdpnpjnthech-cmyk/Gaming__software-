using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using GamingCafe.Api.Models;

namespace GamingCafe.Api.Interfaces;

public sealed class SessionConflictException(string message, Exception? innerException = null)
    : InvalidOperationException(message, innerException);

public interface IUserRepository
{
    Task<User?> GetByIdAsync(Guid id, CancellationToken ct = default);
    Task<User?> GetByUsernameAsync(string username, CancellationToken ct = default);
    Task<List<User>> GetAllAsync(CancellationToken ct = default);
    Task AddAsync(User user, CancellationToken ct = default);
    Task UpdateAsync(User user, CancellationToken ct = default);
    Task DeleteAsync(User user, CancellationToken ct = default);
    Task<List<string>> GetUserPermissionsAsync(Guid userId, CancellationToken ct = default);
}

public interface IDeviceRepository
{
    Task<bool> HasActiveCredentialAsync(Guid id, string thumbprint, CancellationToken ct = default);
    Task<Device?> GetByIdAsync(Guid id, CancellationToken ct = default);
    Task<Device?> GetByCodeAsync(string deviceCode, CancellationToken ct = default);
    Task<List<Device>> GetAllAsync(string? status = null, CancellationToken ct = default);
    Task AddAsync(Device device, CancellationToken ct = default);
    Task UpdateAsync(Device device, CancellationToken ct = default);
    Task SaveEnrollmentReviewAsync(AuditLog auditLog, SecurityEvent? securityEvent, CancellationToken ct = default);
    Task<DeviceCredential?> GetCredentialByThumbprintAsync(string thumbprint, CancellationToken ct = default);
    Task<DeviceCredential?> GetActiveCredentialByDeviceIdAsync(Guid deviceId, CancellationToken ct = default);
    Task AddCredentialAsync(DeviceCredential credential, CancellationToken ct = default);
    Task UpdateCredentialAsync(DeviceCredential credential, CancellationToken ct = default);
    Task UpdateDeviceStatusAsync(DeviceStatus status, CancellationToken ct = default);
    Task AddHeartbeatAsync(DeviceHeartbeat heartbeat, CancellationToken ct = default);
    Task AddConnectionLogAsync(DeviceConnectionLog log, CancellationToken ct = default);
    Task AddNetworkInterfacesAsync(IEnumerable<DeviceNetworkInterface> nics, CancellationToken ct = default);
}

public interface ICommandRepository
{
    Task<DeviceCommand?> GetByIdAsync(Guid id, CancellationToken ct = default);
    Task<List<DeviceCommand>> GetByDeviceIdAsync(Guid deviceId, int limit = 50, CancellationToken ct = default);
    Task<List<DeviceCommand>> GetPendingCommandsForDeviceAsync(Guid deviceId, CancellationToken ct = default);
    Task<List<DeviceCommand>> GetUnresolvedCommandsForDeviceAsync(Guid deviceId, CancellationToken ct = default);
    Task AddCommandAsync(DeviceCommand command, CancellationToken ct = default);
    Task AddPowerCommandReservationAsync(DeviceCommand command, DeviceCommandLog log, AuditLog auditLog, CancellationToken ct = default);
    Task<GamingCafe.Shared.DTOs.MaintenanceLeaseDto> AcquireMaintenanceLeaseAsync(Guid deviceId, Guid adminUserId, string purpose, int durationMinutes, CancellationToken ct = default);
    Task<bool> ReleaseMaintenanceLeaseAsync(Guid deviceId, Guid? leaseId, Guid adminUserId, CancellationToken ct = default);
    Task<bool> MarkDispatchedAsync(DeviceCommand command, CancellationToken ct = default);
    Task<bool> CompleteCommandAsync(DeviceCommand command, DeviceCommandLog log, CancellationToken ct = default);
    Task AddCommandLogAsync(DeviceCommandLog log, CancellationToken ct = default);
}

public interface ILogRepository
{
    Task AddAuditLogAsync(AuditLog log, CancellationToken ct = default);
    Task<List<AuditLog>> GetAuditLogsAsync(int limit = 100, CancellationToken ct = default);
    Task<List<AuditLog>> QueryAuditLogsAsync(int offset, int limit, string? action, string? targetType, string? search, DateTime? fromUtc, DateTime? toUtc, CancellationToken ct = default);
    Task AddSecurityEventAsync(SecurityEvent securityEvent, CancellationToken ct = default);
    Task<List<SecurityEvent>> GetSecurityEventsAsync(int limit = 100, CancellationToken ct = default, Guid? branchId = null);
    Task AddAgentLogsAsync(IEnumerable<AgentLog> logs, CancellationToken ct = default);
    Task<List<AgentLog>> GetAgentLogsByDeviceIdAsync(Guid deviceId, int limit = 100, CancellationToken ct = default);
}

public interface ISystemSettingsRepository
{
    Task<string?> GetSettingValueAsync(string key, CancellationToken ct = default);
    Task SetSettingValueAsync(string key, string jsonValue, Guid? updatedBy = null, CancellationToken ct = default);
    Task<Dictionary<string, string>> GetAllSettingsAsync(CancellationToken ct = default);
}

public interface ISessionRepository
{
    bool HasActiveTransaction { get; }
    Task<GamingSession?> GetByIdAsync(Guid id, CancellationToken ct = default);
    Task<GamingSession?> GetActiveSessionForDeviceAsync(Guid deviceId, CancellationToken ct = default);
    Task<List<GamingSession>> GetAllSessionsAsync(string? status = null, int limit = 100, CancellationToken ct = default);
    Task<List<GamingSession>> GetActiveSessionsAsync(CancellationToken ct = default);
    Task<Guid?> GetAssignedDeviceForStationAsync(Guid stationId, CancellationToken ct = default);
    Task CreateSessionAsync(GamingSession session, AuditLog auditLog, CancellationToken ct = default);
    Task CreateSessionWithPowerCommandGuardAsync(GamingSession session, AuditLog auditLog, CancellationToken ct = default);
    Task UpdateSessionAsync(GamingSession session, CancellationToken ct = default);
    Task SaveLifecycleAsync(GamingSession session, SessionEvent sessionEvent, AuditLog? audit, CancellationToken ct = default);
    Task SaveExtensionAsync(GamingSession session, SessionExtensionRequest? request, SessionInvoice invoice, SessionEvent sessionEvent, AuditLog audit, CancellationToken ct = default);
    Task SaveCancellationAsync(GamingSession session, IReadOnlyCollection<SessionInvoice> invoices, SessionEvent sessionEvent, AuditLog audit, CancellationToken ct = default);
    Task SaveDiscountAsync(GamingSession session, SessionInvoice invoice, SessionEvent sessionEvent, AuditLog audit, CancellationToken ct = default);
    Task AddQuoteAsync(PricingQuote quote, CancellationToken ct = default);
    Task<PricingQuote?> GetQuoteByIdAsync(Guid id, CancellationToken ct = default);

    Task<List<SessionPackage>> GetActivePackagesAsync(CancellationToken ct = default);
    Task<SessionPackage?> GetPackageByIdAsync(Guid id, CancellationToken ct = default);
    Task<SessionRate?> GetDefaultRateAsync(CancellationToken ct = default);
    Task<SessionRate?> GetRateByIdAsync(Guid id, CancellationToken ct = default);
    Task<List<SessionRate>> GetActiveRatesAsync(CancellationToken ct = default);

    Task<SessionExtensionRequest?> GetExtensionRequestByIdAsync(Guid id, CancellationToken ct = default);
    Task<List<SessionExtensionRequest>> GetPendingExtensionRequestsAsync(CancellationToken ct = default);
    Task AddExtensionRequestAsync(GamingSession session, SessionExtensionRequest request, CancellationToken ct = default);
    Task UpdateExtensionRequestAsync(SessionExtensionRequest request, CancellationToken ct = default);
    Task RejectExtensionRequestAsync(SessionExtensionRequest request, AuditLog audit, CancellationToken ct = default);

    Task AddTransactionAsync(SessionTransaction transaction, CancellationToken ct = default);
    Task<List<SessionTransaction>> GetTransactionsForSessionAsync(Guid sessionId, CancellationToken ct = default);
    Task<SessionTransaction?> GetTransactionByIdempotencyKeyAsync(string idempotencyKey, CancellationToken ct = default);

    Task RecordSessionEventAsync(SessionEvent sessionEvent, CancellationToken ct = default);
    Task<List<SessionEvent>> GetEventsForSessionAsync(Guid sessionId, CancellationToken ct = default);

    Task<SessionInvoice> CreateInvoiceAsync(SessionInvoice invoice, CancellationToken ct = default);
    Task<SessionInvoice?> GetInvoiceByIdAsync(Guid id, CancellationToken ct = default);
    Task<List<SessionInvoice>> GetInvoicesForSessionAsync(Guid sessionId, CancellationToken ct = default);
    Task UpdateInvoiceAsync(SessionInvoice invoice, CancellationToken ct = default);

    Task<SessionPayment> AddPaymentAsync(SessionPayment payment, CancellationToken ct = default);
    Task<List<SessionPayment>> GetPaymentsForInvoiceAsync(Guid invoiceId, CancellationToken ct = default);
    Task<List<SessionPayment>> GetPaymentsForSessionAsync(Guid sessionId, CancellationToken ct = default);
    Task<SessionPayment?> GetPaymentByIdempotencyKeyAsync(string idempotencyKey, CancellationToken ct = default);

    Task<Customer?> GetCustomerByIdAsync(Guid id, CancellationToken ct = default);
    Task<Customer?> GetCustomerByPhoneAsync(string phone, CancellationToken ct = default);
    Task<Customer> CreateCustomerAsync(Customer customer, CancellationToken ct = default);
}
