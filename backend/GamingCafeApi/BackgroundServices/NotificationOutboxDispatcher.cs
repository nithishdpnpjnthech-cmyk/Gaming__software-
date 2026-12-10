using System.Text.Json;
using GamingCafe.Api.Data;
using GamingCafe.Api.Hubs;
using GamingCafe.Api.Models;
using GamingCafe.Api.Services;
using Microsoft.AspNetCore.SignalR;
using Microsoft.EntityFrameworkCore;

namespace GamingCafe.Api.BackgroundServices;

public sealed class NotificationOutboxDispatcher : BackgroundService
{
    private readonly IServiceProvider _serviceProvider;
    private readonly ILogger<NotificationOutboxDispatcher> _logger;
    private readonly OperationalHealth? _health;
    private readonly OperationalPolicy? _policy;

    public NotificationOutboxDispatcher(IServiceProvider serviceProvider, ILogger<NotificationOutboxDispatcher> logger,
        OperationalHealth? health = null, OperationalPolicy? policy = null)
    {
        _serviceProvider = serviceProvider;
        _logger = logger;
        _health = health;
        _policy = policy;
    }

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        _logger.LogInformation("NotificationOutboxDispatcher started.");
        while (!stoppingToken.IsCancellationRequested)
        {
            try
            {
                await DispatchPendingAsync(stoppingToken);
                _health?.Observe("NotificationOutbox", true);
            }
            catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
            {
                break;
            }
            catch (Exception ex)
            {
                _health?.Observe("NotificationOutbox", false);
                _logger.LogError(ex, "Error in NotificationOutboxDispatcher loop.");
            }

            try
            {
                await Task.Delay(TimeSpan.FromSeconds(2), stoppingToken);
            }
            catch (OperationCanceledException)
            {
                break;
            }
        }
    }

    public async Task<int> DispatchPendingAsync(CancellationToken ct = default)
    {
        using var scope = _serviceProvider.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<GamingCafeDbContext>();
        var hub = scope.ServiceProvider.GetRequiredService<IHubContext<AgentHub>>();
        var now = DateTime.UtcNow;

        var isPostgreSql = db.Database.IsNpgsql();
        await using var transaction = isPostgreSql ? await db.Database.BeginTransactionAsync(ct) : null;
        var pending = isPostgreSql
            ? await db.NotificationOutbox.FromSqlInterpolated($"""
                SELECT * FROM notification_outbox
                WHERE status = 'PENDING' AND next_attempt_at_utc <= {now}
                ORDER BY created_at_utc, id
                LIMIT 25
                FOR UPDATE SKIP LOCKED
                """).IgnoreQueryFilters().ToListAsync(ct)
            : await db.NotificationOutbox.IgnoreQueryFilters().Where(o => o.Status == "PENDING" && o.NextAttemptAtUtc <= now)
                .OrderBy(o => o.CreatedAtUtc).ThenBy(o => o.Id).Take(25).ToListAsync(ct);

        int deliveredCount = 0;
        var deliveredItems = new List<NotificationOutbox>();
        foreach (var item in pending)
        {
            item.LastAttemptAtUtc = DateTime.UtcNow;
            item.MaxAttempts = Math.Clamp(item.MaxAttempts, 1, _policy?.MaxDeliveryAttempts ?? 5);
            try
            {
                using var doc = JsonDocument.Parse(item.PayloadJson);
                if (doc.RootElement.ValueKind != JsonValueKind.Object)
                    throw new JsonException("Expected a notification object.");
                var target = item.TargetGroup == HumanDashboardLifetimeManager.DashboardGroupName
                    ? DashboardEvents.Target(item.BranchIds, NotificationService.RequiresAdmin(item.EventType))
                    : item.TargetGroup;
                using var deadline = CancellationTokenSource.CreateLinkedTokenSource(ct);
                deadline.CancelAfter(TimeSpan.FromSeconds(_policy?.SendTimeoutSeconds ?? 15));
                await hub.Clients.Group(target).SendAsync(item.MethodName, doc.RootElement.Clone(), deadline.Token);
                item.Status = "DELIVERED";
                item.DeliveredAtUtc = DateTime.UtcNow;
                item.LastError = null;
                deliveredItems.Add(item);
                deliveredCount++;
            }
            catch (Exception ex) when (!ct.IsCancellationRequested)
            {
                item.AttemptCount++;
                item.FirstFailureAtUtc ??= DateTime.UtcNow;
                // This field is persisted outside the redacting log sink.
                item.LastError = ex is JsonException ? "Invalid notification payload." : "Notification delivery failed.";
                if (ex is JsonException || item.AttemptCount >= item.MaxAttempts)
                {
                    item.Status = "FAILED";
                    db.AuditLogs.Add(new AuditLog
                    {
                        Action = "NOTIFICATION_DELIVERY_FAILED", TargetType = "NotificationOutbox", TargetId = item.Id,
                        BranchIds = item.BranchIds ?? [],
                        Details = JsonSerializer.Serialize(new { actorType = "SYSTEM", outcome = "FAILURE",
                            eventType = item.EventType, attempts = item.AttemptCount, category = item.LastError })
                    });
                    _logger.LogError(ex, "Outbox notification {Id} ({EventType}) exhausted {Max} attempts.", item.Id, item.EventType, item.MaxAttempts);
                }
                else
                {
                    var backoffSeconds = Math.Min(_policy?.RetryMaxSeconds ?? 300,
                        (_policy?.RetryBaseSeconds ?? 5) * Math.Pow(2, item.AttemptCount - 1));
                    item.NextAttemptAtUtc = DateTime.UtcNow.AddSeconds(backoffSeconds);
                    _logger.LogWarning(ex, "Outbox notification {Id} delivery failed (attempt {Attempt}); retrying in {Sec}s.", item.Id, item.AttemptCount, backoffSeconds);
                }
            }
        }

        if (deliveredItems.Count > 0)
        {
            var notificationService = scope.ServiceProvider.GetService<NotificationService>() ?? new NotificationService(db);
            await notificationService.FanoutOutboxItemsAsync(deliveredItems, ct);
        }

        if (pending.Count > 0)
            await db.SaveChangesAsync(ct);
        if (transaction != null)
            await transaction.CommitAsync(ct);

        foreach (var target in deliveredItems.Where(item => item.TargetGroup == HumanDashboardLifetimeManager.DashboardGroupName)
                     .Select(item => DashboardEvents.Target(item.BranchIds, NotificationService.RequiresAdmin(item.EventType)))
                     .Distinct(StringComparer.Ordinal))
        {
            try
            {
                await hub.Clients.Group(target).SendAsync("NotificationsChanged", ct);
            }
            catch (Exception ex) when (!ct.IsCancellationRequested)
            {
                _logger.LogDebug(ex, "Committed inbox refresh could not be sent.");
            }
        }

        return deliveredCount;
    }
}
