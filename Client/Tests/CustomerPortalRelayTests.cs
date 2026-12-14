using System;
using System.Collections.Generic;
using System.Net.Http;
using System.Threading;
using System.Threading.Tasks;
using FluentAssertions;
using GamingCafe.ClientAgent.Communication;
using GamingCafe.ClientAgent.LockScreen;
using GamingCafe.Shared.DTOs;
using Xunit;

namespace GamingCafe.Agent.Tests;

public sealed class CustomerPortalRelayTests
{
    private sealed class FakeApi : IApiClient
    {
        public readonly List<(HttpMethod Method, string Path, string? Body, string Token, string? Session)> Calls = new();
        public Func<string, (int, string)> Reply = _ => (200, "{}");
        public Task<ServerHealthResponseDto?> TestConnectionAsync(string baseUrl, CancellationToken ct = default) => Task.FromResult<ServerHealthResponseDto?>(null);
        public Task<DeviceRegistrationResponseDto?> RegisterDeviceAsync(DeviceRegistrationRequestDto req, CancellationToken ct = default) => Task.FromResult<DeviceRegistrationResponseDto?>(null);
        public Task<DeviceApprovalStatusDto?> PollApprovalStatusAsync(Guid deviceId, string deviceCode, CancellationToken ct = default) => Task.FromResult<DeviceApprovalStatusDto?>(null);
        public Task<DeviceAuthChallengeResponseDto?> RequestChallengeAsync(Guid deviceId, string deviceCode, string thumbprint, CancellationToken ct = default) => Task.FromResult<DeviceAuthChallengeResponseDto?>(null);
        public Task<bool> AcknowledgeCommandAsync(CommandAckDto ack, string token, CancellationToken ct = default) => Task.FromResult(true);
        public Task<List<ApprovedGameLaunchDto>?> GetApprovedGamesAsync(string token, CancellationToken ct = default) => Task.FromResult<List<ApprovedGameLaunchDto>?>(null);
        public Task<DeviceAuthResponseDto?> AuthenticateDeviceAsync(DeviceAuthRequestDto req, CancellationToken ct = default) => Task.FromResult<DeviceAuthResponseDto?>(null);
        public Task<(int Status, string Body)> CustomerPortalAsync(HttpMethod method, string path, string? jsonBody, string deviceToken, string? customerSession, CancellationToken ct = default)
        {
            Calls.Add((method, path, jsonBody, deviceToken, customerSession));
            return Task.FromResult(Reply(path));
        }
    }

    [Fact]
    public async Task Only_allowlisted_operations_are_relayed()
    {
        var api = new FakeApi();
        var relay = new CustomerPortalRelay(api, () => "device-jwt");
        (await relay.HandleAsync("../admin/users", "{}")).Status.Should().Be(400);
        (await relay.HandleAsync(null, "{}")).Status.Should().Be(400);
        (await relay.HandleAsync("login", "not json")).Status.Should().Be(400);
        (await relay.HandleAsync("login", new string('x', CustomerPortalRelay.MaxBodyChars + 1))).Status.Should().Be(413);
        api.Calls.Should().BeEmpty();
    }

    [Fact]
    public async Task Without_a_device_token_nothing_is_sent()
    {
        var api = new FakeApi();
        var relay = new CustomerPortalRelay(api, () => null);
        (await relay.HandleAsync("login", "{\"identifier\":\"a\",\"password\":\"b\"}")).Status.Should().Be(503);
        api.Calls.Should().BeEmpty();
    }

    [Fact]
    public async Task The_customer_session_token_is_kept_in_the_agent_and_never_returned_to_the_lock_screen()
    {
        var api = new FakeApi { Reply = path => path == "login/verify"
            ? (200, "{\"sessionToken\":\"secret-session\",\"expiresAtUtc\":\"2026-12-13T20:00:00Z\",\"customer\":{\"name\":\"Arjun\"}}")
            : (200, "{\"name\":\"Arjun\"}") };
        var relay = new CustomerPortalRelay(api, () => "device-jwt");
        (await relay.HandleAsync("me", null)).Status.Should().Be(401, "no session yet");
        (await relay.HandleAsync("offers", null)).Status.Should().Be(401, "packages need a signed-in customer");
        (await relay.HandleAsync("start_session", "{}")).Status.Should().Be(401, "starting a session needs a signed-in customer");
        (await relay.HandleAsync("extension_options", null)).Status.Should().Be(401, "extending needs a signed-in customer");
        (await relay.HandleAsync("extend_session", "{}")).Status.Should().Be(401, "extending needs a signed-in customer");
        foreach (var operation in new[] { "bill", "menu", "menu_image", "food_order", "food_orders" })
            (await relay.HandleAsync(operation, "{}")).Status.Should().Be(401, $"{operation} needs a signed-in customer");
        var verified = await relay.HandleAsync("login_verify", "{\"challengeId\":\"x\",\"code\":\"123456\"}");
        verified.BodyJson.Should().NotContain("secret-session").And.Contain("Arjun");
        relay.SignedIn.Should().BeTrue();

        await relay.HandleAsync("me", null);
        api.Calls[^1].Session.Should().Be("secret-session");
        api.Calls[^1].Method.Should().Be(HttpMethod.Get);
        api.Calls[^1].Token.Should().Be("device-jwt");

        await relay.HandleAsync("logout", "{}");
        relay.SignedIn.Should().BeFalse();
        (await relay.HandleAsync("me", null)).Status.Should().Be(401);
    }

    [Fact]
    public async Task Ending_the_gaming_session_signs_the_customer_out_on_the_server()
    {
        var api = new FakeApi { Reply = path => path == "register/verify" ? (200, "{\"sessionToken\":\"s1\"}") : (200, "{}") };
        var relay = new CustomerPortalRelay(api, () => "device-jwt");
        await relay.HandleAsync("register_verify", "{}");
        await relay.SignOutAsync();
        relay.SignedIn.Should().BeFalse();
        api.Calls[^1].Path.Should().Be("logout");
        api.Calls[^1].Session.Should().Be("s1");
    }

    [Fact]
    public void Customer_results_never_replace_the_replayed_session_state() =>
        LockScreenIpcServer.IsTransientNotification("CUSTOMER_RESULT").Should().BeTrue();

    [Fact]
    public async Task Activation_status_is_relayed_with_the_device_only_so_a_signed_out_customer_still_learns_of_a_refund()
    {
        var api = new FakeApi { Reply = _ => (200, "{\"status\":\"REFUNDED\"}") };
        var relay = new CustomerPortalRelay(api, () => "device-jwt");
        var reply = await relay.HandleAsync("activation_status", "{\"sessionId\":\"7b6f2a3e-1c1d-4a7e-9a3b-0d2f3c4b5a69\"}");
        reply.Status.Should().Be(200);
        api.Calls.Should().ContainSingle();
        api.Calls[0].Path.Should().Be("sessions/activation");
        api.Calls[0].Method.Should().Be(HttpMethod.Post);
        api.Calls[0].Session.Should().BeNull();
        api.Calls[0].Token.Should().Be("device-jwt");
    }
}
