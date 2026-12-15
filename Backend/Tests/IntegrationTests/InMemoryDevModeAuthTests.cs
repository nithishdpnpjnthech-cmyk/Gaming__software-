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
using GamingCafe.Api.Data;
using GamingCafe.Api.Interfaces;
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
        var db = scope.ServiceProvider.GetRequiredService<GamingCafeDbContext>();
        var fixtureUser = await IntegrationTestUser.CreateAsync(db);
        var users = scope.ServiceProvider.GetRequiredService<IUserRepository>();
        var user = await users.GetByIdAsync(fixtureUser.Id);
        user.Should().NotBeNull();
        user!.IsActive.Should().BeTrue();
        var roles = user.UserRoles.Select(assignment => assignment.Role!.Code).ToArray();
        roles.Should().Contain("ADMIN");
        var permissions = await users.GetUserPermissionsAsync(user.Id);
        permissions.Should().Contain("devices:read");

        var jwt = scope.ServiceProvider.GetRequiredService<IJwtTokenService>();
        var token = jwt.GenerateUserToken(user, roles, permissions);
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
