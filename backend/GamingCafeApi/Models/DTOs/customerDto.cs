using System.ComponentModel.DataAnnotations;

namespace GamingCafe.Api.Models.DTOs;

public sealed record SaveCustomerRequest(
    [Required, StringLength(100)] string Name,
    [Phone, StringLength(20)] string? Phone,
    [EmailAddress, StringLength(100)] string? Email,
    bool IsActive = true);

public sealed record CustomerSessionDto(Guid Id, string Status, DateTime? StartedAt, decimal TotalAmount);
