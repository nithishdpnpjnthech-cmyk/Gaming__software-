using System.Text.RegularExpressions;
using GamingCafe.Api.Data;
using GamingCafe.Api.Models;
using GamingCafe.Api.Services;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Npgsql;

namespace GamingCafe.IntegrationTests;

/// <summary>
/// Customer registration, OTP sign-in, recovery and device enrollment codes on real PostgreSQL (scratch schema per test),
/// with the development-only TestSmsSender standing in for an SMS gateway.
/// </summary>
[Collection("Branch and station migrations")]
public sealed class CustomerAuthPostgreSqlTests
{
    private sealed record Env(DbContextOptions<GamingCafeDbContext> Options, TestSmsSender Sms, SecretCodeHasher Hasher, Guid Station, Guid OtherStation, Guid Admin);

    private static readonly SecretCodeHasher Hasher = new(new ConfigurationBuilder()
        .AddInMemoryCollection(new Dictionary<string, string?> { ["Jwt:SecretKey"] = "integration-test-secret-key-at-least-32-bytes!" }).Build());

    private static async Task InSchemaAsync(Func<Env, Task> body)
    {
        var config = new NpgsqlConnectionStringBuilder(Environment.GetEnvironmentVariable(BranchFoundationMigrationTests.ConnectionVariable)!) { Pooling = false };
        Assert.Contains(config.Host, new[] { "127.0.0.1", "localhost" });
        Assert.StartsWith("gcms_branch_stage1_test_", config.Database, StringComparison.Ordinal);
        var schema = $"custauth_{Guid.NewGuid():N}";
        await using var admin = new NpgsqlConnection(config.ConnectionString);
        await admin.OpenAsync();
        await using (var create = new NpgsqlCommand($"CREATE SCHEMA {schema}", admin)) await create.ExecuteNonQueryAsync();
        config.SearchPath = schema;
        try
        {
            var options = new DbContextOptionsBuilder<GamingCafeDbContext>().UseNpgsql(config.ConnectionString).Options;
            var station = Guid.NewGuid(); var other = Guid.NewGuid(); var staff = Guid.NewGuid();
            await using (var seed = new GamingCafeDbContext(options))
            {
                await seed.Database.MigrateAsync();
                seed.Users.Add(new User { Id = staff, Username = $"adm-{Guid.NewGuid():N}"[..20], PasswordHash = "x" });
                seed.Devices.AddRange(
                    new Device { Id = station, DeviceCode = $"ST-{Guid.NewGuid():N}"[..14], DisplayName = "PC 1", RegistrationStatus = "APPROVED" },
                    new Device { Id = other, DeviceCode = $"ST-{Guid.NewGuid():N}"[..14], DisplayName = "PC 2", RegistrationStatus = "APPROVED" });
                await seed.SaveChangesAsync();
            }
            await body(new Env(options, new TestSmsSender(), Hasher, station, other, staff));
        }
        finally
        {
            await using var drop = new NpgsqlCommand($"DROP SCHEMA {schema} CASCADE", admin);
            await drop.ExecuteNonQueryAsync();
        }
    }

    private static CustomerAuthService Auth(GamingCafeDbContext db, Env env) => new(db, env.Sms, env.Hasher);
    private static string LastCode(Env env, string mobile) => Regex.Match(env.Sms.LastMessageTo(mobile)!, @"\b(\d{6})\b").Groups[1].Value;

    private static CustomerRegistrationRequest Registration(string username = "arjun_k", string mobile = "98765 43210", string password = "Arena2026!") =>
        new("Arjun Kumar", mobile, username, password, password, "arjun@example.com", true, null);

    private static async Task<CustomerSignInResult> RegisterAsync(Env env, string username = "arjun_k", string mobile = "9876543210")
    {
        await using var db = new GamingCafeDbContext(env.Options);
        var challenge = await Auth(db, env).StartRegistrationAsync(env.Station, Registration(username, mobile));
        return await Auth(db, env).VerifyRegistrationAsync(env.Station, challenge.ChallengeId, LastCode(env, CustomerAuthService.NormalizeMobile(mobile)));
    }

