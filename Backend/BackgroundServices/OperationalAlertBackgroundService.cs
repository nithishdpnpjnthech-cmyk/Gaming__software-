using GamingCafe.Api.Data;
using GamingCafe.Api.Services;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;

namespace GamingCafe.Api.BackgroundServices;

/// <summary>
/// Looks for stuck commands and PCs whose lock screen is not doing what the server asked, and raises (or closes)
/// an operational alert for each. The alerts are ordinary notification-outbox events, so they reach the admin
/// dashboard in real time and the inbox of the people allowed to act on them.
/// </summary>
public sealed class OperationalAlertBackgroundService(IServiceScopeFactory scopes, IHostApplicationLifetime lifetime,
    IConfiguration configuration, ILogger<OperationalAlertBackgroundService> logger) : BackgroundService
{
    private static readonly TimeSpan Interval = TimeSpan.FromSeconds(15);
    private readonly OperationalAlertState _state = new();

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        if (!await ServerStartup.WaitAsync(lifetime, stoppingToken)) return;
        var options = OperationalAlertOptions.From(configuration);
        while (!stoppingToken.IsCancellationRequested)
        {
            try
            {
                await Task.Delay(Interval, stoppingToken);
                await using var scope = scopes.CreateAsyncScope();
                var db = scope.ServiceProvider.GetRequiredService<GamingCafeDbContext>();
                await OperationalAlertEvaluator.EvaluateAsync(db, _state, options, DateTime.UtcNow, stoppingToken);
            }
            catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested) { break; }
            catch (Exception ex) { logger.LogError(ex, "Operational alert evaluation failed."); }
        }
    }
}
