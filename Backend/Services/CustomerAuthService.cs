using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using GamingCafe.Api.Data;
using GamingCafe.Api.Models;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Query;

namespace GamingCafe.Api.Services;

/// <summary>A customer-facing failure: a stable code, a message safe to show on the gaming PC, and an HTTP status.</summary>
public sealed class CustomerAuthException(string code, string message, int status) : Exception(message)
{
    public string Code { get; } = code;
    public int Status { get; } = status;
}

public sealed record OtpChallengeResult(Guid ChallengeId, string MaskedMobile, DateTime ExpiresAtUtc, DateTime ResendAvailableAtUtc);
public sealed record CustomerProfile(Guid CustomerId, string Name, string Username, string MaskedMobile, string? Email);
public sealed record CustomerSignInResult(string SessionToken, DateTime ExpiresAtUtc, CustomerProfile Customer);

public sealed record CustomerRegistrationRequest(
    string FullName, string Mobile, string Username, string Password, string ConfirmPassword, string? Email, bool AcceptTerms, string? TermsVersion);

/// <summary>
/// Customer self-registration, sign-in and recovery for gaming PCs. Separate from staff (users) and device credentials:
/// a customer session is an opaque token bound to one gaming station, stored only as a SHA-256 hash.
/// Security: BCrypt passwords; OTP stored only as an HMAC; 5-minute expiry; 5 attempts; 30 s resend cooldown; 3 sends;
/// single use (atomic consume); limits per mobile number and per station; generic sign-in failures; recovery never reveals
/// whether an account exists. Registration alone never unlocks a PC: gaming access still needs a paid session.
/// </summary>
public sealed class CustomerAuthService(GamingCafeDbContext db, ISmsSender sms, SecretCodeHasher hasher, ILogger<CustomerAuthService>? logger = null)
{
    public const string CurrentTermsVersion = "2026-12";
    public static readonly TimeSpan OtpLifetime = TimeSpan.FromMinutes(5);
    public static readonly TimeSpan ResendCooldown = TimeSpan.FromSeconds(30);
    public static readonly TimeSpan SessionLifetime = TimeSpan.FromHours(8);
    public static readonly TimeSpan LockoutDuration = TimeSpan.FromMinutes(15);
    public const int OtpMaxAttempts = 5;
    public const int OtpMaxSends = 3;
    public const int MaxChallengesPerMobilePerHour = 5;
    public const int MaxChallengesPerDevicePerHour = 20;
    public const int MaxFailedLogins = 5;
    private const string OtpPurpose = "customer-otp";
    // Verified against when the identifier is unknown, so a wrong username costs the same time as a wrong password.
    private static readonly string DummyHash = BCrypt.Net.BCrypt.HashPassword("gcms-timing-equalizer");
    private const string GenericSignInFailure = "Invalid username/mobile or password. After repeated failures sign-in pauses for 15 minutes; use Forgot password if needed.";

    private static readonly Regex UsernamePattern = new("^[a-z][a-z0-9._-]{2,31}$", RegexOptions.Compiled | RegexOptions.CultureInvariant);

    // ---------------------------------------------------------------- normalisation and validation (pure)

    /// <summary>E.164 form of a mobile number; a 10-digit number gets the default country code (+91).</summary>
    public static string NormalizeMobile(string? input, string defaultCountryCode = "91")
    {
        var raw = (input ?? string.Empty).Trim();
        var digits = new string(raw.Where(char.IsDigit).ToArray());
        if (raw.StartsWith('+')) { /* keep as given */ }
        else if (raw.StartsWith("00")) digits = digits[2..];
        else if (digits.Length == 11 && digits[0] == '0') digits = defaultCountryCode + digits[1..];
        else if (digits.Length == 10) digits = defaultCountryCode + digits;
        if (digits.Length is < 8 or > 15 || digits[0] == '0')
            throw new CustomerAuthException("invalid_mobile", "Enter a valid mobile number.", 400);
        return "+" + digits;
    }

    public static string MaskMobile(string e164) => e164.Length <= 6 ? "******" : e164[..3] + new string('*', e164.Length - 6) + e164[^3..];

    public static string NormalizeUsername(string? input) => (input ?? string.Empty).Trim().ToLowerInvariant();

