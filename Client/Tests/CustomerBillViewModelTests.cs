using System;
using System.Threading.Tasks;
using FluentAssertions;
using GamingCafe.LockScreen.ViewModels;
using Xunit;

namespace GamingCafe.Agent.Tests;

public sealed class CustomerBillViewModelTests
{
    private sealed class Portal(Func<string, CustomerPortalReply> reply) : ICustomerPortal
    {
        public string? LastOperation;
        public Task<CustomerPortalReply> SendAsync(string operation, object? body) { LastOperation = operation; return Task.FromResult(reply(operation)); }
    }

    [Fact]
    public async Task The_bill_lists_each_charge_with_totals_and_the_wallet()
    {
        var portal = new Portal(_ => new(200, """
            {"packageName":"2 Hours Gamer Pass","endsAtUtc":"2026-12-14T14:30:00Z","currency":"INR",
             "lines":[{"description":"2 Hours Gamer Pass (120 min)","amount":110.0,"status":"PAID"},{"description":"Extra time (30 min)","amount":35.0,"status":"DUE"}],
             "total":145.0,"paid":110.0,"due":35.0,"walletBalance":5.0}
            """));
        var vm = new CustomerBillViewModel(portal, utc => utc.ToString("HH:mm"));
        await vm.LoadAsync();
        portal.LastOperation.Should().Be("bill");
        vm.Available.Should().BeTrue();
        vm.Lines.Should().HaveCount(2);
        vm.Lines[1].IsDue.Should().BeTrue();
        vm.TotalText.Should().Be("\u20B9145.00");
        vm.PaidText.Should().Be("\u20B9110.00");
        vm.DueText.Should().Be("\u20B935.00");
        vm.HasDue.Should().BeTrue();
        vm.Message.Should().Contain("pay at the counter");
        vm.WalletText.Should().Be("\u20B95.00");
        vm.SessionText.Should().Contain("14:30");
    }

    [Fact]
    public async Task A_walk_in_session_without_sign_in_points_to_the_counter()
    {
        var vm = new CustomerBillViewModel(new Portal(_ => new(401, """{"code":"signed_out"}""")));
        await vm.LoadAsync();
        vm.Available.Should().BeFalse();
        vm.Lines.Should().BeEmpty();
        vm.Message.Should().Contain("ask the counter");
    }
}