    [BranchFoundationFact]
    public Task Registration_VerifiedByOtp_CreatesTheCustomerSeenByAdmin_WithoutPlaintextSecrets() => InSchemaAsync(async env =>
    {
        var result = await RegisterAsync(env);
        Assert.Equal("Arjun Kumar", result.Customer.Name);
        Assert.Equal("+91*******210", result.Customer.MaskedMobile);
        await using var db = new GamingCafeDbContext(env.Options);
        var customer = await db.Customers.AsNoTracking().SingleAsync(c => c.Id == result.Customer.CustomerId);
        Assert.Equal("+919876543210", customer.Phone);   // shown in Admin > Customers like any customer
        var account = await db.CustomerAccounts.AsNoTracking().SingleAsync();
        Assert.StartsWith("$2", account.PasswordHash);  // BCrypt, never the password
        Assert.DoesNotContain("Arena2026!", account.PasswordHash);
        var challenge = await db.CustomerOtpChallenges.AsNoTracking().SingleAsync();
        Assert.Equal(64, challenge.CodeHash.Length);     // HMAC only; the 6-digit code is not stored
        Assert.NotNull(challenge.ConsumedAtUtc);
        Assert.DoesNotContain("Arena2026!", challenge.RegistrationPayload!);
        Assert.NotNull(await Auth(db, env).GetSessionCustomerAsync(env.Station, result.SessionToken));
    });

    [BranchFoundationFact]
    public Task Registration_RejectsDuplicatesWeakPasswordsAndMissingTerms() => InSchemaAsync(async env =>
    {
        await RegisterAsync(env);
        await using var db = new GamingCafeDbContext(env.Options);
        var auth = Auth(db, env);
        Assert.Equal("username_taken", (await Assert.ThrowsAsync<CustomerAuthException>(() => auth.StartRegistrationAsync(env.Station, Registration("ARJUN_K", "9000000001")))).Code);
        Assert.Equal("mobile_registered", (await Assert.ThrowsAsync<CustomerAuthException>(() => auth.StartRegistrationAsync(env.Station, Registration("someone", "+91 98765-43210")))).Code);
        Assert.Equal("weak_password", (await Assert.ThrowsAsync<CustomerAuthException>(() => auth.StartRegistrationAsync(env.Station, Registration("someone", "9000000001", "short")))).Code);
        Assert.Equal("terms_required", (await Assert.ThrowsAsync<CustomerAuthException>(() => auth.StartRegistrationAsync(env.Station,
            Registration("someone", "9000000001") with { AcceptTerms = false }))).Code);
    });

    [BranchFoundationFact]
    public Task Otp_WrongCodesAreLimited_UsedAndExpiredCodesCannotBeReplayed() => InSchemaAsync(async env =>
    {
        await using var db = new GamingCafeDbContext(env.Options);
        var auth = Auth(db, env);
        var c = await auth.StartRegistrationAsync(env.Station, Registration());
        var right = LastCode(env, "+919876543210");
        var wrong = right == "000000" ? "111111" : "000000";
        for (var i = 0; i < CustomerAuthService.OtpMaxAttempts; i++)
            Assert.Equal("incorrect_code", (await Assert.ThrowsAsync<CustomerAuthException>(() => auth.VerifyRegistrationAsync(env.Station, c.ChallengeId, wrong))).Code);
        Assert.Equal("too_many_attempts", (await Assert.ThrowsAsync<CustomerAuthException>(() => auth.VerifyRegistrationAsync(env.Station, c.ChallengeId, right))).Code);

        db.ChangeTracker.Clear();
        var second = await auth.StartRegistrationAsync(env.Station, Registration("second_user", "9000000002"));
        var code = LastCode(env, "+919000000002");
        Assert.Equal("challenge_not_found", (await Assert.ThrowsAsync<CustomerAuthException>(() => auth.VerifyRegistrationAsync(env.OtherStation, second.ChallengeId, code))).Code);
        await auth.VerifyRegistrationAsync(env.Station, second.ChallengeId, code);
        Assert.Equal("challenge_closed", (await Assert.ThrowsAsync<CustomerAuthException>(() => auth.VerifyRegistrationAsync(env.Station, second.ChallengeId, code))).Code);

        db.ChangeTracker.Clear();
        var third = await auth.StartRegistrationAsync(env.Station, Registration("third_user", "9000000003"));
        await db.Database.ExecuteSqlInterpolatedAsync($"UPDATE customer_otp_challenges SET expires_at_utc = now() - interval '1 second' WHERE id = {third.ChallengeId}");
        Assert.Equal("challenge_closed", (await Assert.ThrowsAsync<CustomerAuthException>(() => auth.VerifyRegistrationAsync(env.Station, third.ChallengeId, LastCode(env, "+919000000003")))).Code);
    });

