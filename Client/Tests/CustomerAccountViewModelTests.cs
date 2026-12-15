using System;
using System.Collections.Generic;
using System.Text.Json;
using System.Threading.Tasks;
using FluentAssertions;
using GamingCafe.LockScreen.Services;
using GamingCafe.LockScreen.ViewModels;
using GamingCafe.Shared.DTOs;
using Xunit;

namespace GamingCafe.Agent.Tests;

public sealed class CustomerAccountViewModelTests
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

    private static readonly string Challenge = "{\"challengeId\":\"7b6f2a3e-1c1d-4a7e-9a3b-0d2f3c4b5a69\",\"maskedMobile\":\"+91*******210\",\"expiresAtUtc\":\"2026-12-13T20:05:00Z\",\"resendAvailableAtUtc\":\"2026-12-13T20:00:30Z\"}";

    [Fact]
    public async Task Sign_in_goes_through_otp_to_signed_in_and_never_keeps_the_password()
    {
        var portal = new FakePortal { Reply = op => op == "login" ? new(200, Challenge) : new(200, "{\"customer\":{\"name\":\"Arjun Kumar\"}}") };
        var vm = new CustomerAccountViewModel(portal) { Identifier = "arjun_k" };
        await vm.SignInAsync("Arena2026!");
        vm.Step.Should().Be(CustomerAccountStep.Otp);
        vm.MaskedMobile.Should().Be("+91*******210");
        vm.Code = "123456";
        await vm.VerifyAsync();
        vm.Step.Should().Be(CustomerAccountStep.SignedIn);
        vm.CustomerName.Should().Be("Arjun Kumar");
        vm.StepTitle.Should().Contain("Arjun Kumar");
        portal.Calls[1].Operation.Should().Be("login_verify");
        portal.Calls[1].Body.Should().Contain("7b6f2a3e-1c1d-4a7e-9a3b-0d2f3c4b5a69").And.Contain("123456");
        typeof(CustomerAccountViewModel).GetProperties().Should().NotContain(p => p.Name.Contains("Password"), "passwords are never stored in the view model");
    }

    [Fact]
    public async Task Server_errors_are_shown_and_the_step_does_not_advance()
    {
        var portal = new FakePortal { Reply = _ => new(401, "{\"code\":\"invalid_credentials\",\"message\":\"Invalid username/mobile or password.\"}") };
        var vm = new CustomerAccountViewModel(portal) { Identifier = "x" };
        await vm.SignInAsync("wrong");
        vm.Step.Should().Be(CustomerAccountStep.SignIn);
        vm.Error.Should().StartWith("Invalid username/mobile or password");
    }

    [Fact]
    public async Task Registration_requires_terms_and_matching_passwords_before_anything_is_sent()
    {
        var portal = new FakePortal { Reply = _ => new(200, Challenge) };
        var vm = new CustomerAccountViewModel(portal) { FullName = "Arjun", Mobile = "9876543210", Username = "arjun_k" };
        vm.ShowRegister();
        await vm.RegisterAsync("Arena2026!", "Arena2026!");
        vm.Error.Should().Contain("terms");
        vm.AcceptTerms = true;
        await vm.RegisterAsync("Arena2026!", "Other2026!");
        vm.Error.Should().Contain("do not match");
        portal.Calls.Should().BeEmpty();
        await vm.RegisterAsync("Arena2026!", "Arena2026!");
        vm.Step.Should().Be(CustomerAccountStep.Otp);
        portal.Calls[0].Operation.Should().Be("register");
        vm.Code = "654321";
        await vm.VerifyAsync();
        portal.Calls[1].Operation.Should().Be("register_verify");
    }

    [Fact]
    public async Task Recovery_never_reveals_whether_the_account_exists_and_returns_to_sign_in()
    {
        var portal = new FakePortal { Reply = op => op == "recovery" ? new(200, Challenge) : new(200, "{\"message\":\"Your password was changed. Sign in with the new password.\"}") };
        var vm = new CustomerAccountViewModel(portal) { Identifier = "whoever" };
        vm.ShowRecovery();
        await vm.StartRecoveryAsync();
        vm.Step.Should().Be(CustomerAccountStep.RecoveryComplete);
        vm.Info.Should().StartWith("If an account exists");
        vm.Code = "111111";
        await vm.CompleteRecoveryAsync("NewPass2026", "NewPass2026");
        vm.Step.Should().Be(CustomerAccountStep.SignIn);
    }

    [Fact]
    public async Task Resend_respects_the_cooldown_and_the_next_customer_starts_clean()
    {
        var portal = new FakePortal { Reply = op => op == "login" ? new(200, Challenge.Replace("2026-12-13T20:00:30Z", DateTime.UtcNow.AddMinutes(1).ToString("o"))) : new(200, "{\"customer\":{\"name\":\"A\"}}") };
        var vm = new CustomerAccountViewModel(portal) { Identifier = "arjun_k" };
        await vm.SignInAsync("Arena2026!");
        await vm.ResendAsync();
        vm.Error.Should().Contain("wait");
        portal.Calls.Should().HaveCount(1, "no resend request is sent during the cooldown");
        vm.Code = "123456";
        await vm.VerifyAsync();
        vm.ResetForNextCustomer();
        vm.Step.Should().Be(CustomerAccountStep.SignIn);
        vm.CustomerName.Should().BeEmpty();
        vm.Identifier.Should().BeEmpty();
    }

    private const string Offers = "{\"walletBalance\":250.0,\"walletProvisioned\":true,\"currency\":\"INR\",\"maxMinutesBeforeReservation\":null,\"restriction\":null,\"packages\":[" +
        "{\"packageId\":\"11111111-1111-1111-1111-111111111111\",\"name\":\"1 Hour Quick Play\",\"durationMinutes\":60,\"price\":60.0,\"currency\":\"INR\",\"available\":true,\"unavailableReason\":null}," +
        "{\"packageId\":\"22222222-2222-2222-2222-222222222222\",\"name\":\"5 Hours Night Out\",\"durationMinutes\":300,\"price\":320.0,\"currency\":\"INR\",\"available\":false,\"unavailableReason\":\"Your wallet balance is too low. Recharge at the counter.\"}]}";

    [Fact]
    public async Task After_sign_in_the_packages_and_wallet_are_shown_with_reasons_for_unavailable_ones()
    {
        var portal = new FakePortal { Reply = op => op switch { "login" => new(200, Challenge), "offers" => new(200, Offers), _ => new(200, "{\"customer\":{\"name\":\"A\"}}") } };
        var vm = new CustomerAccountViewModel(portal) { Identifier = "arjun_k" };
        await vm.SignInAsync("Arena2026!");
        vm.Code = "123456";
        await vm.VerifyAsync();
        vm.WalletText.Should().Be("Wallet balance: \u20B9250.00");
        vm.Packages.Should().HaveCount(2);
        vm.Packages[0].Should().Be(new PackageCard(Guid.Parse("11111111-1111-1111-1111-111111111111"), "1 Hour Quick Play", "1 h", "\u20B960.00", true, null));
        vm.Packages[1].Available.Should().BeFalse();
        vm.Packages[1].HasReason.Should().BeTrue();
    }

    [Fact]
    public async Task Starting_a_package_retries_with_the_same_request_key_and_a_refusal_reloads_the_offers()
    {
        var replies = new Queue<CustomerPortalReply>(new[]
        {
            new CustomerPortalReply(504, "{\"message\":\"The server did not answer in time. Please try again.\"}"),
            new CustomerPortalReply(200, "{\"sessionId\":\"x\"}"),
        });
        var portal = new FakePortal { Reply = op => op == "start_session" ? replies.Dequeue() : new(200, Offers) };
        var vm = new CustomerAccountViewModel(portal);
        var id = Guid.Parse("11111111-1111-1111-1111-111111111111");
        await vm.StartPackageAsync(id);
        vm.SessionStarted.Should().BeFalse();
        await vm.StartPackageAsync(id);
        vm.SessionStarted.Should().BeTrue();
        var keys = portal.Calls.FindAll(c => c.Operation == "start_session").ConvertAll(c => JsonDocument.Parse(c.Body).RootElement.GetProperty("idempotencyKey").GetString());
        keys.Should().HaveCount(2).And.OnlyContain(k => k == keys[0], "a retry must not be charged twice");

        var refusing = new FakePortal { Reply = op => op == "start_session" ? new(402, "{\"message\":\"The wallet payment did not go through, so the session was not started. Nothing was charged.\"}") : new(200, Offers) };
        var vm2 = new CustomerAccountViewModel(refusing);
        await vm2.StartPackageAsync(id);
        vm2.Error.Should().Contain("Nothing was charged");
        refusing.Calls.Should().Contain(c => c.Operation == "offers", "the offers are refreshed after a refusal");
    }

    [Fact]
    public async Task Ipc_requests_are_correlated_by_request_id_and_time_out_cleanly()
    {
        LockScreenIpcMessage? sent = null;
        var ipc = new CustomerPortalIpc(m => { sent = m; return Task.FromResult(true); });
        var call = ipc.SendAsync("me", null);
        sent!.MessageType.Should().Be("CUSTOMER_REQUEST");
        ipc.OnMessage(new LockScreenIpcMessage { MessageType = "CUSTOMER_RESULT", PayloadJson = JsonSerializer.Serialize(new { requestId = Guid.NewGuid(), status = 200, body = "{}" }) });
        call.IsCompleted.Should().BeFalse("a result for another request is ignored");
        ipc.OnMessage(new LockScreenIpcMessage { MessageType = "CUSTOMER_RESULT", PayloadJson = JsonSerializer.Serialize(new { requestId = sent.RequestId, status = 401, body = "{\"message\":\"Please sign in.\"}" }) });
        var reply = await call;
        reply.Status.Should().Be(401);
        reply.Message.Should().Be("Please sign in.");

        var offline = new CustomerPortalIpc(_ => Task.FromResult(false));
        (await offline.SendAsync("me", null)).Status.Should().Be(503);
    }

    private const string Activating = "{\"sessionId\":\"7b6f2a3e-1c1d-4a7e-9a3b-0d2f3c4b5a69\",\"activationStatus\":\"ACTIVATING\"}";

    [Fact]
    public async Task A_paid_start_waits_for_the_unlock_and_reports_success()
    {
        var polls = 0;
        var portal = new FakePortal { Reply = op => op switch
        {
            "start_session" => new(200, Activating),
            "activation_status" => ++polls < 3 ? new(200, "{\"status\":\"ACTIVATING\"}") : new(200, "{\"status\":\"ACTIVE\",\"message\":\"Your PC is unlocked. Have a great game!\"}"),
            _ => new(200, "{}"),
        } };
        var vm = new CustomerAccountViewModel(portal, _ => Task.CompletedTask);
        await vm.StartPackageAsync(Guid.NewGuid());
        vm.SessionStarted.Should().BeTrue();
        vm.Info.Should().Contain("unlocked");
        polls.Should().Be(3);
        portal.Calls.FindAll(c => c.Operation == "start_session").Should().ContainSingle("waiting never repeats the payment");
        portal.Calls.Find(c => c.Operation == "activation_status").Body.Should().Contain("7b6f2a3e-1c1d-4a7e-9a3b-0d2f3c4b5a69");
    }

    [Fact]
    public async Task A_failed_unlock_shows_the_refund_and_a_lost_answer_tells_the_customer_it_is_automatic()
    {
        var refunded = new FakePortal { Reply = op => op switch
        {
            "start_session" => new(200, Activating),
            "activation_status" => new(200, "{\"status\":\"REFUNDED\",\"message\":\"Your PC could not be unlocked, so the session was cancelled and 100.00 was refunded to your wallet.\"}"),
            _ => new(200, "{}"),
        } };
        var vm = new CustomerAccountViewModel(refunded, _ => Task.CompletedTask);
        await vm.StartPackageAsync(Guid.NewGuid());
        vm.SessionStarted.Should().BeFalse();
        vm.Error.Should().Contain("refunded");

        var silent = new FakePortal { Reply = op => op switch
        {
            "start_session" => new(200, Activating),
            "activation_status" => new(503, "{\"message\":\"offline\"}"),
            _ => new(200, "{}"),
        } };
        var vm2 = new CustomerAccountViewModel(silent, _ => Task.CompletedTask);
        await vm2.StartPackageAsync(Guid.NewGuid());
        vm2.SessionStarted.Should().BeFalse();
        vm2.Error.Should().Contain("refunded to your wallet automatically");
        silent.Calls.FindAll(c => c.Operation == "start_session").Should().ContainSingle();
    }
}
