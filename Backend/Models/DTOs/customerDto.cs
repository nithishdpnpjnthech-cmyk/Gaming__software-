using System.ComponentModel.DataAnnotations;

namespace GamingCafe.Api.Models.DTOs;

public sealed record SaveCustomerRequest(
    [Required, StringLength(100)] string Name,
    [Phone, StringLength(20)] string? Phone,
    [EmailAddress, StringLength(100)] string? Email,
    bool IsActive = true);

public sealed record CustomerSessionDto(Guid Id, string Status, DateTime? StartedAt, decimal TotalAmount);

public sealed record CustomerPaymentItemDto(
    Guid Id,
    string SourceType,
    string? ReferenceNumber,
    Guid? InvoiceId,
    Guid? SessionId,
    Guid? OrderId,
    decimal Amount,
    string Currency,
    string PaymentMethod,
    string PaymentStatus,
    DateTime OccurredAtUtc,
    string? Notes);

public sealed record CustomerPaymentSummaryDto(
    decimal TotalPaid,
    decimal TotalRefunded,
    decimal OutstandingBalance,
    decimal WalletBalance,
    string? ActiveMembershipName);

public sealed record CustomerPaymentHistoryResponseDto(
    Guid CustomerId,
    CustomerPaymentSummaryDto Summary,
    int TotalCount,
    List<CustomerPaymentItemDto> Items);
