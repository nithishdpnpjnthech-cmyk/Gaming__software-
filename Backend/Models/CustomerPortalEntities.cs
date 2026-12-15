namespace GamingCafe.Api.Models;

/// <summary>
/// Sign-in identity of a self-registered customer (one per <see cref="Customer"/>). The password is a BCrypt hash; the
/// mobile number is verified by OTP before the account exists. Staff never see either secret.
/// </summary>
public class CustomerAccount
{
    public Guid CustomerId { get; set; }
    public Customer? Customer { get; set; }
    public string Username { get; set; } = string.Empty;
    public string UsernameNormalized { get; set; } = string.Empty;
    public string MobileE164 { get; set; } = string.Empty;
    public string PasswordHash { get; set; } = string.Empty;
    public DateTime MobileVerifiedAtUtc { get; set; }
    public string TermsVersion { get; set; } = string.Empty;
    public DateTime TermsAcceptedAtUtc { get; set; }
    public int FailedLoginCount { get; set; }
    public DateTime? LockedUntilUtc { get; set; }
    public DateTime PasswordChangedAtUtc { get; set; }
    public DateTime CreatedAtUtc { get; set; }
    public DateTime UpdatedAtUtc { get; set; }
}

/// <summary>
/// One OTP sent to a mobile number. Only an HMAC of the code is stored. Single use (ConsumedAtUtc), bounded attempts,
/// expiry and resend cooldown. A decoy challenge (recovery for an unknown account) sends nothing and can never succeed, so
/// recovery does not reveal which numbers have accounts.
/// </summary>
public class CustomerOtpChallenge
{
    public Guid Id { get; set; }
    public string Purpose { get; set; } = string.Empty; // REGISTER, LOGIN, RECOVERY
    public Guid? CustomerId { get; set; }
    public Customer? Customer { get; set; }
    public string MobileE164 { get; set; } = string.Empty;
    public Guid? DeviceId { get; set; }
    public Device? Device { get; set; }
    public string CodeHash { get; set; } = string.Empty;
    /// <summary>REGISTER only: name, username, BCrypt hash, email and terms version, applied when the OTP is verified.</summary>
    public string? RegistrationPayload { get; set; }
    public int Attempts { get; set; }
    public int MaxAttempts { get; set; }
    public int SendCount { get; set; }
    public bool IsDecoy { get; set; }
    public DateTime LastSentAtUtc { get; set; }
    public DateTime ExpiresAtUtc { get; set; }
    public DateTime? ConsumedAtUtc { get; set; }
    public DateTime CreatedAtUtc { get; set; }
}

/// <summary>A signed-in customer at one gaming station. Only a SHA-256 of the bearer token is stored.</summary>
public class CustomerPortalSession
{
    public Guid Id { get; set; }
    public Guid CustomerId { get; set; }
    public Customer? Customer { get; set; }
    public Guid DeviceId { get; set; }
    public Device? Device { get; set; }
    public string TokenHash { get; set; } = string.Empty;
    public DateTime CreatedAtUtc { get; set; }
    public DateTime ExpiresAtUtc { get; set; }
    public DateTime? RevokedAtUtc { get; set; }
    public DateTime LastUsedAtUtc { get; set; }
}

/// <summary>
/// Admin-issued, short-lived, single-use (or limited-use) code that lets a new gaming PC be approved at registration.
/// Only an HMAC of the code is stored; the code itself is shown once to the administrator.
/// </summary>
public class DeviceEnrollmentCode
{
    public Guid Id { get; set; }
    public string CodeHash { get; set; } = string.Empty;
    public string? StationName { get; set; }
    public Guid CreatedByUserId { get; set; }
    public User? CreatedByUser { get; set; }
    public DateTime CreatedAtUtc { get; set; }
    public DateTime ExpiresAtUtc { get; set; }
    public int MaxUses { get; set; } = 1;
    public int UseCount { get; set; }
    public DateTime? RevokedAtUtc { get; set; }
    public Guid? RevokedByUserId { get; set; }
    public DateTime? LastUsedAtUtc { get; set; }
    public Guid? LastUsedDeviceId { get; set; }
    public Device? LastUsedDevice { get; set; }
}

/// <summary>
/// A customer-paid session waiting for proof that the gaming PC actually unlocked. Durable, so a Backend restart resumes
/// reconciliation. PENDING_UNLOCK -> ACTIVE (Agent confirmed the unlock) or REFUNDED (unlock failed or never confirmed:
/// wallet refunded once, session cancelled, station locked) or REVIEW (compensation kept failing: staff must check).
/// </summary>
public class SessionActivation
{
    public Guid Id { get; set; }
    public Guid SessionId { get; set; }
    public GamingSession? Session { get; set; }
    public Guid CustomerId { get; set; }
    public Guid DeviceId { get; set; }
    public Guid InvoiceId { get; set; }
    public decimal Amount { get; set; }
    public string Status { get; set; } = "PENDING_UNLOCK";
    public Guid? UnlockCommandId { get; set; }
    public int Attempts { get; set; }
    public string? Detail { get; set; }
    public DateTime CreatedAtUtc { get; set; }
    public DateTime DeadlineUtc { get; set; }
    public DateTime? ResolvedAtUtc { get; set; }
}

/// <summary>
/// A customer's wallet-paid extension request (one per request key). A retry with the same key finds the extension it
/// already made instead of extending again. Kept in its own table so session loading never depends on it.
/// </summary>
public class CustomerExtensionOrder
{
    public Guid Id { get; set; } = Guid.NewGuid();
    public string IdempotencyKey { get; set; } = string.Empty;
    public Guid CustomerId { get; set; }
    public Customer? Customer { get; set; }
    public Guid SessionId { get; set; }
    public GamingSession? Session { get; set; }
    public Guid ExtensionRequestId { get; set; }
    public SessionExtensionRequest? ExtensionRequest { get; set; }
    public DateTime CreatedAtUtc { get; set; } = DateTime.UtcNow;
}
