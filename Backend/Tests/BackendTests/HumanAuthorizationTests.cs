using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using System.Security.Claims;
using System.Threading;
using System.Threading.Tasks;
using FluentAssertions;
using GamingCafe.Api.Authentication;
using GamingCafe.Api.Data;
using GamingCafe.Api.Hubs;
using GamingCafe.Api.Models;
using Microsoft.AspNetCore.Http.Features;
using Microsoft.AspNetCore.SignalR;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using Moq;
using Xunit;

namespace GamingCafe.Api.Tests;

public sealed class HumanAuthorizationTests
{
    private static IConfiguration CreateJwtConfig() => new ConfigurationBuilder()
        .AddInMemoryCollection(new Dictionary<string, string?>
        {
            ["Jwt:SecretKey"] = "GamingCafePhase4BTestKeyWithAtLeast32BytesLength!",
            ["Jwt:Issuer"] = "GamingCafeServer",
            ["Jwt:Audience"] = "GamingCafeClients",
            ["Jwt:UserTokenExpiryMinutes"] = "60",
            ["Jwt:DeviceTokenExpiryMinutes"] = "15"
        })
        .Build();

    private static GamingCafeDbContext CreateInMemoryDb(string name)
        => new(new DbContextOptionsBuilder<GamingCafeDbContext>().UseInMemoryDatabase(name).Options);

    [Fact]
    public void GenerateUserToken_EmitsHumanSecurityRevisionClaim()
    {
        var jwt = new JwtTokenService(CreateJwtConfig());
        var user = new User { Username = "k04-unit-user", IsActive = true, SecurityRevision = 7 };

        var token = jwt.GenerateUserToken(user, ["STAFF"], ["sessions:read"]);
        var principal = jwt.ValidateToken(token);

        principal.Should().NotBeNull();
        var authed = principal!;
        authed.FindFirstValue("token_type").Should().Be("user");
        authed.FindFirstValue(HumanAuthorization.SecurityRevisionClaimType).Should().Be("7");
    }

    [Fact]
    public void TryReadClaimIdentity_RejectsMissingMalformedAndDeviceTokens()
    {
        var jwt = new JwtTokenService(CreateJwtConfig());
        var user = new User { Username = "k04-unit-claims", IsActive = true, SecurityRevision = 42 };
        var validPrincipal = jwt.ValidateToken(jwt.GenerateUserToken(user, ["ADMIN"], []))!;

        HumanAuthorization.TryReadClaimIdentity(validPrincipal, out var parsedId, out var parsedRev).Should().BeTrue();
        parsedId.Should().Be(user.Id);
        parsedRev.Should().Be(42L);

        var devicePrincipal = jwt.ValidateToken(
            jwt.GenerateDeviceToken(new Device { DeviceCode = "DEV-01" }, "AABBCCDD"))!;
        HumanAuthorization.IsHumanPrincipal(devicePrincipal).Should().BeFalse();
        HumanAuthorization.TryReadClaimIdentity(devicePrincipal, out _, out _).Should().BeFalse();

        HumanAuthorization.TryReadClaimIdentity(null, out _, out _).Should().BeFalse();

        foreach (var badRevision in new[] { "", "0", "-1", "abc" })
        {
            var p = new ClaimsPrincipal(new ClaimsIdentity(
                new[]
                {
                    new Claim("sub", user.Id.ToString()),
                    new Claim("token_type", "user"),
                    new Claim(HumanAuthorization.SecurityRevisionClaimType, badRevision)
                },
                "Bearer"));
            HumanAuthorization.TryReadClaimIdentity(p, out _, out _).Should().BeFalse();
        }

        var missingRev = new ClaimsPrincipal(new ClaimsIdentity(
            new[]
            {
                new Claim("sub", user.Id.ToString()),
                new Claim("token_type", "user")
            },
            "Bearer"));
        HumanAuthorization.TryReadClaimIdentity(missingRev, out _, out _).Should().BeFalse();

        var wrongTokenType = new ClaimsPrincipal(new ClaimsIdentity(
            new[]
            {
                new Claim("sub", user.Id.ToString()),
                new Claim("token_type", "service"),
                new Claim(HumanAuthorization.SecurityRevisionClaimType, "1")
            },
            "Bearer"));
        HumanAuthorization.TryReadClaimIdentity(wrongTokenType, out _, out _).Should().BeFalse();
    }

    [Fact]
    public async Task AuthorizePrincipalAsync_EnforcesActiveRevisionAndProjectsDbRolesAndPermissions()
    {
        var dbName = $"k04-authz-{Guid.NewGuid():N}";
        await using var db = CreateInMemoryDb(dbName);
        var role = new Role { Code = "STAFF", Name = "Staff" };
        var perm = new Permission { Code = "sessions:read", Module = "sessions", Action = "read" };
        var user = new User { Username = "k04-staff", IsActive = true, SecurityRevision = 3 };
        db.Roles.Add(role);
        db.Permissions.Add(perm);
        db.RolePermissions.Add(new RolePermission { RoleId = role.Id, PermissionId = perm.Id });
        db.Users.Add(user);
        db.UserRoles.Add(new UserRole { UserId = user.Id, RoleId = role.Id });
        await db.SaveChangesAsync();

        var jwt = new JwtTokenService(CreateJwtConfig());
        var staleClaimToken = jwt.GenerateUserToken(user, ["ADMIN"], ["billing:refund"]);
        var principal = jwt.ValidateToken(staleClaimToken)!;

        var ok = await HumanAuthorization.AuthorizePrincipalAsync(db, principal);
        ok.Succeeded.Should().BeTrue();
        ok.Authority!.Roles.Should().Equal(["STAFF"]);
        ok.Authority.Permissions.Should().Equal(["sessions:read"]);

        HumanAuthorization.ApplyAuthoritativeClaims(principal, ok.Authority);
        principal.IsInRole("STAFF").Should().BeTrue();
        principal.IsInRole("ADMIN").Should().BeFalse();
        principal.FindAll("permission").Select(c => c.Value).Should().Equal(["sessions:read"]);

        // Simulate deactivation + reactivation advancing security revision; old rev-3 token remains permanently invalid.
        user.IsActive = false;
        user.SecurityRevision = 4;
        await db.SaveChangesAsync();
        (await HumanAuthorization.AuthorizePrincipalAsync(db, principal)).Succeeded.Should().BeFalse();

        user.IsActive = true;
        user.SecurityRevision = 5;
        await db.SaveChangesAsync();
        (await HumanAuthorization.AuthorizePrincipalAsync(db, principal)).Succeeded.Should().BeFalse();
    }

