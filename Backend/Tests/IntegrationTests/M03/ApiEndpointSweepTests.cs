using System.Collections.Concurrent;
using System.Net;
using System.Text;
using System.Text.RegularExpressions;
using FluentAssertions;
using GamingCafe.Api.Authentication;
using GamingCafe.Api.Data;
using GamingCafe.Api.Models;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.AspNetCore.Routing;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Xunit;
using Xunit.Abstractions;

namespace GamingCafe.IntegrationTests.M03;

/// <summary>
/// Calls every HTTP endpoint the API maps, as an administrator and as a gaming PC, against the isolated M03 database.
/// Any answer is acceptable except an unhandled server error: a bad or unexpected request must be refused, not crash.
/// </summary>
// Its own database (class fixture, not the shared M03 collection): the sweep changes data.
public sealed class ApiEndpointSweepTests(M03Database fx, ITestOutputHelper output) : IClassFixture<M03Database>
{
    // What the Admin dashboard sends from its date pickers, search boxes and pagers.
    private const string TypicalQuery = "?from=2026-01-01&to=2026-12-31&fromUtc=2026-01-01&toUtc=2026-12-31&startDate=2026-01-01&endDate=2026-12-31" +
        "&date=2026-12-14&search=a&page=1&pageSize=10&offset=0&limit=10";
    private static readonly Regex RouteParameter = new(@"\{\*{0,2}(?<name>\w+)(?<constraint>:[^}?=]+)?(\?|=[^}]*)?\}", RegexOptions.Compiled);

    private sealed record Target(string Method, string Route);

    // The database stores UTC only. A date with no zone must be read as UTC, not crash; one with an offset is converted.
    [M03Fact]
    public async Task DatesWithoutAZoneOrWithAnOffset_AreAccepted_AsUtc()
    {
        await using var factory = new M03ApiFactory(fx);
        factory.AssertIsolatedDatabase();
        using var client = factory.CreateClient(new WebApplicationFactoryClientOptions { BaseAddress = new Uri("https://localhost"), AllowAutoRedirect = false });
        using (var scope = factory.Services.CreateScope())
        {
            var admin = scope.ServiceProvider.GetRequiredService<GamingCafeDbContext>().Users.AsNoTracking().Single(u => u.Id == M03Database.AdminUserId);
            client.DefaultRequestHeaders.Authorization = new("Bearer",
                scope.ServiceProvider.GetRequiredService<IJwtTokenService>().GenerateUserToken(admin, new[] { "SUPER_ADMIN" }, Array.Empty<string>()));
        }

        var code = $"DATE{Guid.NewGuid():N}"[..12].ToUpperInvariant();
        var body = $$"""{"name":"Date check","code":"{{code}}","discountType":"PERCENTAGE","discountValue":10,"validFromUtc":"2027-01-01T00:00:00","validToUtc":"2027-02-01T05:30:00+05:30"}""";
        using var created = await client.PostAsync("/api/offers", new StringContent(body, Encoding.UTF8, "application/json"));
        created.IsSuccessStatusCode.Should().BeTrue("status was {0}", created.StatusCode);
        await using (var db = fx.CreateContext())
        {
            var offer = await db.Offers.AsNoTracking().SingleAsync(o => o.Code == code);
            offer.ValidFromUtc.Should().Be(new DateTime(2027, 1, 1, 0, 0, 0, DateTimeKind.Utc));
            offer.ValidToUtc.Should().Be(new DateTime(2027, 2, 1, 0, 0, 0, DateTimeKind.Utc));
        }

        foreach (var url in new[] { "/api/expenses?fromUtc=2026-01-01&toUtc=2026-12-31", "/api/bookings?fromUtc=2026-01-01&toUtc=2026-12-31T23:59:59%2B05:30" })
        {
            using var listed = await client.GetAsync(url);
            listed.StatusCode.Should().Be(HttpStatusCode.OK, url);
        }
    }

