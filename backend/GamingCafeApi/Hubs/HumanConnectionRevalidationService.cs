using System;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;

namespace GamingCafe.Api.Hubs;

public sealed class HumanConnectionRevalidationService : BackgroundService
{
    public static readonly TimeSpan DefaultRevalidationInterval = TimeSpan.FromSeconds(5);

    private readonly HumanDashboardLifetimeManager _lifetimeManager;
    private readonly ILogger<HumanConnectionRevalidationService> _logger;
    private readonly TimeSpan _interval;

    public HumanConnectionRevalidationService(
        HumanDashboardLifetimeManager lifetimeManager,
        ILogger<HumanConnectionRevalidationService> logger)
        : this(lifetimeManager, logger, DefaultRevalidationInterval)
    {
    }

    internal HumanConnectionRevalidationService(
        HumanDashboardLifetimeManager lifetimeManager,
        ILogger<HumanConnectionRevalidationService> logger,
        TimeSpan interval)
    {
        _lifetimeManager = lifetimeManager;
        _logger = logger;
        _interval = interval > TimeSpan.Zero ? interval : DefaultRevalidationInterval;
    }

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        using var timer = new PeriodicTimer(_interval);
        try
        {
            while (await timer.WaitForNextTickAsync(stoppingToken))
            {
                if (_lifetimeManager.ActiveHumanConnectionCount == 0)
                    continue;

                try
                {
                    await _lifetimeManager.RevalidateActiveHumansAsync(stoppingToken);
                }
                catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
                {
                    break;
                }
                catch (Exception ex)
                {
                    _logger.LogWarning("Human idle connection revalidation failed ({ErrorType}).", ex.GetType().Name);
                }
            }
        }
        catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
        {
        }
    }
}
