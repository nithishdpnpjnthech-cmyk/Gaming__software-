using System.Diagnostics;
using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Reflection;
using System.Security.Cryptography;
using System.Text.Json;
using GamingCafe.Api.Authentication;
using GamingCafe.Api.Data;
using GamingCafe.Api.Data.Migrations;
using GamingCafe.Api.Hubs;
using GamingCafe.Api.Models;
using GamingCafe.Shared.Constants;
using Microsoft.AspNetCore.Http.Connections;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.AspNetCore.SignalR;
using Microsoft.AspNetCore.SignalR.Client;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Migrations;
using Microsoft.EntityFrameworkCore.Migrations.Operations;
using Microsoft.Extensions.DependencyInjection;
using Npgsql;

namespace GamingCafe.IntegrationTests;

public sealed class HumanJwtRevocationTests
{
    [Fact]
    public async Task CommittedDeactivationAndDowngradeRevokeHumanHttpAndDashboardAccess()
    {
        using var deadline = new CancellationTokenSource(TimeSpan.FromSeconds(100));
        var ct = deadline.Token;
        using var hostA = new WebApplicationFactory<Program>();
        using var hostB = new WebApplicationFactory<Program>();
        using var writer = hostB.CreateClient();
        using var clientA = hostA.CreateClient();
        using var clientB = hostB.CreateClient();
        var fixture = await SeedAsync(hostA, ct);
        var staffToken = await LoginAsync(clientA, fixture.Staff, ct);
        var adminToken = await LoginAsync(clientA, fixture.Admin, ct);
        var operatorToken = await LoginAsync(writer, fixture.Operator, ct);
        writer.DefaultRequestHeaders.Authorization = Bearer(operatorToken);
        clientA.DefaultRequestHeaders.Authorization = Bearer(staffToken);
        clientB.DefaultRequestHeaders.Authorization = Bearer(adminToken);

        await using var staff = Connect(hostA, staffToken);
        await using var admin = Connect(hostB, adminToken);
        await using var unaffected = Connect(hostA, operatorToken);
        var staffDelivery = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var adminDelivery = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var authorizedDelivery = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var staffClosed = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var adminClosed = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        staff.Closed += _ => { staffClosed.TrySetResult(); return Task.CompletedTask; };
        admin.Closed += _ => { adminClosed.TrySetResult(); return Task.CompletedTask; };
        using var s = staff.On("K04RevocationTest", () => staffDelivery.TrySetResult());
        using var a = admin.On("K04RevocationTest", () => adminDelivery.TrySetResult());
        using var u = unaffected.On("K04RevocationTest", () => authorizedDelivery.TrySetResult());
        await StartReadyAsync(staff, ct);
        await StartReadyAsync(admin, ct);
        await StartReadyAsync(unaffected, ct);
        Assert.Equal(HttpStatusCode.OK, (await clientA.GetAsync("/api/auth/me", ct)).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await clientB.GetAsync("/api/users", ct)).StatusCode);

        using var deactivation = await writer.PutAsJsonAsync($"/api/users/{fixture.Staff.Id}/status", false, ct);
        deactivation.EnsureSuccessStatusCode();
        await SetRoleAsync(hostA, fixture.Admin.Id, "STAFF", ct);

        using var staleRead = await clientA.GetAsync("/api/auth/me", ct);
        using var staleWrite = await clientA.PostAsJsonAsync("/api/arena/messages",
            new { fixture.DeviceId, MessageText = "K04 synthetic message" }, ct);
        using var staleAdmin = await clientB.GetAsync("/api/users", ct);
        var persisted = await CountWritesAsync(hostB, fixture, ct);
        await hostA.Services.GetRequiredService<IHubContext<AgentHub>>().Clients.Group("AdminDashboard")
            .SendAsync("K04RevocationTest", ct);
        await hostB.Services.GetRequiredService<IHubContext<AgentHub>>().Clients.Group("AdminDashboard")
            .SendAsync("K04RevocationTest", ct);
        await authorizedDelivery.Task.WaitAsync(TimeSpan.FromSeconds(10), ct);
        await Task.WhenAll(
            Task.WhenAny(staffClosed.Task, staffDelivery.Task).WaitAsync(TimeSpan.FromSeconds(15), ct),
            Task.WhenAny(adminClosed.Task, adminDelivery.Task).WaitAsync(TimeSpan.FromSeconds(15), ct));
        var staleReconnect = await CanReconnectAsync(hostB, staffToken, ct);
        var freshToken = await LoginAsync(writer, fixture.Admin, ct);
        using var fresh = hostB.CreateClient();
        fresh.DefaultRequestHeaders.Authorization = Bearer(freshToken);
        using var freshDenied = await fresh.GetAsync("/api/users", ct);
        Assert.Equal(HttpStatusCode.Forbidden, freshDenied.StatusCode);