    /// <summary>Runs the same request many times at once, each on its own connection, and returns each outcome's error code.</summary>
    private static async Task<string[]> AtOnceAsync(Env env, int count, Func<CustomerAuthService, Task> request)
    {
        var go = new TaskCompletionSource();
        var calls = Enumerable.Range(0, count).Select(_ => Task.Run(async () =>
        {
            await using var db = new GamingCafeDbContext(env.Options);
            await db.Database.OpenConnectionAsync();
            await go.Task;
            try { await request(Auth(db, env)); return "ok"; }
            catch (CustomerAuthException ex) { return ex.Code; }
        })).ToArray();
        await Task.Delay(500); // let every caller open its connection first
        go.SetResult();
        return await Task.WhenAll(calls);
    }

    [BranchFoundationFact]
    public Task ParallelWrongPasswords_CannotGetPastTheLockout() => InSchemaAsync(async env =>
    {
        await RegisterAsync(env);
        await AtOnceAsync(env, 12, auth => auth.StartLoginAsync(env.Station, "arjun_k", "Wrong2026!"));
        await using var db = new GamingCafeDbContext(env.Options);
        Assert.True((await db.CustomerAccounts.AsNoTracking().SingleAsync()).LockedUntilUtc > DateTime.UtcNow);
        await Assert.ThrowsAsync<CustomerAuthException>(() => Auth(db, env).StartLoginAsync(env.Station, "arjun_k", "Arena2026!"));
    });

    [BranchFoundationFact]
    public Task ParallelWrongCodes_AreLimitedToTheAttemptCount() => InSchemaAsync(async env =>
    {
        Guid challengeId;
        await using (var db = new GamingCafeDbContext(env.Options))
            challengeId = (await Auth(db, env).StartRegistrationAsync(env.Station, Registration())).ChallengeId;
        var wrong = LastCode(env, "+919876543210") == "000000" ? "111111" : "000000";
        var outcomes = await AtOnceAsync(env, 20, auth => auth.VerifyRegistrationAsync(env.Station, challengeId, wrong));
        Assert.Equal(CustomerAuthService.OtpMaxAttempts, outcomes.Count(o => o == "incorrect_code"));
        Assert.All(outcomes, o => Assert.Contains(o, new[] { "incorrect_code", "too_many_attempts" }));
    });

    [BranchFoundationFact]
    public Task TheFifthCode_IfCorrect_IsStillAccepted() => InSchemaAsync(async env =>
    {
        await using var db = new GamingCafeDbContext(env.Options);
        var auth = Auth(db, env);
        var challenge = await auth.StartRegistrationAsync(env.Station, Registration());
        var right = LastCode(env, "+919876543210");
        var wrong = right == "000000" ? "111111" : "000000";
        for (var i = 1; i < CustomerAuthService.OtpMaxAttempts; i++)
            await Assert.ThrowsAsync<CustomerAuthException>(() => auth.VerifyRegistrationAsync(env.Station, challenge.ChallengeId, wrong));
        Assert.NotNull((await auth.VerifyRegistrationAsync(env.Station, challenge.ChallengeId, right)).SessionToken);
    });

    [BranchFoundationFact]
    public Task ParallelResends_SendOneMessage() => InSchemaAsync(async env =>
    {
        Guid challengeId;
        await using (var db = new GamingCafeDbContext(env.Options))
        {
            challengeId = (await Auth(db, env).StartRegistrationAsync(env.Station, Registration())).ChallengeId;
            await db.Database.ExecuteSqlInterpolatedAsync($"UPDATE customer_otp_challenges SET last_sent_at_utc = now() - interval '1 minute' WHERE id = {challengeId}");
        }
        var before = env.Sms.Sent.Count;
        var outcomes = await AtOnceAsync(env, 8, auth => auth.ResendAsync(env.Station, challengeId));
        Assert.Single(outcomes, o => o == "ok");
        Assert.Equal(before + 1, env.Sms.Sent.Count);
    });

