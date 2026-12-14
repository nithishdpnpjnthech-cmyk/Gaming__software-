using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json;
using System.Threading.Tasks;
using FluentAssertions;
using GamingCafe.LockScreen.ViewModels;
using Xunit;

namespace GamingCafe.Agent.Tests;

public sealed class CustomerExtensionViewModelTests
{
    private sealed class FakePortal : ICustomerPortal
    {
        public readonly List<(string Operation, string Body)> Calls = new();
        public Func<string, CustomerPortalReply> Reply = _ => new(200, "{}");
        public Task<CustomerPortalReply> SendAsync(string operation, object? body)
        {
            Calls.Add((operation, JsonSerializer.Serialize(body)));
            return Task.FromResult(Reply(operation));
        }
    }

    // Session ends 16:00, a booking at 16:30, 5 minutes preparation: latest end 16:25, at most 25 more minutes.
    private const string Restricted = """
        {"sessionId":"7b6f2a3e-1c1d-4a7e-9a3b-0d2f3c4b5a69","currentEndUtc":"2026-12-14T16:00:00Z","latestEndUtc":"2026-12-14T16:25:00Z",
         "maxAdditionalMinutes":25,"preparationBufferMinutes":5,"restriction":"x","walletBalance":180.00,"currency":"INR",
         "options":[{"minutes":15,"price":40.00,"available":true,"unavailableReason":null,"isLongestPossible":false},
                    {"minutes":25,"price":60.00,"available":true,"unavailableReason":null,"isLongestPossible":true},
                    {"minutes":30,"price":70.00,"available":false,"unavailableReason":"A reservation follows: at most 25 minutes can be added.","isLongestPossible":false}],
         "alternativeStations":["PC 7","PC 9"]}
        """;

    private static CustomerExtensionViewModel Create(FakePortal portal) => new(portal, utc => utc.ToString("HH:mm"));

    [Fact]
    public async Task The_popup_explains_the_reservation_limit_and_offers_only_what_fits()
    {
        var vm = Create(new FakePortal { Reply = _ => new(200, Restricted) });
        await vm.LoadAsync();
        vm.Restriction.Should().Contain("up to 25 minutes");
        vm.LimitDetail.Should().Contain("16:25").And.Contain("5 minutes");
        vm.Alternatives.Should().Contain("PC 7").And.Contain("PC 9");
        vm.WalletText.Should().Contain("\u20B9180.00");
        vm.Choices.Single(c => c.Minutes == 15).Available.Should().BeTrue();
        vm.Choices.Single(c => c.Minutes == 25).IsLongestPossible.Should().BeTrue();
        var thirty = vm.Choices.Single(c => c.Minutes == 30);
        thirty.Available.Should().BeFalse();
        thirty.UnavailableReason.Should().Contain("at most 25 minutes");
        vm.Restriction.Should().NotContain("Booker", "the popup never names who booked");
    }

    [Fact]
    public async Task Without_a_reservation_there_is_no_restriction_banner()
    {
        var json = """{"walletBalance":500,"currency":"INR","options":[{"minutes":30,"price":70,"available":true,"isLongestPossible":false}],"alternativeStations":[]}""";
        var vm = Create(new FakePortal { Reply = _ => new(200, json) });
        await vm.LoadAsync();
        vm.Restriction.Should().BeNull();
        vm.LimitDetail.Should().BeNull();
        vm.Alternatives.Should().BeNull();
        vm.Choices.Should().ContainSingle(c => c.Minutes == 30 && c.Available);
    }

    [Fact]
    public async Task Extending_reports_the_new_end_and_a_retry_after_a_payment_problem_reuses_the_key()
    {
        var attempt = 0;
        var portal = new FakePortal { Reply = op => op == "extend_session"
            ? (++attempt == 1 ? new(402, """{"message":"The extra time was added, but the wallet payment did not go through. Please pay at the counter."}""")
                              : new(200, """{"addedMinutes":15,"newEndUtc":"2026-12-14T16:15:00Z","charged":40,"walletBalance":140,"alreadyApplied":true}"""))
            : new(200, Restricted) };
        var vm = Create(portal);
        await vm.ExtendAsync(15);
        vm.Error.Should().Contain("pay at the counter");
        vm.Extended.Should().BeFalse();
        await vm.ExtendAsync(15);
        vm.Extended.Should().BeTrue();
        vm.Info.Should().Contain("16:15");
        var keys = portal.Calls.Where(c => c.Operation == "extend_session").Select(c => JsonDocument.Parse(c.Body).RootElement.GetProperty("idempotencyKey").GetString()).ToList();
        keys.Should().HaveCount(2).And.OnlyContain(k => k == keys[0], "the same choice is never extended twice");
    }

    [Fact]
    public async Task A_refusal_reloads_the_choices_and_a_new_attempt_uses_a_new_key()
    {
        var portal = new FakePortal { Reply = op => op == "extend_session"
            ? new(409, """{"code":"extension_unavailable","message":"A reservation follows: at most 25 minutes can be added. Nothing was charged."}""")
            : new(200, Restricted) };
        var vm = Create(portal);
        await vm.ExtendAsync(30);
        vm.Error.Should().Contain("Nothing was charged");
        portal.Calls.Should().Contain(c => c.Operation == "extension_options");
        await vm.ExtendAsync(30);
        var keys = portal.Calls.Where(c => c.Operation == "extend_session").Select(c => JsonDocument.Parse(c.Body).RootElement.GetProperty("idempotencyKey").GetString()).ToList();
        keys.Distinct().Should().HaveCount(2);
    }

    [Fact]
    public async Task A_customer_who_is_not_signed_in_is_pointed_to_the_counter()
    {
        var vm = Create(new FakePortal { Reply = _ => new(401, """{"code":"signed_out","message":"Please sign in."}""") });
        await vm.LoadAsync();
        vm.NeedsSignIn.Should().BeTrue();
        vm.Info.Should().Contain("counter");
        vm.Choices.Should().BeEmpty();
        vm.Error.Should().BeNull();
    }
}
