using System;
using System.Threading.Tasks;
using GamingCafe.Api.Authentication;
using GamingCafe.Api.Data;
using Microsoft.AspNetCore.SignalR;
using Microsoft.Extensions.DependencyInjection;

namespace GamingCafe.Api.Hubs;

public sealed class HumanAccessHubFilter : IHubFilter
{
    public async Task OnConnectedAsync(HubLifetimeContext context, Func<HubLifetimeContext, Task> next)
    {
        if (!DeviceEnrollment.IsDevice(context.Context.User))
        {
            await EnsureAuthorizedAsync(context.Context, context.ServiceProvider);
        }

        await next(context);
    }

    public async ValueTask<object?> InvokeMethodAsync(
        HubInvocationContext invocation,
        Func<HubInvocationContext, ValueTask<object?>> next)
    {
        if (!DeviceEnrollment.IsDevice(invocation.Context.User))
        {
            await EnsureAuthorizedAsync(invocation.Context, invocation.ServiceProvider);
        }

        return await next(invocation);
    }

    private static async Task EnsureAuthorizedAsync(HubCallerContext hubContext, IServiceProvider services)
    {
        var db = services.GetRequiredService<GamingCafeDbContext>();
        var result = await HumanAuthorization.AuthorizePrincipalAsync(db, hubContext.User, hubContext.ConnectionAborted);
        if (!result.Succeeded || result.Authority == null || !HumanAuthorization.HasDashboardRole(result.Authority.Roles))
        {
            services.GetService<HumanDashboardLifetimeManager>()?.Unregister(hubContext.ConnectionId);
            hubContext.Abort();
            throw new HubException("Human authorization is no longer valid.");
        }

        if (hubContext.User != null)
            HumanAuthorization.ApplyAuthoritativeClaims(hubContext.User, result.Authority);
    }
}