    [BranchFoundationFact]
    public Task ParallelCodeRequests_StayWithinTheHourlyLimitForOneNumber() => InSchemaAsync(async env =>
    {
        await RegisterAsync(env); // one challenge already counted
        await AtOnceAsync(env, 12, auth => auth.StartRecoveryAsync(env.Station, "arjun_k"));
        await using var db = new GamingCafeDbContext(env.Options);
        Assert.Equal(CustomerAuthService.MaxChallengesPerMobilePerHour, await db.CustomerOtpChallenges.CountAsync());
    });

    [BranchFoundationFact]
    public Task UnknownAccounts_DoNotShareOneHourlyLimit() => InSchemaAsync(async env =>
    {
        await using var db = new GamingCafeDbContext(env.Options);
        var auth = Auth(db, env);
        for (var i = 0; i < CustomerAuthService.MaxChallengesPerMobilePerHour; i++)
            await auth.StartRecoveryAsync(env.Station, "no_such_user_" + (char)('a' + i));
        // A shared limit would refuse this one, while a real account would still get a code: that tells them apart.
        await auth.StartRecoveryAsync(env.Station, "another_stranger");
    });

    [BranchFoundationFact]
    public Task ABadNewPassword_DoesNotUseUpTheRecoveryCode() => InSchemaAsync(async env =>
    {
        await RegisterAsync(env);
        await using var db = new GamingCafeDbContext(env.Options);
        var auth = Auth(db, env);
        var challenge = await auth.StartRecoveryAsync(env.Station, "arjun_k");
        var code = LastCode(env, "+919876543210");
        Assert.Equal("password_mismatch", (await Assert.ThrowsAsync<CustomerAuthException>(() =>
            auth.CompleteRecoveryAsync(env.Station, challenge.ChallengeId, code, "NewPass2026", "NewPass2062"))).Code);
        await auth.CompleteRecoveryAsync(env.Station, challenge.ChallengeId, code, "NewPass2026", "NewPass2026");
    });

    [BranchFoundationFact]
    public Task SpentAttemptsWithoutAPause_StartThePause_InsteadOfRefusingForever() => InSchemaAsync(async env =>
    {
        await RegisterAsync(env);
        await using var db = new GamingCafeDbContext(env.Options);
        // What a request that died between using the last attempt and starting the pause would leave behind.
        await db.Database.ExecuteSqlInterpolatedAsync($"UPDATE customer_accounts SET failed_login_count = {CustomerAuthService.MaxFailedLogins}");
        await Assert.ThrowsAsync<CustomerAuthException>(() => Auth(db, env).StartLoginAsync(env.Station, "arjun_k", "Arena2026!"));
        var account = await db.CustomerAccounts.AsNoTracking().SingleAsync();
        Assert.True(account.LockedUntilUtc > DateTime.UtcNow);
        Assert.Equal(0, account.FailedLoginCount);
    });

    [BranchFoundationFact]
    public Task Otp_TwoSimultaneousCorrectVerifications_ExactlyOneSucceeds() => InSchemaAsync(async env =>
    {
        await using (var db = new GamingCafeDbContext(env.Options))
        {
            await Auth(db, env).StartRegistrationAsync(env.Station, Registration());
        }
        Guid challengeId;
        await using (var db = new GamingCafeDbContext(env.Options)) challengeId = (await db.CustomerOtpChallenges.SingleAsync()).Id;
        var code = LastCode(env, "+919876543210");
        var attempts = Enumerable.Range(0, 4).Select(async _ =>
        {
            await using var db = new GamingCafeDbContext(env.Options);
            try { await Auth(db, env).VerifyRegistrationAsync(env.Station, challengeId, code); return true; }
            catch (CustomerAuthException) { return false; }
        });
        Assert.Equal(1, (await Task.WhenAll(attempts)).Count(ok => ok));
        await using var verify = new GamingCafeDbContext(env.Options);
        Assert.Equal(1, await verify.CustomerAccounts.CountAsync());
    });