    [Fact]
    public async Task AuthorizeAndDashboardLookup_FailClosedWhenDatabaseUnavailable()
    {
        var broken = CreateInMemoryDb($"k04-broken-{Guid.NewGuid():N}");
        await broken.DisposeAsync();

        var jwt = new JwtTokenService(CreateJwtConfig());
        var user = new User { Username = "k04-failclosed", IsActive = true, SecurityRevision = 1 };
        var principal = jwt.ValidateToken(jwt.GenerateUserToken(user, ["ADMIN"], []))!;

        var auth = await HumanAuthorization.AuthorizePrincipalAsync(broken, principal);
        auth.Succeeded.Should().BeFalse();

        var invalid = await HumanAuthorization.FindInvalidDashboardConnectionsAsync(
            broken,
            [
                new TrackedHumanConnectionIdentity("conn-1", user.Id, 1),
                new TrackedHumanConnectionIdentity("conn-2", Guid.NewGuid(), 2)
            ]);
        invalid.Should().Equal(["conn-1", "conn-2"]);
    }

    [Fact]
    public async Task AccessFilterAndIdleRevalidation_FailClosedAndStopCleanlyOnCancellation()
    {
        var dbName = $"k04-filter-{Guid.NewGuid():N}";
        var services = new ServiceCollection();
        services.AddDbContext<GamingCafeDbContext>(o => o.UseInMemoryDatabase(dbName));
        services.AddSingleton<IServiceScopeFactory>(sp => sp.GetRequiredService<IServiceScopeFactory>());
        using var provider = services.BuildServiceProvider();

        await using (var seedScope = provider.CreateAsyncScope())
        {
            var db = seedScope.ServiceProvider.GetRequiredService<GamingCafeDbContext>();
            var adminRole = new Role { Code = "ADMIN", Name = "Admin" };
            var user = new User { Username = "k04-hub-user", IsActive = true, SecurityRevision = 1 };
            db.Roles.Add(adminRole);
            db.Users.Add(user);
            db.UserRoles.Add(new UserRole { UserId = user.Id, RoleId = adminRole.Id });
            await db.SaveChangesAsync();

            var jwt = new JwtTokenService(CreateJwtConfig());
            var humanPrincipal = jwt.ValidateToken(jwt.GenerateUserToken(user, ["ADMIN"], []))!;
            var aborted = false;

            var hubCaller = new Mock<HubCallerContext>();
            hubCaller.SetupGet(c => c.ConnectionId).Returns("human-conn-1");
            hubCaller.SetupGet(c => c.User).Returns(humanPrincipal);
            hubCaller.SetupGet(c => c.ConnectionAborted).Returns(CancellationToken.None);
            hubCaller.Setup(c => c.Abort()).Callback(() => aborted = true);

            var filter = new HumanAccessHubFilter();
            var invocationContext = new HubInvocationContext(
                hubCaller.Object,
                seedScope.ServiceProvider,
                new Mock<Hub>().Object,
                typeof(object).GetMethod(nameof(ToString))!,
                Array.Empty<object?>());

            var nextCalled = false;
            await filter.InvokeMethodAsync(invocationContext, _ =>
            {
                nextCalled = true;
                return ValueTask.FromResult<object?>("ok");
            });
            nextCalled.Should().BeTrue();
            aborted.Should().BeFalse();

            // Deactivate user and advance revision -> invocation throws HubException and aborts connection.
            user.IsActive = false;
            user.SecurityRevision = 2;
            await db.SaveChangesAsync();

            Func<Task> invokeAfterDeactivation = () => filter.InvokeMethodAsync(
                invocationContext,
                _ => ValueTask.FromResult<object?>("should-not-run")).AsTask();
            await invokeAfterDeactivation.Should().ThrowAsync<HubException>();
            aborted.Should().BeTrue();
        }

        var lifetimeManager = new HumanDashboardLifetimeManager(
            NullLogger<DefaultHubLifetimeManager<AgentHub>>.Instance,
            provider.GetRequiredService<IServiceScopeFactory>(),
            NullLogger<HumanDashboardLifetimeManager>.Instance);
        using var revalidation = new HumanConnectionRevalidationService(
            lifetimeManager,
            NullLogger<HumanConnectionRevalidationService>.Instance,
            TimeSpan.FromMilliseconds(20));

        await revalidation.StartAsync(CancellationToken.None);
        await Task.Delay(60);
        await revalidation.StopAsync(CancellationToken.None);
    }
}