    [M03Fact]
    public async Task NoEndpointAnswersWithAServerError()
    {
        await using var factory = new M03ApiFactory(fx);
        factory.AssertIsolatedDatabase();

        var deviceId = await fx.CreateApprovedDeviceAsync("SWEEP");
        var (sessionId, invoiceId, _) = await fx.StartSessionAsync(deviceId);
        var thumbprint = $"{Guid.NewGuid():N}{Guid.NewGuid():N}".ToUpperInvariant();
        var customerId = Guid.NewGuid();
        await using (var db = fx.CreateContext())
        {
            db.DeviceCredentials.Add(new DeviceCredential { DeviceId = deviceId, CertificateThumbprint = thumbprint, CredentialStatus = "ACTIVE" });
            db.Customers.Add(new Customer { Id = customerId, CustomerCode = $"CUST-{Guid.NewGuid():N}", Name = "Sweep Player", Phone = "+919000000099" });
            await db.SaveChangesAsync();
        }

        // Tokens are issued per request: some calls (sign out everywhere, revoke) invalidate the ones issued before them.
        string Token(string identity)
        {
            using var scope = factory.Services.CreateScope();
            var jwt = scope.ServiceProvider.GetRequiredService<IJwtTokenService>();
            var db = scope.ServiceProvider.GetRequiredService<GamingCafeDbContext>();
            return identity == "device"
                ? jwt.GenerateDeviceToken(db.Devices.AsNoTracking().Single(d => d.Id == deviceId), thumbprint)
                : jwt.GenerateUserToken(db.Users.AsNoTracking().Single(u => u.Id == M03Database.AdminUserId), new[] { "SUPER_ADMIN", "ADMIN", "STAFF" }, Array.Empty<string>());
        }

        var targets = factory.Services.GetRequiredService<EndpointDataSource>().Endpoints.OfType<RouteEndpoint>()
            .SelectMany(e => (e.Metadata.GetMetadata<HttpMethodMetadata>()?.HttpMethods ?? [])
                .Select(m => new Target(m, (e.RoutePattern.RawText ?? string.Empty).TrimStart('/'))))
            .Where(t => !t.Route.StartsWith("hubs/", StringComparison.OrdinalIgnoreCase))
            .Distinct().OrderBy(t => t.Method == "GET" ? 0 : t.Method == "DELETE" ? 2 : 1).ThenBy(t => t.Route).ToList();
        targets.Count.Should().BeGreaterThan(150, "the sweep must see the whole API");
        foreach (var target in targets) output.WriteLine($"ROUTE {target.Method} {target.Route}");

        string Path(Target target, bool realIds) => "/" + RouteParameter.Replace(target.Route, match =>
        {
            var name = match.Groups["name"].Value.ToLowerInvariant();
            var constraint = match.Groups["constraint"].Value;
            if (constraint.Contains("int") || constraint.Contains("long")) return "1";
            if (!constraint.Contains("guid") && name != "id" && !name.EndsWith("id")) return "x";
            if (!realIds) return Guid.NewGuid().ToString();
            var route = target.Route.ToLowerInvariant();
            var id = name switch
            {
                "deviceid" => deviceId,
                "sessionid" => sessionId,
                "customerid" => customerId,
                "invoiceid" => invoiceId,
                "userid" => M03Database.AdminUserId,
                _ when route.StartsWith("api/devices") => deviceId,
                _ when route.StartsWith("api/sessions") => sessionId,
                _ when route.StartsWith("api/billing/invoices") => invoiceId,
                _ when route.StartsWith("api/customers") => customerId,
                _ when route.StartsWith("api/users") => M03Database.AdminUserId,
                _ => Guid.NewGuid(),
            };
            return id.ToString();
        });

        var thrown = new ConcurrentQueue<string>();
        void Record(object? sender, System.Runtime.ExceptionServices.FirstChanceExceptionEventArgs e) =>
            thrown.Enqueue($"{e.Exception.GetType().Name}: {e.Exception.Message} >> {e.Exception.InnerException?.Message}");

        var failures = new List<string>();
        var statuses = new SortedDictionary<int, int>();
        var calls = 0;
        using var client = factory.CreateClient(new WebApplicationFactoryClientOptions { BaseAddress = new Uri("https://localhost"), AllowAutoRedirect = false });

        async Task CallAsync(Target target, string identity, string url)
        {
            using var request = new HttpRequestMessage(new HttpMethod(target.Method), url);
            request.Headers.Authorization = new("Bearer", Token(identity));
            if (target.Method is not ("GET" or "DELETE" or "HEAD")) request.Content = new StringContent("{}", Encoding.UTF8, "application/json");
            thrown.Clear();
            using var response = await client.SendAsync(request);
            var status = (int)response.StatusCode;
            calls++;
            statuses[status] = statuses.GetValueOrDefault(status) + 1;
            if (response.StatusCode == HttpStatusCode.InternalServerError)
                failures.Add($"{target.Method} {url} as {identity}{Environment.NewLine}      {string.Join(Environment.NewLine + "      ", thrown.Distinct().TakeLast(3))}");
        }

        AppDomain.CurrentDomain.FirstChanceException += Record;
        try
        {
            foreach (var target in targets)
                foreach (var identity in new[] { "admin", "device" })
                {
                    if (target.Method == "GET")
                    {
                        await CallAsync(target, identity, Path(target, realIds: true));
                        await CallAsync(target, identity, Path(target, realIds: true) + TypicalQuery);
                        await CallAsync(target, identity, Path(target, realIds: false));
                    }
                    else
                    {
                        // Anything that changes data gets an empty body: first on unknown ids, then on real records, as the
                        // dashboard's action buttons would.
                        await CallAsync(target, identity, Path(target, realIds: false));
                        if (target.Route.Contains('{')) await CallAsync(target, identity, Path(target, realIds: true));
                    }
                }
        }
        finally { AppDomain.CurrentDomain.FirstChanceException -= Record; }

        output.WriteLine($"{targets.Count} endpoints, {calls} calls: {string.Join(", ", statuses.Select(s => $"{s.Key} x{s.Value}"))}");
        foreach (var failure in failures) output.WriteLine("500  " + failure);
        failures.Should().BeEmpty("no request may end in an unhandled server error");
    }
}