    [BranchFoundationFact]
    public Task Login_IsGenericOnFailure_LocksAfterRepeatedFailures_AndBindsTheSessionToTheStation() => InSchemaAsync(async env =>
    {
        var registered = await RegisterAsync(env);
        await using var db = new GamingCafeDbContext(env.Options);
        var auth = Auth(db, env);
        var unknown = await Assert.ThrowsAsync<CustomerAuthException>(() => auth.StartLoginAsync(env.Station, "nobody_here", "Arena2026!"));
        var wrong = await Assert.ThrowsAsync<CustomerAuthException>(() => auth.StartLoginAsync(env.Station, "arjun_k", "Wrong2026!"));
        Assert.Equal(unknown.Message, wrong.Message); // no account enumeration
        Assert.Equal(401, wrong.Status);

        var login = await auth.StartLoginAsync(env.Station, "9876543210", "Arena2026!"); // mobile works as identifier
        var session = await auth.VerifyLoginAsync(env.Station, login.ChallengeId, LastCode(env, "+919876543210"));
        Assert.Null(await auth.GetSessionCustomerAsync(env.Station, registered.SessionToken)); // the newer sign-in replaced the older one
        Assert.NotNull(await auth.GetSessionCustomerAsync(env.Station, session.SessionToken));
        Assert.Null(await auth.GetSessionCustomerAsync(env.OtherStation, session.SessionToken)); // bound to its station
        Assert.True(await auth.LogoutAsync(env.Station, session.SessionToken));
        Assert.Null(await auth.GetSessionCustomerAsync(env.Station, session.SessionToken));

        for (var i = 0; i < CustomerAuthService.MaxFailedLogins; i++)
            await Assert.ThrowsAsync<CustomerAuthException>(() => auth.StartLoginAsync(env.Station, "arjun_k", "Wrong2026!"));
        var locked = await Assert.ThrowsAsync<CustomerAuthException>(() => auth.StartLoginAsync(env.Station, "arjun_k", "Arena2026!"));
        Assert.Equal(unknown.Message, locked.Message); // locked out, even with the right password, without revealing it
    });

    [BranchFoundationFact]
    public Task Recovery_DoesNotRevealAccounts_ResetsThePassword_AndSignsOutEverywhere() => InSchemaAsync(async env =>
    {
        var registered = await RegisterAsync(env);
        await using var db = new GamingCafeDbContext(env.Options);
        var auth = Auth(db, env);
        var sentBefore = env.Sms.Sent.Count;
        var decoy = await auth.StartRecoveryAsync(env.Station, "no_such_user");
        Assert.Equal(sentBefore, env.Sms.Sent.Count);                 // nothing was sent
        Assert.Equal("your registered mobile number", decoy.MaskedMobile);
        Assert.Equal("incorrect_code", (await Assert.ThrowsAsync<CustomerAuthException>(() =>
            auth.CompleteRecoveryAsync(env.Station, decoy.ChallengeId, "123456", "NewPass2026", "NewPass2026"))).Code);

        var real = await auth.StartRecoveryAsync(env.Station, "arjun_k");
        Assert.Equal(decoy.MaskedMobile, real.MaskedMobile);         // same answer shape for real and unknown accounts
        await auth.CompleteRecoveryAsync(env.Station, real.ChallengeId, LastCode(env, "+919876543210"), "NewPass2026", "NewPass2026");
        Assert.Null(await auth.GetSessionCustomerAsync(env.Station, registered.SessionToken));
        await Assert.ThrowsAsync<CustomerAuthException>(() => auth.StartLoginAsync(env.Station, "arjun_k", "Arena2026!"));
        await auth.StartLoginAsync(env.Station, "arjun_k", "NewPass2026");
    });

