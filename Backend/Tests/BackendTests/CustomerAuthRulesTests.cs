using FluentAssertions;
using GamingCafe.Api.Services;
using Xunit;

namespace GamingCafe.Api.Tests;

public sealed class CustomerAuthRulesTests
{
    [Theory]
    [InlineData("9876543210", "+919876543210")]
    [InlineData("98765 43210", "+919876543210")]
    [InlineData("09876543210", "+919876543210")]
    [InlineData("+91 98765-43210", "+919876543210")]
    [InlineData("0044 7700 900123", "+447700900123")]
    [InlineData("+1 415 555 0100", "+14155550100")]
    public void Mobile_numbers_are_normalized_to_e164(string input, string expected) =>
        CustomerAuthService.NormalizeMobile(input).Should().Be(expected);

    [Theory]
    [InlineData("")]
    [InlineData("12345")]
    [InlineData("abcdefghij")]
    [InlineData("+0123456789")]
    public void Invalid_mobile_numbers_are_rejected(string input) =>
        FluentActions.Invoking(() => CustomerAuthService.NormalizeMobile(input)).Should().Throw<CustomerAuthException>().Which.Code.Should().Be("invalid_mobile");

    [Fact]
    public void Masked_mobile_shows_only_country_prefix_and_last_three_digits() =>
        CustomerAuthService.MaskMobile("+919876543210").Should().Be("+91*******210");

    [Theory]
    [InlineData("short1", "short1", "weak_password")]
    [InlineData("onlyletters", "onlyletters", "weak_password")]
    [InlineData("12345678", "12345678", "weak_password")]
    [InlineData("arjun_k1", "arjun_k1", "weak_password")]   // equals the username
    [InlineData("Arena2026!", "Arena2026?", "password_mismatch")]
    public void Weak_or_mismatched_passwords_are_rejected(string password, string confirm, string code) =>
        FluentActions.Invoking(() => CustomerAuthService.ValidatePassword(password, confirm, "arjun_k1"))
            .Should().Throw<CustomerAuthException>().Which.Code.Should().Be(code);

    [Fact]
    public void A_good_password_is_accepted() =>
        FluentActions.Invoking(() => CustomerAuthService.ValidatePassword("Arena2026!", "Arena2026!", "arjun_k")).Should().NotThrow();

    [Fact]
    public void Session_tokens_are_stored_as_sha256_hex() =>
        CustomerAuthService.HashToken("abc").Should().HaveLength(64).And.NotContain("abc");

    [Fact]
    public void Enrollment_codes_are_12_crockford_characters_and_normalize_ambiguous_letters()
    {
        var code = DeviceEnrollmentService.NewCode();
        code.Should().MatchRegex("^[0-9A-HJKMNP-TV-Z]{4}-[0-9A-HJKMNP-TV-Z]{4}-[0-9A-HJKMNP-TV-Z]{4}$");
        DeviceEnrollmentService.NormalizeCode("abcd-efgh-jkmo").Should().Be("ABCDEFGHJKM0");
        DeviceEnrollmentService.NormalizeCode(" il1 ").Should().Be("111");
        Enumerable.Range(0, 200).Select(_ => DeviceEnrollmentService.NewCode()).Distinct().Should().HaveCount(200);
    }
}
