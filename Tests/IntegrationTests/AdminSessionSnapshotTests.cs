using System.Threading.Channels;
using GamingCafe.Api.Authentication;
using GamingCafe.Api.Data;
using GamingCafe.Api.Interfaces;
using GamingCafe.Api.Models;
using GamingCafe.Api.Services;
using GamingCafe.Shared.DTOs;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Http.Connections;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.AspNetCore.SignalR.Client;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Hosting;
using Npgsql;

namespace GamingCafe.IntegrationTests;

public sealed class AdminSessionSnapshotTests
{
    [Fact]
    public async Task AdminReconnectReceivesCurrentMembershipAndUtcTimersAcrossLifecycleAndTransfer()
    {
        using var setupTimeout = new CancellationTokenSource(TimeSpan.FromMinutes(4));
        var setupToken = setupTimeout.Token;
        var expected = Environment.GetEnvironmentVariable("GAMINGCAFE_TEST_TARGET_DATABASE");
        var settings = new NpgsqlConnectionStringBuilder(DatabaseTargetGuard.ValidateIsolatedTestConnection(
            Environment.GetEnvironmentVariable("ConnectionStrings__DefaultConnection"), expected, hasExpectedDatabaseEnvVar: true));
        Assert.True(settings.Host is "localhost" or "127.0.0.1" or "::1");

        // Connect to the explicit suite target for provisioning only. Clone template0
        // so sessions left by other tests cannot enter this test's database.
        var databaseName = DatabaseTargetGuard.ValidateTargetDatabaseName($"gcms_snapshot_test_{Guid.NewGuid():N}");
        var isolated = new NpgsqlConnectionStringBuilder(settings.ConnectionString) { Database = databaseName, Pooling = false };
        await using var provisioning = new NpgsqlConnection(settings.ConnectionString);
        await provisioning.OpenAsync(setupToken);
        await using (var identity = new NpgsqlCommand("""
            SELECT current_database() = @database AND current_user = @username
                AND inet_server_port() = @port AND inet_server_addr() IN ('127.0.0.1'::inet, '::1'::inet)
                AND pg_get_userbyid(datdba) = current_user
            FROM pg_database WHERE datname = current_database()
            """, provisioning))
        {
            var db = seed.ServiceProvider.GetRequiredService<GamingCafeDbContext>();
            var expected = Environment.GetEnvironmentVariable("GAMINGCAFE_TEST_TARGET_DATABASE");
            var settings = new NpgsqlConnectionStringBuilder(DatabaseTargetGuard.ValidateIsolatedTestConnection(
                Environment.GetEnvironmentVariable("ConnectionStrings__DefaultConnection"), expected, hasExpectedDatabaseEnvVar: true));
            await DatabaseTargetGuard.AssertConnectedDatabaseAsync(db, expected!, settings.Host, settings.Port, settings.Username, ct);
            db.Users.Add(admin);
            db.Devices.AddRange(devices);
            await db.SaveChangesAsync(ct);
            await seed.ServiceProvider.GetRequiredService<ISystemSettingsRepository>().SetSettingValueAsync("billing.tax_percent", "18", ct: ct);
            await seed.ServiceProvider.GetRequiredService<ISystemSettingsRepository>().SetSettingValueAsync("billing.tax_method", "\"INCLUSIVE\"", ct: ct);
        }

        await using (var create = new NpgsqlCommand($"CREATE DATABASE {databaseName} TEMPLATE template0", provisioning)
            { CommandTimeout = 120 })
            await create.ExecuteNonQueryAsync(setupToken);
        try
        {
            var options = new DbContextOptionsBuilder<GamingCafeDbContext>().UseNpgsql(isolated.ConnectionString).Options;
            await using (var migrationDb = new GamingCafeDbContext(options))
            {
                migrationDb.Database.SetCommandTimeout(120);
                await DatabaseTargetGuard.AssertConnectedDatabaseAsync(
                    migrationDb, databaseName, settings.Host, settings.Port, settings.Username, setupToken);
                await migrationDb.Database.MigrateAsync(setupToken);
            }
            using var timeout = new CancellationTokenSource(TimeSpan.FromMinutes(3));
            var ct = timeout.Token;

            using var factory = new WebApplicationFactory<Program>().WithWebHostBuilder(host =>
            {
                host.UseEnvironment("Development");
                host.UseSetting("ConnectionStrings:DefaultConnection", isolated.ConnectionString);
                host.ConfigureServices(services => services.RemoveAll<IHostedService>());
            });
            var admin = new User { Username = $"snapshot-{Guid.NewGuid():N}", PasswordHash = "unused" };
            var devices = Enumerable.Range(0, 3).Select(_ => new Device
            {
                DeviceCode = $"SNAP-{Guid.NewGuid():N}"[..17], DisplayName = "Snapshot test PC", RegistrationStatus = "APPROVED"
            }).ToArray();
            var destinationThumb = Guid.NewGuid().ToString("N") + Guid.NewGuid().ToString("N");
            devices[2].Credentials.Add(new DeviceCredential { CertificateThumbprint = destinationThumb, CredentialStatus = "ACTIVE" });
            using (var seed = factory.Services.CreateScope())
            {
                var db = seed.ServiceProvider.GetRequiredService<GamingCafeDbContext>();
                await DatabaseTargetGuard.AssertConnectedDatabaseAsync(db, databaseName, settings.Host, settings.Port, settings.Username, ct);
                db.Users.Add(admin);
                db.Devices.AddRange(devices);
                await db.SaveChangesAsync(ct);
                await seed.ServiceProvider.GetRequiredService<ISystemSettingsRepository>().SetSettingValueAsync("billing.tax_percent", "18", ct: ct);
            }

            var jwt = factory.Services.GetRequiredService<IJwtTokenService>();
            HubConnection Connect(string? token, WebApplicationFactory<Program>? host = null) => new HubConnectionBuilder()
                .WithUrl("https://localhost/hubs/agent", options =>
                {
                    options.Transports = HttpTransportType.LongPolling;
                    options.HttpMessageHandlerFactory = _ => (host ?? factory).Server.CreateHandler();
                    options.AccessTokenProvider = () => Task.FromResult(token);
                }).Build();
            await using var anonymous = Connect(null);
            await Assert.ThrowsAsync<HttpRequestException>(() => anonymous.StartAsync(ct));

            await using var connection = Connect(jwt.GenerateUserToken(admin, ["ADMIN"], []));
            var snapshots = Channel.CreateUnbounded<List<GamingSessionDto>>();
            using var listener = connection.On<List<GamingSessionDto>>("ActiveSessionsUpdated", sessions => { snapshots.Writer.TryWrite(sessions); });
            async Task<List<GamingSessionDto>> ReconnectAsync()
            {
                if (connection.State != HubConnectionState.Disconnected) await connection.StopAsync(ct);
                await connection.StartAsync(ct);
                return await snapshots.Reader.ReadAsync(ct);
            }

            async Task<T> SessionOperation<T>(Func<IGamingSessionService, Task<T>> operation)
            {
                using var scope = factory.Services.CreateScope();
                return await operation(scope.ServiceProvider.GetRequiredService<IGamingSessionService>());
            }

            Task<GamingSessionDto> StartAsync(Device device) => SessionOperation(service => service.StartSessionAsync(
                new StartSessionRequestDto { DeviceId = device.Id, CustomerName = "Snapshot guest", DurationMinutes = 60 }, admin.Id, ct));

            // No periodic broadcaster is running in this host. All snapshots come
            // from SignalR connection establishment, including those sent while idle.
            Assert.Empty(await ReconnectAsync());
            var beforeStart = DateTime.UtcNow;
            var first = await StartAsync(devices[0]);
            var second = await StartAsync(devices[1]);
            Assert.InRange(first.StartTimeUtc!.Value, beforeStart, DateTime.UtcNow);
            Assert.Equal(DateTimeKind.Utc, first.StartTimeUtc.Value.Kind);
            Assert.Equal(first.StartTimeUtc.Value.AddHours(1), first.EndTimeUtc);
            var active = await ReconnectAsync();
            Assert.Equal(2, active.Count);
            Assert.Contains(active, row => row.Id == first.Id && row.DeviceId == devices[0].Id && row.StartTimeUtc!.Value.Kind == DateTimeKind.Utc);

            var paused = await SessionOperation(service => service.PauseSessionAsync(first.Id, admin.Id, ct));
            var pausedSnapshot = Assert.Single(await ReconnectAsync(), row => row.Id == first.Id);
            Assert.Equal("PAUSED", pausedSnapshot.SessionStatus);
            Assert.InRange((paused.PausedAtUtc!.Value - pausedSnapshot.PausedAtUtc!.Value).Ticks, 0, 9);
            Assert.Equal(paused.RemainingSeconds, pausedSnapshot.RemainingSeconds);
            var resumed = await SessionOperation(service => service.ResumeSessionAsync(first.Id, admin.Id, ct));
            Assert.Null(resumed.PausedAtUtc);
            Assert.True(resumed.EndTimeUtc >= paused.EndTimeUtc);
            var extended = await SessionOperation(service => service.ExtendSessionAsync(first.Id,
                new ExtendSessionRequestDto { AdditionalMinutes = 10 }, admin.Id, ct));
            Assert.InRange((resumed.EndTimeUtc!.Value.AddMinutes(10) - extended.EndTimeUtc!.Value).Ticks, 0, 9);

            await using var destination = Connect(jwt.GenerateDeviceToken(devices[2], destinationThumb));
            var adminSnapshotAtDevice = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            using var deviceListener = destination.On<List<GamingSessionDto>>("ActiveSessionsUpdated",
                _ => { adminSnapshotAtDevice.TrySetResult(); });
            await destination.StartAsync(ct);
            var destinationBefore = await destination.InvokeAsync<OrderedSessionSnapshotDto>("GetOrderedSessionSnapshot", ct);
            Assert.Null(destinationBefore.Session);
            using (var transfer = factory.Services.CreateScope())
                await transfer.ServiceProvider.GetRequiredService<ArenaActionsService>()
                    .TransferSessionAsync(first.Id, devices[2].Id, "Snapshot verification", admin.Id, ct);
            var moved = Assert.Single(await ReconnectAsync(), row => row.Id == first.Id);
            Assert.Equal(devices[2].Id, moved.DeviceId);
            Assert.Equal(extended.EndTimeUtc, moved.EndTimeUtc);
            Assert.InRange(moved.RemainingSeconds, 0, moved.AllocatedDurationMinutes * 60);
            var destinationAfter = await destination.InvokeAsync<OrderedSessionSnapshotDto>("GetOrderedSessionSnapshot", ct);
            Assert.Equal(first.Id, destinationAfter.Session?.SessionId);
            Assert.True(destinationAfter.DeviceRevision > destinationBefore.DeviceRevision);
            Assert.False(adminSnapshotAtDevice.Task.IsCompleted);

            var beforeEnd = DateTime.UtcNow;
            var ended = await SessionOperation(service => service.EndSessionAsync(first.Id, admin.Id, ct: ct));
            Assert.InRange(ended.ActualEndTimeUtc!.Value, beforeEnd, DateTime.UtcNow);
            Assert.Equal(0, ended.RemainingSeconds);
            Assert.Equal(second.Id, Assert.Single(await ReconnectAsync()).Id);

            var beforeCancel = DateTime.UtcNow;
            var cancelled = await SessionOperation(service => service.CancelSessionAsync(second.Id, admin.Id, ct: ct));
            Assert.InRange(cancelled.ActualEndTimeUtc!.Value, beforeCancel, DateTime.UtcNow);
            Assert.Empty(await ReconnectAsync());

            var expiring = await StartAsync(devices[0]);
            using var timerHost = new WebApplicationFactory<Program>().WithWebHostBuilder(host =>
                host.UseSetting("ConnectionStrings:DefaultConnection", isolated.ConnectionString));
            await using var timerConnection = Connect(jwt.GenerateUserToken(admin, ["ADMIN"], []), timerHost);
            var periodic = Channel.CreateUnbounded<List<GamingSessionDto>>();
            using var timerListener = timerConnection.On<List<GamingSessionDto>>("ActiveSessionsUpdated",
                sessions => { periodic.Writer.TryWrite(sessions); });
            await timerConnection.StartAsync(ct);
            Assert.Equal(expiring.Id, Assert.Single(await periodic.Reader.ReadAsync(ct)).Id);
            var deadline = DateTime.UtcNow.AddMinutes(-1);
            using (var scope = factory.Services.CreateScope())
            {
                var db = scope.ServiceProvider.GetRequiredService<GamingCafeDbContext>();
                await db.Database.ExecuteSqlInterpolatedAsync($"""
                    UPDATE gaming_sessions SET start_time_utc = {deadline.AddHours(-1)}, end_time_utc = {deadline}
                    WHERE id = {expiring.Id}
                    """, ct);
            }
            while ((await periodic.Reader.ReadAsync(ct)).Count != 0) { }
            GamingSessionDto? expired;
            do
            {
                expired = await SessionOperation(service => service.GetSessionByIdAsync(expiring.Id, ct));
                if (expired?.SessionStatus != "COMPLETED") await Task.Delay(100, ct);
            } while (expired?.SessionStatus != "COMPLETED");
            Assert.Equal("COMPLETED", expired!.SessionStatus);
            // PostgreSQL stores microseconds while DateTime stores 100 ns ticks.
            Assert.InRange((deadline - expired.ActualEndTimeUtc!.Value).Ticks, 0, 9);
            Assert.Equal(0, expired.RemainingSeconds);
            Assert.Empty(await ReconnectAsync());
        }
        finally
        {
            // All hosts and unpooled child connections have been disposed.
            await using var drop = new NpgsqlCommand($"DROP DATABASE {databaseName}", provisioning) { CommandTimeout = 120 };
            await drop.ExecuteNonQueryAsync(CancellationToken.None);
        }
    }
}