        var actual = (staleRead.StatusCode, staleWrite.StatusCode, persisted, staleAdmin.StatusCode,
            staffDelivery.Task.IsCompleted, adminDelivery.Task.IsCompleted, staleReconnect);
        Assert.Equal((HttpStatusCode.Unauthorized, HttpStatusCode.Unauthorized, 0, HttpStatusCode.Unauthorized,
            false, false, false), actual);
    }

    [Fact]
    public async Task ReactivationRoleRestorationAndPermissionChanges_KeepPriorJwtPermanentlyInvalid()
    {
        using var deadline = new CancellationTokenSource(TimeSpan.FromSeconds(100));
        var ct = deadline.Token;
        using var hostA = new WebApplicationFactory<Program>();
        using var hostB = new WebApplicationFactory<Program>();
        using var writer = hostB.CreateClient();
        using var staffClient = hostA.CreateClient();
        using var adminClient = hostA.CreateClient();
        using var anonymous = hostA.CreateClient();

        var fixture = await SeedAsync(hostA, ct);
        var staffTokenBeforeDeactivate = await LoginAsync(staffClient, fixture.Staff, ct);
        var adminTokenBeforeRoleAndPerm = await LoginAsync(adminClient, fixture.Admin, ct);
        var operatorToken = await LoginAsync(writer, fixture.Operator, ct);

        writer.DefaultRequestHeaders.Authorization = Bearer(operatorToken);
        staffClient.DefaultRequestHeaders.Authorization = Bearer(staffTokenBeforeDeactivate);
        adminClient.DefaultRequestHeaders.Authorization = Bearer(adminTokenBeforeRoleAndPerm);

        // Anonymous health endpoint stays accessible, valid device SignalR connection stays unaffected.
        Assert.Equal(HttpStatusCode.OK, (await anonymous.GetAsync("/api/health/ready", ct)).StatusCode);
        var deviceToken = hostA.Services.GetRequiredService<IJwtTokenService>()
            .GenerateDeviceToken(new Device { Id = fixture.DeviceId, DeviceCode = fixture.DeviceCode }, fixture.DeviceThumbprint);
        await using var deviceHub = Connect(hostA, deviceToken);
        await deviceHub.StartAsync(ct);

        // 1. Deactivate -> Reactivate: old token must remain HTTP 401 forever; fresh login returns HTTP 200.
        using (var deact = await writer.PutAsJsonAsync($"/api/users/{fixture.Staff.Id}/status", false, ct))
            deact.EnsureSuccessStatusCode();
        Assert.Equal(HttpStatusCode.Unauthorized, (await staffClient.GetAsync("/api/auth/me", ct)).StatusCode);

        using (var react = await writer.PutAsJsonAsync($"/api/users/{fixture.Staff.Id}/status", true, ct))
            react.EnsureSuccessStatusCode();
        Assert.Equal(HttpStatusCode.Unauthorized, (await staffClient.GetAsync("/api/auth/me", ct)).StatusCode);

        var freshStaffToken = await LoginAsync(writer, fixture.Staff, ct);
        using (var freshStaffClient = hostB.CreateClient())
        {
            freshStaffClient.DefaultRequestHeaders.Authorization = Bearer(freshStaffToken);
            Assert.Equal(HttpStatusCode.OK, (await freshStaffClient.GetAsync("/api/auth/me", ct)).StatusCode);
            Assert.Equal(HttpStatusCode.Forbidden, (await freshStaffClient.GetAsync("/api/users", ct)).StatusCode);
        }

        // 2. Role downgrade ADMIN -> STAFF -> restore ADMIN: old ADMIN token remains HTTP 401 after restore.
        await SetRoleAsync(hostB, fixture.Admin.Id, "STAFF", ct);
        Assert.Equal(HttpStatusCode.Unauthorized, (await adminClient.GetAsync("/api/users", ct)).StatusCode);
        await SetRoleAsync(hostB, fixture.Admin.Id, "ADMIN", ct);
        Assert.Equal(HttpStatusCode.Unauthorized, (await adminClient.GetAsync("/api/users", ct)).StatusCode);

        // Fresh ADMIN login sees restored role; attach a test-isolated role so role_permissions trigger tests never affect parallel suites.
        var freshAdminToken = await LoginAsync(writer, fixture.Admin, ct);
        using var adminTokenClient = hostA.CreateClient();
        adminTokenClient.DefaultRequestHeaders.Authorization = Bearer(freshAdminToken);
        Assert.Equal(HttpStatusCode.OK, (await adminTokenClient.GetAsync("/api/users", ct)).StatusCode);

        using (var scope = hostB.Services.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<GamingCafeDbContext>();
            var isolatedRole = new Role
            {
                Code = $"K04P_{Guid.NewGuid():N}"[..24],
                Name = "K04 isolated permission role"
            };
            var permission = new Permission
            {
                Code = $"k04:perm:{Guid.NewGuid():N}"[..32],
                Module = "k04",
                Action = $"act-{Guid.NewGuid():N}"[..20]
            };
            db.Roles.Add(isolatedRole);
            db.Permissions.Add(permission);
            await db.SaveChangesAsync(ct);

            db.UserRoles.Add(new UserRole { UserId = fixture.Admin.Id, RoleId = isolatedRole.Id });
            await db.SaveChangesAsync(ct);

            var tokenWithIsolatedRole = await LoginAsync(writer, fixture.Admin, ct);
            using var isolatedPermClient = hostA.CreateClient();
            isolatedPermClient.DefaultRequestHeaders.Authorization = Bearer(tokenWithIsolatedRole);
            Assert.Equal(HttpStatusCode.OK, (await isolatedPermClient.GetAsync("/api/users", ct)).StatusCode);

            var link = new RolePermission { RoleId = isolatedRole.Id, PermissionId = permission.Id };
            db.RolePermissions.Add(link);
            await db.SaveChangesAsync(ct);
            Assert.Equal(HttpStatusCode.Unauthorized, (await isolatedPermClient.GetAsync("/api/users", ct)).StatusCode);

            db.RolePermissions.Remove(link);
            db.Permissions.Remove(permission);
            await db.SaveChangesAsync(ct);
            Assert.Equal(HttpStatusCode.Unauthorized, (await isolatedPermClient.GetAsync("/api/users", ct)).StatusCode);

            var isolatedAssignment = await db.UserRoles.SingleAsync(
                ur => ur.UserId == fixture.Admin.Id && ur.RoleId == isolatedRole.Id, ct);
            db.UserRoles.Remove(isolatedAssignment);
            db.Roles.Remove(isolatedRole);
            await db.SaveChangesAsync(ct);
        }

        // Fresh ADMIN login still succeeds after restoration, and unaffected device SignalR remains connected.
        var reissuedAdminToken = await LoginAsync(hostB.CreateClient(), fixture.Admin, ct);
        using (var postRestoreAdmin = hostA.CreateClient())
        {
            postRestoreAdmin.DefaultRequestHeaders.Authorization = Bearer(reissuedAdminToken);
            Assert.Equal(HttpStatusCode.OK, (await postRestoreAdmin.GetAsync("/api/users", ct)).StatusCode);
        }

        Assert.Equal(HubConnectionState.Connected, deviceHub.State);
    }

    [Fact]
    public async Task IdleSignalRConnection_IsRevokedWithinRevalidationInterval_AndRestartPreservesInvalidation()
    {
        using var deadline = new CancellationTokenSource(TimeSpan.FromSeconds(100));
        var ct = deadline.Token;
        using var hostA = new WebApplicationFactory<Program>();
        using var hostB = new WebApplicationFactory<Program>();
        var fixture = await SeedAsync(hostA, ct);
        var staffToken = await LoginAsync(hostA.CreateClient(), fixture.Staff, ct);
        var adminToken = await LoginAsync(hostA.CreateClient(), fixture.Admin, ct);
        var operatorToken = await LoginAsync(hostB.CreateClient(), fixture.Operator, ct);

        using var writer = hostB.CreateClient();
        writer.DefaultRequestHeaders.Authorization = Bearer(operatorToken);

        var lifetimeManager = hostA.Services.GetRequiredService<HumanDashboardLifetimeManager>();
        await using var idleStaff = Connect(hostA, staffToken);
        await using var activeAdmin = Connect(hostA, adminToken);
        var idleClosed = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        idleStaff.Closed += _ => { idleClosed.TrySetResult(); return Task.CompletedTask; };
        await StartReadyAsync(idleStaff, ct);
        await StartReadyAsync(activeAdmin, ct);
        Assert.True(lifetimeManager.ActiveHumanConnectionCount >= 2);

        // Zero hub invocations and zero outbound broadcasts: background 5s sweep must terminate idle connection.
        var sw = Stopwatch.StartNew();
        using (var deact = await writer.PutAsJsonAsync($"/api/users/{fixture.Staff.Id}/status", false, ct))
            deact.EnsureSuccessStatusCode();
        await idleClosed.Task.WaitAsync(TimeSpan.FromSeconds(9), ct);
        sw.Stop();
        Assert.InRange(sw.Elapsed.TotalSeconds, 0.0, 9.0);

        // Protected hub method invocation on revoked human connection immediately aborts with HubException.
        await SetRoleAsync(hostB, fixture.Admin.Id, "STAFF", ct);
        using var deactAdmin = await writer.PutAsJsonAsync($"/api/users/{fixture.Admin.Id}/status", false, ct);
        deactAdmin.EnsureSuccessStatusCode();
        await Assert.ThrowsAnyAsync<Exception>(() => activeAdmin.InvokeAsync("Heartbeat",
            new { DeviceId = fixture.DeviceId, AgentVersion = "1.0" }, ct));

        // Fresh host startup (simulating restart recovery) rejects pre-restart invalidated token.
        using var restartedHost = new WebApplicationFactory<Program>();
        using var restartedClient = restartedHost.CreateClient();
        restartedClient.DefaultRequestHeaders.Authorization = Bearer(staffToken);
        Assert.Equal(HttpStatusCode.Unauthorized, (await restartedClient.GetAsync("/api/auth/me", ct)).StatusCode);
        Assert.False(await CanReconnectAsync(restartedHost, adminToken, ct));
    }

    [Fact]
    public async Task SecurityRevisionTrigger_ConcurrentUpdatesAreAtomicAndRollbackPreservesPriorToken()
    {
        using var deadline = new CancellationTokenSource(TimeSpan.FromSeconds(60));
        var ct = deadline.Token;
        using var host = new WebApplicationFactory<Program>();
        var fixture = await SeedAsync(host, ct);
        var initialToken = await LoginAsync(host.CreateClient(), fixture.Admin, ct);

        long initialRevision;
        Guid isolatedRoleId;
        using (var scope = host.Services.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<GamingCafeDbContext>();
            var isolatedRole = new Role
            {
                Code = $"K04C_{Guid.NewGuid():N}"[..24],
                Name = "K04 concurrency role"
            };
            db.Roles.Add(isolatedRole);
            await db.SaveChangesAsync(ct);
            db.UserRoles.Add(new UserRole { UserId = fixture.Admin.Id, RoleId = isolatedRole.Id });
            await db.SaveChangesAsync(ct);

            initialToken = await LoginAsync(host.CreateClient(), fixture.Admin, ct);
            initialRevision = await db.Users.Where(u => u.Id == fixture.Admin.Id)
                .Select(u => u.SecurityRevision).SingleAsync(ct);
            isolatedRoleId = isolatedRole.Id;

            // Rolled-back transaction must NOT advance security_revision or invalidate prior token.
            await using var tx = await db.Database.BeginTransactionAsync(ct);
            await db.Users.Where(u => u.Id == fixture.Admin.Id)
                .ExecuteUpdateAsync(s => s.SetProperty(u => u.IsActive, false), ct);
            await tx.RollbackAsync(ct);
        }

        using (var client = host.CreateClient())
        {
            client.DefaultRequestHeaders.Authorization = Bearer(initialToken);
            Assert.Equal(HttpStatusCode.OK, (await client.GetAsync("/api/auth/me", ct)).StatusCode);
        }

        // Parallel committed updates across role_permissions must produce zero lost trigger increments.
        var tasks = Enumerable.Range(0, 6).Select(async idx =>
        {
            using var scope = host.Services.CreateScope();
            var db = scope.ServiceProvider.GetRequiredService<GamingCafeDbContext>();
            var perm = new Permission
            {
                Code = $"k04:conc:{idx}:{Guid.NewGuid():N}"[..32],
                Module = "k04c",
                Action = $"act-{idx}-{Guid.NewGuid():N}"[..20]
            };
            db.Permissions.Add(perm);
            await db.SaveChangesAsync(ct);
            db.RolePermissions.Add(new RolePermission { RoleId = isolatedRoleId, PermissionId = perm.Id });
            await db.SaveChangesAsync(ct);
        });
        await Task.WhenAll(tasks);

        using (var verifyScope = host.Services.CreateScope())
        {
            var db = verifyScope.ServiceProvider.GetRequiredService<GamingCafeDbContext>();
            var afterRevision = await db.Users.Where(u => u.Id == fixture.Admin.Id)
                .Select(u => u.SecurityRevision).SingleAsync(ct);
            Assert.Equal(initialRevision + 6, afterRevision);
        }

        using (var client = host.CreateClient())
        {
            client.DefaultRequestHeaders.Authorization = Bearer(initialToken);
            Assert.Equal(HttpStatusCode.Unauthorized, (await client.GetAsync("/api/auth/me", ct)).StatusCode);
        }
    }

    [BranchFoundationFact]
    public async Task HumanSecurityRevisionMigration_UpDownAndReUpPreserveUsersAndRoles()
    {
        var branchConnection = Environment.GetEnvironmentVariable(BranchFoundationMigrationTests.ConnectionVariable);
        if (string.IsNullOrWhiteSpace(branchConnection))
            return;

        var schema = $"k04_rev_mig_{Guid.NewGuid():N}";
        var csb = new NpgsqlConnectionStringBuilder(branchConnection) { Pooling = false, SearchPath = schema };
        await using var conn = new NpgsqlConnection(csb.ConnectionString);
        await conn.OpenAsync();

        try
        {
            await using (var init = new NpgsqlCommand($"""
                CREATE SCHEMA {schema};
                CREATE TABLE roles (id uuid PRIMARY KEY, code varchar(50) NOT NULL UNIQUE, name varchar(100) NOT NULL, is_system_role boolean NOT NULL DEFAULT false, created_at timestamptz NOT NULL DEFAULT now());
                CREATE TABLE permissions (id uuid PRIMARY KEY, code varchar(100) NOT NULL UNIQUE, module varchar(50) NOT NULL, action varchar(50) NOT NULL, description text);
                CREATE TABLE users (id uuid PRIMARY KEY, username varchar(100) NOT NULL UNIQUE, password_hash text NOT NULL, is_active boolean NOT NULL DEFAULT true, created_at timestamptz NOT NULL DEFAULT now(), updated_at timestamptz NOT NULL DEFAULT now());
                CREATE TABLE user_roles (user_id uuid NOT NULL REFERENCES users(id) ON DELETE CASCADE, role_id uuid NOT NULL REFERENCES roles(id) ON DELETE CASCADE, PRIMARY KEY (user_id, role_id));
                CREATE TABLE role_permissions (role_id uuid NOT NULL REFERENCES roles(id) ON DELETE CASCADE, permission_id uuid NOT NULL REFERENCES permissions(id) ON DELETE CASCADE, PRIMARY KEY (role_id, permission_id));
                INSERT INTO roles (id, code, name) VALUES ('11111111-1111-1111-1111-111111111111', 'ADMIN', 'Admin');
                INSERT INTO users (id, username, password_hash) VALUES ('22222222-2222-2222-2222-222222222222', 'mig-owner', 'hash');
                INSERT INTO user_roles (user_id, role_id) VALUES ('22222222-2222-2222-2222-222222222222', '11111111-1111-1111-1111-111111111111');
                """, conn))
            {
                await init.ExecuteNonQueryAsync();
            }

            var mig = new HumanSecurityRevision();
            foreach (var op in BuildMigrationSql(mig, isUp: true))
                await using (var cmd = new NpgsqlCommand(op.Sql, conn)) await cmd.ExecuteNonQueryAsync();

            await using (var toggle = new NpgsqlCommand("UPDATE users SET is_active = false WHERE id = '22222222-2222-2222-2222-222222222222';", conn))
                await toggle.ExecuteNonQueryAsync();
            await using (var readRev = new NpgsqlCommand("SELECT security_revision FROM users WHERE id = '22222222-2222-2222-2222-222222222222';", conn))
                Assert.Equal(2L, (long)(await readRev.ExecuteScalarAsync())!);

            foreach (var op in BuildMigrationSql(mig, isUp: false))
                await using (var cmd = new NpgsqlCommand(op.Sql, conn)) await cmd.ExecuteNonQueryAsync();

            await using (var colCheck = new NpgsqlCommand("SELECT count(*) FROM information_schema.columns WHERE table_schema = @s AND table_name = 'users' AND column_name = 'security_revision';", conn))
            {
                colCheck.Parameters.AddWithValue("s", schema);
                Assert.Equal(0L, (long)(await colCheck.ExecuteScalarAsync())!);
            }
            await using (var rowCheck = new NpgsqlCommand("SELECT count(*) FROM user_roles;", conn))
                Assert.Equal(1L, (long)(await rowCheck.ExecuteScalarAsync())!);

            foreach (var op in BuildMigrationSql(mig, isUp: true))
                await using (var cmd = new NpgsqlCommand(op.Sql, conn)) await cmd.ExecuteNonQueryAsync();
            await using (var reUpRev = new NpgsqlCommand("SELECT security_revision FROM users WHERE id = '22222222-2222-2222-2222-222222222222';", conn))
                Assert.Equal(1L, (long)(await reUpRev.ExecuteScalarAsync())!);
        }
        finally
        {
            await using var cleanup = new NpgsqlCommand($"DROP SCHEMA IF EXISTS {schema} CASCADE;", conn);
            await cleanup.ExecuteNonQueryAsync();
        }
    }

    private static IReadOnlyList<SqlOperation> BuildMigrationSql(HumanSecurityRevision migration, bool isUp)
    {
        const string provider = "Npgsql.EntityFrameworkCore.PostgreSQL";
        migration.ActiveProvider = provider;
        var builder = new MigrationBuilder(provider);
        var methodName = isUp ? "Up" : "Down";
        typeof(HumanSecurityRevision)
            .GetMethod(methodName, BindingFlags.Instance | BindingFlags.NonPublic)!
            .Invoke(migration, [builder]);
        return builder.Operations.OfType<SqlOperation>().ToArray();
    }

    private static async Task StartReadyAsync(HubConnection connection, CancellationToken ct)
    {
        var ready = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        using var subscription = connection.On<JsonElement>("ActiveSessionsUpdated", _ => ready.TrySetResult());
        await connection.StartAsync(ct);
        await ready.Task.WaitAsync(TimeSpan.FromSeconds(15), ct);
    }

    private static HubConnection Connect(WebApplicationFactory<Program> host, string token)
    {
        var sockets = host.Server.CreateWebSocketClient();
        sockets.ConfigureRequest = request => request.Headers.Authorization = $"Bearer {token}";
        return new HubConnectionBuilder()
            .WithUrl(new Uri(host.Server.BaseAddress, "/hubs/agent"), options =>
            {
                options.SkipNegotiation = true;
                options.Transports = HttpTransportType.WebSockets;
                options.WebSocketFactory = async (context, ct) => await sockets.ConnectAsync(context.Uri, ct);
            }).Build();
    }

    private static async Task<bool> CanReconnectAsync(WebApplicationFactory<Program> host, string token,
        CancellationToken ct)
    {
        await using var connection = Connect(host, token);
        try
        {
            await connection.StartAsync(ct);
            return true;
        }
        catch (Exception ex) when (!ct.IsCancellationRequested &&
            ex.Message.Contains("401", StringComparison.Ordinal))
        {
            return false;
        }
    }

    private static AuthenticationHeaderValue Bearer(string token) => new("Bearer", token);

    private static async Task<string> LoginAsync(HttpClient client, TestUser user, CancellationToken ct)
    {
        using var response = await client.PostAsJsonAsync("/api/auth/login", new { user.Username, user.Password }, ct);
        response.EnsureSuccessStatusCode();
        var body = await response.Content.ReadFromJsonAsync<JsonElement>(ct);
        return body.GetProperty("token").GetString()!;
    }

    private static async Task<(TestUser Staff, TestUser Admin, TestUser Operator, Guid DeviceId, string DeviceCode, string DeviceThumbprint)> SeedAsync(
        WebApplicationFactory<Program> host, CancellationToken ct)
    {
        using var scope = host.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<GamingCafeDbContext>();
        var roles = await db.Roles.ToDictionaryAsync(r => r.Code, r => r.Id, ct);
        TestUser Add(string role)
        {
            var password = Guid.NewGuid().ToString("N");
            var user = new User
            {
                Username = $"k04-{Guid.NewGuid():N}",
                PasswordHash = BCrypt.Net.BCrypt.HashPassword(password)
            };
            user.UserRoles.Add(new UserRole { RoleId = roles[role] });
            db.Users.Add(user);
            return new TestUser(user.Id, user.Username, password);
        }
        var staff = Add("STAFF");
        var admin = Add("ADMIN");
        var operatorUser = Add("SUPER_ADMIN");
        var thumbprint = Convert.ToHexString(RandomNumberGenerator.GetBytes(32));
        var device = new Device
        {
            DeviceCode = $"k04-{Guid.NewGuid():N}",
            DisplayName = "K04 test device",
            RegistrationStatus = RegistrationStatuses.Approved
        };
        device.Credentials.Add(new DeviceCredential
        {
            CertificateThumbprint = thumbprint,
            CredentialStatus = CredentialStatuses.Active
        });
        db.Devices.Add(device);
        await db.SaveChangesAsync(ct);
        return (staff, admin, operatorUser, device.Id, device.DeviceCode, thumbprint);
    }

    private static async Task SetRoleAsync(WebApplicationFactory<Program> host, Guid userId, string role,
        CancellationToken ct)
    {
        using var scope = host.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<GamingCafeDbContext>();
        var existing = await db.UserRoles.Where(row => row.UserId == userId).ToListAsync(ct);
        var newRoleId = await db.Roles.Where(row => row.Code == role).Select(row => row.Id).SingleAsync(ct);
        db.UserRoles.RemoveRange(existing);
        db.UserRoles.Add(new UserRole { UserId = userId, RoleId = newRoleId });
        await db.SaveChangesAsync(ct);
    }

    private static async Task<int> CountWritesAsync(WebApplicationFactory<Program> host,
        (TestUser Staff, TestUser Admin, TestUser Operator, Guid DeviceId, string DeviceCode, string DeviceThumbprint) fixture, CancellationToken ct)
    {
        using var scope = host.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<GamingCafeDbContext>();
        return await db.PlayerMessages.CountAsync(message =>
            message.DeviceId == fixture.DeviceId && message.SentByUserId == fixture.Staff.Id, ct);
    }

    private sealed record TestUser(Guid Id, string Username, string Password);
}
