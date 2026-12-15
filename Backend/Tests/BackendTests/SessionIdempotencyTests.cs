using GamingCafe.Api.Controllers;
using GamingCafe.Shared.DTOs;
using Xunit;

namespace GamingCafe.Api.Tests;

public class SessionIdempotencyTests
{
    [Theory]
    [InlineData("", false)]
    [InlineData("  key", false)]
    [InlineData("key,other", false)]
    [InlineData("naïve", false)]
    [InlineData("Test-123._", true)]
    public void KeyFormatIsBoundedAscii(string key, bool expected) =>
        Assert.Equal(expected, SessionIdempotencyFilter.IsValidKey(key));

    [Fact]
    public void Exactly128CharactersArePermitted()
    {
        Assert.True(SessionIdempotencyFilter.IsValidKey(new string('a', 128)));
        Assert.False(SessionIdempotencyFilter.IsValidKey(new string('a', 129)));
    }

    [Fact]
    public void FingerprintNormalizesNumericScaleAndIdentifiesDevice()
    {
        var device = Guid.NewGuid();
        string Fingerprint(Guid id, decimal discount) => SessionIdempotencyFilter.Fingerprint("start",
            new Dictionary<string, object?> { ["request"] = new StartSessionRequestDto { DeviceId = id, DiscountAmount = discount } });

        Assert.Equal(Fingerprint(device, 1m), Fingerprint(device, 1.00m));
        Assert.NotEqual(Fingerprint(device, 1m), Fingerprint(Guid.NewGuid(), 1m));
        Assert.NotEqual(Fingerprint(device, 1m), Fingerprint(device, 2m));
    }

    [Theory]
    [InlineData("end", "ADMIN_ENDED")]
    [InlineData("cancel", "ADMIN_CANCELLED")]
    public void OmittedAndExplicitDefaultReasonsMatch(string operation, string reason)
    {
        var args = new Dictionary<string, object?> { ["id"] = Guid.NewGuid() };
        var omitted = SessionIdempotencyFilter.Fingerprint(operation, args);
        args["reason"] = reason;
        Assert.Equal(omitted, SessionIdempotencyFilter.Fingerprint(operation, args));
        args["reason"] = "Different";
        Assert.NotEqual(omitted, SessionIdempotencyFilter.Fingerprint(operation, args));
    }
}