    public static void ValidatePassword(string? password, string? confirm, string username)
    {
        if (string.IsNullOrEmpty(password) || password.Length < 8 || password.Length > 128)
            throw new CustomerAuthException("weak_password", "Use a password of 8 to 128 characters.", 400);
        if (!password.Any(char.IsLetter) || !password.Any(char.IsDigit))
            throw new CustomerAuthException("weak_password", "The password needs at least one letter and one digit.", 400);
        if (string.Equals(password, username, StringComparison.OrdinalIgnoreCase))
            throw new CustomerAuthException("weak_password", "The password must not be the same as the username.", 400);
        if (password != confirm)
            throw new CustomerAuthException("password_mismatch", "The passwords do not match.", 400);
    }

    private static string NewOtp() => RandomNumberGenerator.GetInt32(0, 1_000_000).ToString("D6");
    private static string NewToken() => Convert.ToBase64String(RandomNumberGenerator.GetBytes(32)).TrimEnd('=').Replace('+', '-').Replace('/', '_');
    public static string HashToken(string token) => Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(token)));

    // ---------------------------------------------------------------- registration

    public async Task<OtpChallengeResult> StartRegistrationAsync(Guid deviceId, CustomerRegistrationRequest request, CancellationToken ct = default)
    {
        var name = (request.FullName ?? string.Empty).Trim();
        if (name.Length is < 2 or > 80) throw new CustomerAuthException("invalid_name", "Enter your full name (2 to 80 characters).", 400);
        var username = NormalizeUsername(request.Username);
        if (!UsernamePattern.IsMatch(username))
            throw new CustomerAuthException("invalid_username", "Usernames are 3 to 32 characters: letters, digits, dot, dash or underscore, starting with a letter.", 400);
        ValidatePassword(request.Password, request.ConfirmPassword, username);
        string? email = string.IsNullOrWhiteSpace(request.Email) ? null : request.Email.Trim();
        if (email != null && (email.Length > 100 || !Regex.IsMatch(email, @"^[^@\s]+@[^@\s]+\.[^@\s]+$")))
            throw new CustomerAuthException("invalid_email", "Enter a valid email address or leave it empty.", 400);
        if (!request.AcceptTerms) throw new CustomerAuthException("terms_required", "Accept the terms and privacy notice to create an account.", 400);
        var mobile = NormalizeMobile(request.Mobile);

        if (await db.CustomerAccounts.AnyAsync(a => a.UsernameNormalized == username, ct))
            throw new CustomerAuthException("username_taken", "That username is taken. Choose another one.", 409);
        if (await db.CustomerAccounts.AnyAsync(a => a.MobileE164 == mobile, ct))
            throw new CustomerAuthException("mobile_registered", "This mobile number already has an account. Use Sign in, or Forgot password to recover it.", 409);

        var payload = JsonSerializer.Serialize(new RegistrationPayload(name, username, request.Username!.Trim(),
            BCrypt.Net.BCrypt.HashPassword(request.Password), email, request.TermsVersion ?? CurrentTermsVersion));
        return await IssueChallengeAsync("REGISTER", null, mobile, deviceId, payload, decoy: false, ct);
    }

    public async Task<CustomerSignInResult> VerifyRegistrationAsync(Guid deviceId, Guid challengeId, string code, CancellationToken ct = default)
    {
        var challenge = await VerifyCodeAsync(deviceId, challengeId, "REGISTER", code, ct);
        var payload = JsonSerializer.Deserialize<RegistrationPayload>(challenge.RegistrationPayload!)!;
        var device = await db.Devices.AsNoTracking().FirstAsync(d => d.Id == deviceId, ct);
        var now = DateTime.UtcNow;
        var customer = new Customer
        {
            Id = Guid.NewGuid(), BranchId = device.BranchId, CustomerCode = $"CUST-{Guid.NewGuid():N}", Name = payload.Name,
            Phone = challenge.MobileE164, Email = payload.Email, IsActive = true, Notes = "Self-registered on a gaming PC",
            CreatedAtUtc = now, UpdatedAtUtc = now,
        };
        db.Customers.Add(customer);
        db.CustomerAccounts.Add(new CustomerAccount
        {
            CustomerId = customer.Id, Username = payload.DisplayUsername, UsernameNormalized = payload.Username, MobileE164 = challenge.MobileE164,
            PasswordHash = payload.PasswordHash, MobileVerifiedAtUtc = now, TermsVersion = payload.TermsVersion, TermsAcceptedAtUtc = now,
            PasswordChangedAtUtc = now, CreatedAtUtc = now, UpdatedAtUtc = now,
        });
        db.AuditLogs.Add(new AuditLog { Action = "CUSTOMER_SELF_REGISTERED", TargetType = "Customer", TargetId = customer.Id,
            Details = JsonSerializer.Serialize(new { deviceId, username = payload.Username }), OccurredAt = now });
        try { await db.SaveChangesAsync(ct); }
        catch (DbUpdateException ex) when (ex.InnerException is Npgsql.PostgresException { SqlState: "23505" })
        {
            throw new CustomerAuthException("already_registered", "This username or mobile number was registered a moment ago. Use Sign in.", 409);
        }
        return await CreateSessionAsync(customer.Id, deviceId, ct);
    }

    // ---------------------------------------------------------------- sign-in

    public async Task<OtpChallengeResult> StartLoginAsync(Guid deviceId, string? identifier, string? password, CancellationToken ct = default)
    {
        var account = await FindAccountAsync(identifier, ct);
        var now = DateTime.UtcNow;
        // The attempt is counted before the password is checked, so guesses sent at the same moment cannot pass the limit.
        if (account is null || !await ReserveLoginAttemptAsync(account.CustomerId, now, ct))
        {
            BCrypt.Net.BCrypt.Verify(password ?? string.Empty, DummyHash);
            throw new CustomerAuthException("invalid_credentials", GenericSignInFailure, 401);
        }
        if (!BCrypt.Net.BCrypt.Verify(password ?? string.Empty, account.PasswordHash))
        {
            await PauseSignInIfSpentAsync(account.CustomerId, now);
            throw new CustomerAuthException("invalid_credentials", GenericSignInFailure, 401);
        }
        await UpdateRowsAsync(db.CustomerAccounts.Where(a => a.CustomerId == account.CustomerId),
            s => s.SetProperty(a => a.FailedLoginCount, 0).SetProperty(a => a.LockedUntilUtc, (DateTime?)null).SetProperty(a => a.UpdatedAtUtc, now),
            a => { a.FailedLoginCount = 0; a.LockedUntilUtc = null; a.UpdatedAtUtc = now; }, ct);
        var customer = await db.Customers.AsNoTracking().FirstAsync(c => c.Id == account.CustomerId, ct);
        if (!customer.IsActive) throw new CustomerAuthException("account_inactive", "This account is not active. Please ask at the counter.", 403);
        return await IssueChallengeAsync("LOGIN", account.CustomerId, account.MobileE164, deviceId, null, decoy: false, ct);
    }

    /// <summary>Uses up one password attempt. False while sign-in is paused or when every attempt is taken.</summary>
    private async Task<bool> ReserveLoginAttemptAsync(Guid customerId, DateTime now, CancellationToken ct)
    {
        var reserved = await UpdateRowsAsync(
            db.CustomerAccounts.Where(a => a.CustomerId == customerId && (a.LockedUntilUtc == null || a.LockedUntilUtc <= now) && a.FailedLoginCount < MaxFailedLogins),
            s => s.SetProperty(a => a.FailedLoginCount, a => a.FailedLoginCount + 1).SetProperty(a => a.UpdatedAtUtc, now),
            a => { a.FailedLoginCount++; a.UpdatedAtUtc = now; }, ct);
        if (reserved == 1) return true;
        // Also here: if the request that used the last attempt never finished, the pause must still start (and so end).
        await PauseSignInIfSpentAsync(customerId, now);
        return false;
    }

    // Not cancellable: a caller who disconnects must not avoid the pause.
    private Task<int> PauseSignInIfSpentAsync(Guid customerId, DateTime now)
    {
        DateTime? until = now + LockoutDuration;
        return UpdateRowsAsync(db.CustomerAccounts.Where(a => a.CustomerId == customerId && a.FailedLoginCount >= MaxFailedLogins),
            s => s.SetProperty(a => a.LockedUntilUtc, until).SetProperty(a => a.FailedLoginCount, 0).SetProperty(a => a.UpdatedAtUtc, now),
            a => { a.LockedUntilUtc = until; a.FailedLoginCount = 0; a.UpdatedAtUtc = now; }, CancellationToken.None);
    }

    public async Task<CustomerSignInResult> VerifyLoginAsync(Guid deviceId, Guid challengeId, string code, CancellationToken ct = default)
    {
        var challenge = await VerifyCodeAsync(deviceId, challengeId, "LOGIN", code, ct);
        return await CreateSessionAsync(challenge.CustomerId!.Value, deviceId, ct);
    }

    // ---------------------------------------------------------------- recovery

    /// <summary>Always answers the same way; an unknown identifier gets a decoy challenge that sends nothing and never verifies.</summary>
    public async Task<OtpChallengeResult> StartRecoveryAsync(Guid deviceId, string? identifier, CancellationToken ct = default)
    {
        var account = await FindAccountAsync(identifier, ct);
        string mobile;
        try { mobile = account?.MobileE164 ?? NormalizeMobile(identifier); }
        catch (CustomerAuthException) { mobile = DecoyMobile(identifier); }
        var result = await IssueChallengeAsync("RECOVERY", account?.CustomerId, mobile, deviceId, null, decoy: account is null, ct);
        return result with { MaskedMobile = "your registered mobile number" };
    }

    public async Task CompleteRecoveryAsync(Guid deviceId, Guid challengeId, string code, string? newPassword, string? confirmPassword, CancellationToken ct = default)
    {
        // Checked before the code is touched, so a typing slip does not use up the one-time code. The username rule needs the
        // account, so it is checked only once the right code proves who is asking.
        ValidatePassword(newPassword, confirmPassword, string.Empty);
        var challenge = await VerifyCodeAsync(deviceId, challengeId, "RECOVERY", code, ct, async proven =>
        {
            var username = await db.CustomerAccounts.Where(a => a.CustomerId == proven.CustomerId).Select(a => a.UsernameNormalized).FirstAsync(ct);
            ValidatePassword(newPassword, confirmPassword, username);
        });
        var account = await db.CustomerAccounts.FirstAsync(a => a.CustomerId == challenge.CustomerId, ct);
        var now = DateTime.UtcNow;
        account.PasswordHash = BCrypt.Net.BCrypt.HashPassword(newPassword);
        account.PasswordChangedAtUtc = now;
        account.FailedLoginCount = 0;
        account.LockedUntilUtc = null;
        account.UpdatedAtUtc = now;
        await RevokeSessionsAsync(db.CustomerPortalSessions.Where(s => s.CustomerId == account.CustomerId && s.RevokedAtUtc == null), now, ct);
        db.AuditLogs.Add(new AuditLog { Action = "CUSTOMER_PASSWORD_RESET", TargetType = "Customer", TargetId = account.CustomerId,
            Details = JsonSerializer.Serialize(new { deviceId }), OccurredAt = now });
        await db.SaveChangesAsync(ct);
    }

    // ---------------------------------------------------------------- resend, session, logout

    public async Task<OtpChallengeResult> ResendAsync(Guid deviceId, Guid challengeId, CancellationToken ct = default)
    {
        var now = DateTime.UtcNow;
        var challenge = await db.CustomerOtpChallenges.AsNoTracking().FirstOrDefaultAsync(c => c.Id == challengeId && c.DeviceId == deviceId, ct)
            ?? throw new CustomerAuthException("challenge_not_found", "This verification has expired. Start again.", 404);
        if (challenge.ConsumedAtUtc != null || challenge.ExpiresAtUtc <= now || challenge.Attempts >= challenge.MaxAttempts)
            throw new CustomerAuthException("challenge_closed", "This verification has expired. Start again.", 410);
        if (challenge.LastSentAtUtc + ResendCooldown > now)
            throw new CustomerAuthException("resend_cooldown", $"Wait {(int)Math.Ceiling((challenge.LastSentAtUtc + ResendCooldown - now).TotalSeconds)} seconds before requesting a new code.", 429);
        if (challenge.SendCount >= OtpMaxSends)
            throw new CustomerAuthException("resend_limit", "No more codes can be sent for this attempt. Start again in a few minutes.", 429);
        var code = NewOtp();
        var codeHash = hasher.Hash(OtpPurpose, challenge.Id + ":" + code);
        var expires = now + OtpLifetime;
        var cooledDownSince = now - ResendCooldown;
        // The checks above choose the message; this condition decides. Of several resends at once, only one sends an SMS.
        var claimed = await UpdateRowsAsync(
            db.CustomerOtpChallenges.Where(c => c.Id == challenge.Id && c.ConsumedAtUtc == null && c.SendCount < OtpMaxSends && c.LastSentAtUtc <= cooledDownSince),
            s => s.SetProperty(c => c.CodeHash, codeHash).SetProperty(c => c.SendCount, c => c.SendCount + 1)
                .SetProperty(c => c.LastSentAtUtc, now).SetProperty(c => c.ExpiresAtUtc, expires),
            c => { c.CodeHash = codeHash; c.SendCount++; c.LastSentAtUtc = now; c.ExpiresAtUtc = expires; }, ct);
        if (claimed != 1)
            throw new CustomerAuthException("resend_cooldown", $"A code was just sent. Wait {(int)ResendCooldown.TotalSeconds} seconds before requesting another.", 429);
        if (!challenge.IsDecoy) await SendOtpAsync(challenge.MobileE164, code, ct);
        return new OtpChallengeResult(challenge.Id, challenge.Purpose == "RECOVERY" ? "your registered mobile number" : MaskMobile(challenge.MobileE164),
            expires, now + ResendCooldown);
    }

    /// <summary>The signed-in customer for a token presented by this station, or null (expired, revoked, other station).</summary>
    public async Task<CustomerProfile?> GetSessionCustomerAsync(Guid deviceId, string? token, CancellationToken ct = default)
    {
        if (string.IsNullOrWhiteSpace(token)) return null;
        var hash = HashToken(token);
        var now = DateTime.UtcNow;
        // Always read from the database (no tracking): revocations are set-based updates that bypass the change tracker.
        var session = await db.CustomerPortalSessions.AsNoTracking().FirstOrDefaultAsync(s => s.TokenHash == hash, ct);
        if (session is null || session.DeviceId != deviceId || session.RevokedAtUtc != null || session.ExpiresAtUtc <= now) return null;
        var customer = await db.Customers.AsNoTracking().FirstOrDefaultAsync(c => c.Id == session.CustomerId && c.IsActive, ct);
        var account = await db.CustomerAccounts.AsNoTracking().FirstOrDefaultAsync(a => a.CustomerId == session.CustomerId, ct);
        if (customer is null || account is null) return null;
        if (now - session.LastUsedAtUtc > TimeSpan.FromMinutes(1))
        {
            if (db.Database.IsRelational())
                await db.CustomerPortalSessions.Where(s => s.Id == session.Id).ExecuteUpdateAsync(s => s.SetProperty(x => x.LastUsedAtUtc, now), ct);
            else { (await db.CustomerPortalSessions.FirstAsync(s => s.Id == session.Id, ct)).LastUsedAtUtc = now; await db.SaveChangesAsync(ct); }
        }
        return new CustomerProfile(customer.Id, customer.Name, account.Username, MaskMobile(account.MobileE164), customer.Email);
    }

    public async Task<bool> LogoutAsync(Guid deviceId, string? token, CancellationToken ct = default)
    {
        if (string.IsNullOrWhiteSpace(token)) return false;
        var hash = HashToken(token);
        var now = DateTime.UtcNow;
        return await RevokeSessionsAsync(db.CustomerPortalSessions.Where(s => s.TokenHash == hash && s.DeviceId == deviceId && s.RevokedAtUtc == null), now, ct) > 0;
    }

    /// <summary>Signs every customer out of a station (gaming session ended, station reset): the next customer starts clean.</summary>
    public Task<int> RevokeStationSessionsAsync(Guid deviceId, CancellationToken ct = default)
    {
        var now = DateTime.UtcNow;
        return RevokeSessionsAsync(db.CustomerPortalSessions.Where(s => s.DeviceId == deviceId && s.RevokedAtUtc == null), now, ct);
    }

    // Set-based updates on PostgreSQL (atomic, race-free); the in-memory development provider has no ExecuteUpdate and
    // no concurrency, so it updates tracked rows instead.
    private async Task<int> RevokeSessionsAsync(IQueryable<CustomerPortalSession> sessions, DateTime now, CancellationToken ct)
    {
        if (db.Database.IsRelational()) return await sessions.ExecuteUpdateAsync(s => s.SetProperty(x => x.RevokedAtUtc, now), ct);
        var rows = await sessions.ToListAsync(ct);
        foreach (var row in rows) row.RevokedAtUtc = now;
        await db.SaveChangesAsync(ct);
        return rows.Count;
    }

    // ---------------------------------------------------------------- internals

    private sealed record RegistrationPayload(string Name, string Username, string DisplayUsername, string PasswordHash, string? Email, string TermsVersion);

    private async Task<CustomerAccount?> FindAccountAsync(string? identifier, CancellationToken ct)
    {
        var value = (identifier ?? string.Empty).Trim();
        if (value.Length == 0) return null;
        var username = NormalizeUsername(value);
        var account = await db.CustomerAccounts.AsNoTracking().FirstOrDefaultAsync(a => a.UsernameNormalized == username, ct);
        if (account != null) return account;
        try
        {
            var mobile = NormalizeMobile(value);
            return await db.CustomerAccounts.AsNoTracking().FirstOrDefaultAsync(a => a.MobileE164 == mobile, ct);
        }
        catch (CustomerAuthException) { return null; }
    }

    // Stands in for the number of an identifier that is neither an account nor a mobile number. Each identifier gets its own
    // hourly limit, as a real account does. The leading zero means it can never be a real number.
    private static string DecoyMobile(string? identifier)
    {
        var hash = SHA256.HashData(Encoding.UTF8.GetBytes(NormalizeUsername(identifier)));
        return "+0" + (BitConverter.ToUInt64(hash) % 100_000_000_000_000UL).ToString("D14");
    }

    // Set-based on PostgreSQL so the condition and the write are one step; the in-memory development provider has neither
    // ExecuteUpdate nor real concurrency, so it changes tracked rows instead.
    private async Task<int> UpdateRowsAsync<T>(IQueryable<T> rows, Action<UpdateSettersBuilder<T>> setters, Action<T> apply, CancellationToken ct) where T : class
    {
        if (db.Database.IsRelational()) return await rows.ExecuteUpdateAsync(setters, ct);
        var tracked = await rows.ToListAsync(ct);
        foreach (var row in tracked) apply(row);
        await db.SaveChangesAsync(ct);
        return tracked.Count;
    }

    private async Task<OtpChallengeResult> IssueChallengeAsync(string purpose, Guid? customerId, string mobile, Guid deviceId, string? payload, bool decoy, CancellationToken ct)
    {
        var now = DateTime.UtcNow;
        var hourAgo = now.AddHours(-1);
        // Counting and adding happen under a lock per number and per PC, so requests sent together cannot all pass the count.
        // Every caller takes the number first, then the PC, so they cannot deadlock.
        await using var transaction = await DeviceWriteTransaction.BeginAsync(db, "otp-mobile:" + mobile, ct);
        if (transaction != null) await DeviceWriteTransaction.LockAsync(db, "otp-device:" + deviceId, ct);
        if (await db.CustomerOtpChallenges.CountAsync(c => c.MobileE164 == mobile && c.CreatedAtUtc > hourAgo, ct) >= MaxChallengesPerMobilePerHour)
            throw new CustomerAuthException("rate_limited", "Too many verification codes were requested for this number. Try again later.", 429);
        if (await db.CustomerOtpChallenges.CountAsync(c => c.DeviceId == deviceId && c.CreatedAtUtc > hourAgo, ct) >= MaxChallengesPerDevicePerHour)
            throw new CustomerAuthException("rate_limited", "Too many verification codes were requested on this PC. Please ask at the counter.", 429);
        var code = NewOtp();
        var challenge = new CustomerOtpChallenge
        {
            Id = Guid.NewGuid(), Purpose = purpose, CustomerId = customerId, MobileE164 = mobile, DeviceId = deviceId, RegistrationPayload = payload,
            MaxAttempts = OtpMaxAttempts, SendCount = 1, IsDecoy = decoy, LastSentAtUtc = now, ExpiresAtUtc = now + OtpLifetime, CreatedAtUtc = now,
        };
        // A decoy stores a hash no code can match: a random code that is never sent.
        challenge.CodeHash = hasher.Hash(OtpPurpose, challenge.Id + ":" + (decoy ? NewToken() : code));
        db.CustomerOtpChallenges.Add(challenge);
        await db.SaveChangesAsync(ct);
        if (transaction != null) await transaction.CommitAsync(ct); // the locks are released before the SMS provider is called
        if (!decoy) await SendOtpAsync(mobile, code, ct);
        return new OtpChallengeResult(challenge.Id, MaskMobile(mobile), challenge.ExpiresAtUtc, now + ResendCooldown);
    }

    private async Task SendOtpAsync(string mobile, string code, CancellationToken ct)
    {
        var result = await sms.SendAsync(mobile, $"Your GCMS verification code is {code}. It expires in 5 minutes. Never share this code.", ct);
        if (!result.Accepted)
        {
            logger?.LogWarning("OTP SMS was not accepted by provider {Provider}: {Error}", sms.ProviderName, result.Error);
            throw new CustomerAuthException("sms_unavailable", "The verification SMS could not be sent. Please ask at the counter.", 503);
        }
    }

    /// <summary>Checks a code; every check uses up an attempt; a right code consumes the challenge atomically (no replay).</summary>
    private async Task<CustomerOtpChallenge> VerifyCodeAsync(Guid deviceId, Guid challengeId, string purpose, string? code, CancellationToken ct,
        Func<CustomerOtpChallenge, Task>? beforeConsume = null)
    {
        var now = DateTime.UtcNow;
        // No tracking: attempts and consumption are changed by set-based updates, so every check reads the stored state.
        var challenge = await db.CustomerOtpChallenges.AsNoTracking().FirstOrDefaultAsync(c => c.Id == challengeId && c.Purpose == purpose && c.DeviceId == deviceId, ct)
            ?? throw new CustomerAuthException("challenge_not_found", "This verification has expired. Start again.", 404);
        if (challenge.ConsumedAtUtc != null || challenge.ExpiresAtUtc <= now)
            throw new CustomerAuthException("challenge_closed", "This code has expired or was already used. Request a new one.", 410);
        if (challenge.Attempts >= challenge.MaxAttempts)
            throw new CustomerAuthException("too_many_attempts", "Too many incorrect codes. Start again.", 429);
        // Counted before the code is compared, so guesses sent at the same moment cannot exceed the limit.
        var counted = await UpdateRowsAsync(db.CustomerOtpChallenges.Where(c => c.Id == challenge.Id && c.Attempts < c.MaxAttempts),
            s => s.SetProperty(c => c.Attempts, c => c.Attempts + 1), c => c.Attempts++, ct);
        if (counted != 1) throw new CustomerAuthException("too_many_attempts", "Too many incorrect codes. Start again.", 429);
        var normalized = new string((code ?? string.Empty).Where(char.IsDigit).ToArray());
        if (challenge.IsDecoy || normalized.Length != 6 || !hasher.Matches(OtpPurpose, challenge.Id + ":" + normalized, challenge.CodeHash))
        {
            var used = await db.CustomerOtpChallenges.Where(c => c.Id == challenge.Id).Select(c => c.Attempts).FirstAsync(ct);
            var left = Math.Max(0, challenge.MaxAttempts - used);
            throw new CustomerAuthException("incorrect_code", left > 0 ? $"Incorrect code. {left} attempt(s) left." : "Incorrect code. Start again.", 401);
        }
        if (beforeConsume != null) await beforeConsume(challenge);
        var consumed = await UpdateRowsAsync(db.CustomerOtpChallenges.Where(c => c.Id == challenge.Id && c.ConsumedAtUtc == null),
            s => s.SetProperty(c => c.ConsumedAtUtc, (DateTime?)now), c => c.ConsumedAtUtc = now, ct);
        if (consumed != 1) throw new CustomerAuthException("challenge_closed", "This code was already used. Request a new one.", 410);
        challenge.ConsumedAtUtc = now;
        return challenge;
    }

    private async Task<CustomerSignInResult> CreateSessionAsync(Guid customerId, Guid deviceId, CancellationToken ct)
    {
        var now = DateTime.UtcNow;
        // One signed-in customer per station: a new sign-in ends any earlier one on this PC.
        await RevokeStationSessionsAsync(deviceId, ct);
        var token = NewToken();
        db.CustomerPortalSessions.Add(new CustomerPortalSession
        {
            Id = Guid.NewGuid(), CustomerId = customerId, DeviceId = deviceId, TokenHash = HashToken(token),
            CreatedAtUtc = now, ExpiresAtUtc = now + SessionLifetime, LastUsedAtUtc = now,
        });
        await db.SaveChangesAsync(ct);
        var profile = await GetSessionCustomerAsync(deviceId, token, ct)
            ?? throw new CustomerAuthException("account_inactive", "This account is not active. Please ask at the counter.", 403);
        return new CustomerSignInResult(token, now + SessionLifetime, profile);
    }
}
