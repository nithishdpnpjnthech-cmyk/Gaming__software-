using System;
using System.Linq;
using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Threading.Tasks;
using FluentAssertions;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.Extensions.DependencyInjection;
using GamingCafe.Api.Authentication;
using GamingCafe.Api.Models;
using Xunit;

namespace GamingCafe.IntegrationTests;

/// <summary>DEV-MAN-08: with no Jwt:SecretKey (in-memory development mode) issued tokens must validate.</summary>
public class InMemoryDevModeAuthTests : IClassFixture<WebApplicationFactory<Program>>
{
    private readonly WebApplicationFactory<Program> _factory;

    public InMemoryDevModeAuthTests(WebApplicationFactory<Program> factory) =>
        _factory = factory.WithWebHostBuilder(b => b
            .UseSetting("UseInMemoryDatabase", "true")
            .UseSetting("Jwt:SecretKey", " "));

    [Fact]
    public async Task TokensIssuedWithTheDevelopmentFallbackKey_AreAccepted()
    {
        using var scope = _factory.Services.CreateScope();
        scope.ServiceProvider.GetRequiredService<Microsoft.Extensions.Configuration.IConfiguration>()["Jwt:SecretKey"]
            .Should().StartWith("GamingCafeTestOnly", "this test must exercise the development fallback key");
        var jwt = scope.ServiceProvider.GetRequiredService<IJwtTokenService>();
        var token = jwt.GenerateUserToken(new User { Id = Guid.NewGuid(), Username = "dev-admin" }, new[] { "ADMIN" }, Array.Empty<string>());
        var http = _factory.CreateClient();
        http.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", token);
        (await http.GetAsync("/api/devices")).StatusCode.Should().Be(HttpStatusCode.OK);
    }

    [Fact]
    public async Task SeededDevelopmentAdmin_CanSignIn_AndUseTheApi()
    {
        var http = _factory.CreateClient();
        var login = await http.PostAsJsonAsync("/api/auth/login", new { username = "admin", password = "Admin@12345" });
        login.StatusCode.Should().Be(HttpStatusCode.OK);
        var token = (await login.Content.ReadFromJsonAsync<System.Text.Json.JsonElement>()).GetProperty("token").GetString();
        http.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", token);
        (await http.GetAsync("/api/auth/me")).StatusCode.Should().Be(HttpStatusCode.OK);
        (await http.GetAsync("/api/devices")).StatusCode.Should().Be(HttpStatusCode.OK);
    }
}