    [BranchFoundationFact]
    public Task Resend_HasACooldown_AndOtpRequestsAreRateLimitedPerMobile() => InSchemaAsync(async env =>
    {
        await using var db = new GamingCafeDbContext(env.Options);
        var auth = Auth(db, env);
        var c = await auth.StartRegistrationAsync(env.Station, Registration());
        Assert.Equal("resend_cooldown", (await Assert.ThrowsAsync<CustomerAuthException>(() => auth.ResendAsync(env.Station, c.ChallengeId))).Code);
        await db.Database.ExecuteSqlInterpolatedAsync($"UPDATE customer_otp_challenges SET last_sent_at_utc = now() - interval '1 minute' WHERE id = {c.ChallengeId}");
        db.ChangeTracker.Clear();
        var before = LastCode(env, "+919876543210");
        await auth.ResendAsync(env.Station, c.ChallengeId);
        Assert.Equal("incorrect_code", (await Assert.ThrowsAsync<CustomerAuthException>(() => auth.VerifyRegistrationAsync(env.Station, c.ChallengeId,
            before == LastCode(env, "+919876543210") ? (before == "000000" ? "111111" : "000000") : before))).Code); // the old code no longer works

        for (var i = 1; i < CustomerAuthService.MaxChallengesPerMobilePerHour; i++)
            await auth.StartRegistrationAsync(env.Station, Registration($"user_{i}", "9876543210"));
        Assert.Equal("rate_limited", (await Assert.ThrowsAsync<CustomerAuthException>(() => auth.StartRegistrationAsync(env.Station, Registration("user_x", "9876543210")))).Code);
    });

    [BranchFoundationFact]
    public Task EnrollmentCodes_AreSingleUse_Expire_CanBeRevoked_AndAreThrottled() => InSchemaAsync(async env =>
    {
        await using var db = new GamingCafeDbContext(env.Options);
        var service = new DeviceEnrollmentService(db, env.Hasher);
        var issued = await service.CreateAsync(env.Admin, "VIP-07", 60, 1);
        Assert.Matches("^[0-9A-HJKMNP-TV-Z]{4}-[0-9A-HJKMNP-TV-Z]{4}-[0-9A-HJKMNP-TV-Z]{4}$", issued.Code);
        Assert.DoesNotContain(issued.Code.Replace("-", ""), (await db.DeviceEnrollmentCodes.AsNoTracking().SingleAsync()).CodeHash);

        var used = await service.RedeemAsync(issued.Code.ToLowerInvariant().Replace("-", " "), env.Station);
        Assert.NotNull(used);
        Assert.Equal("VIP-07", used!.StationName);
        Assert.Null(await service.RedeemAsync(issued.Code, env.OtherStation)); // single use
        Assert.Equal("USED", (await service.ListAsync()).Single().Status);

        var expired = await service.CreateAsync(env.Admin, null, 5, 1);
        await db.Database.ExecuteSqlInterpolatedAsync($"UPDATE device_enrollment_codes SET expires_at_utc = now() - interval '1 second' WHERE id = {expired.Id}");
        db.ChangeTracker.Clear();
        Assert.Null(await service.RedeemAsync(expired.Code, env.OtherStation));
        var revoked = await service.CreateAsync(env.Admin, null, 60, 1);
        await service.RevokeAsync(revoked.Id, env.Admin);
        Assert.Null(await service.RedeemAsync(revoked.Code, env.OtherStation));

        var good = await service.CreateAsync(env.Admin, null, 60, 1);
        for (var i = 0; i < DeviceEnrollmentService.MaxFailuresPer15Minutes; i++) await service.RedeemAsync("AAAA-BBBB-CCCC", env.OtherStation);
        Assert.Null(await service.RedeemAsync(good.Code, env.OtherStation)); // throttled after repeated wrong codes
        Assert.NotNull(await new DeviceEnrollmentService(db, env.Hasher).RedeemAsync(good.Code, env.Station)); // another PC is unaffected
    });

    [BranchFoundationFact]
    public Task EnrollmentCode_UsedConcurrentlyByTwoPCs_IsAcceptedOnce() => InSchemaAsync(async env =>
    {
        EnrollmentCodeIssued issued;
        await using (var db = new GamingCafeDbContext(env.Options)) issued = await new DeviceEnrollmentService(db, env.Hasher).CreateAsync(env.Admin, null, 60, 1);
        var results = await Task.WhenAll(new[] { env.Station, env.OtherStation }.Select(async device =>
        {
            await using var db = new GamingCafeDbContext(env.Options);
            return await new DeviceEnrollmentService(db, env.Hasher).RedeemAsync(issued.Code, device) != null;
        }));
        Assert.Equal(1, results.Count(r => r));
    });
}
