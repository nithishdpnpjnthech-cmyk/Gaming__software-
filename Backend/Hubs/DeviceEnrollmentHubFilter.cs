using System;
using System.Threading.Tasks;
using GamingCafe.Api.Authentication;
using GamingCafe.Api.Interfaces;
using Microsoft.AspNetCore.SignalR;
using Microsoft.Extensions.DependencyInjection;

namespace GamingCafe.Api.Hubs;

public sealed class DeviceEnrollmentHubFilter : IHubFilter
{
    public async ValueTask<object?> InvokeMethodAsync(
        HubInvocationContext invocation, Func<HubInvocationContext, ValueTask<object?>> next)
    {
        var context = invocation.Context;
        if (DeviceEnrollment.IsDevice(context.User) &&
            !await DeviceEnrollment.IsCurrentAsync(context.User,
                invocation.ServiceProvider.GetRequiredService<IDeviceRepository>(), context.ConnectionAborted))
        {
            context.Abort();
            throw new HubException("Device enrollment or credential is inactive.");
        }

        return await next(invocation);
    }
}
