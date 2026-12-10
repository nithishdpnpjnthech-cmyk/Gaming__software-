using System.Security.Claims;
using GamingCafe.Api.Interfaces;
using GamingCafe.Api.Models;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Authorization.Policy;

namespace GamingCafe.Api.Authentication;

// Record selected security denials without changing the framework's response.
public sealed class CommandAuthorizationAuditHandler(ILogger<CommandAuthorizationAuditHandler> logger)
    : IAuthorizationMiddlewareResultHandler
{
    private readonly AuthorizationMiddlewareResultHandler _default = new();

    public async Task HandleAsync(RequestDelegate next, HttpContext context, AuthorizationPolicy policy, PolicyAuthorizationResult result)
    {
        var path = context.Request.Path.Value?.TrimEnd('/') ?? string.Empty;
        if (result.Forbidden && context.User.Identity?.IsAuthenticated == true && HttpMethods.IsPost(context.Request.Method) &&
            (path.Equals("/api/devices/commands/dispatch", StringComparison.OrdinalIgnoreCase) ||
             path.Equals("/api/devices/commands/dispatch-bulk", StringComparison.OrdinalIgnoreCase)))
        {
            try
            {
                var claim = context.User.FindFirstValue(ClaimTypes.NameIdentifier) ?? context.User.FindFirstValue("sub");
                var actor = Guid.TryParse(claim, out var id) ? id.ToString() : "unknown";
                var repository = context.RequestServices.GetRequiredService<ILogRepository>();
                await repository.AddSecurityEventAsync(new SecurityEvent { EventType = "COMMAND_DISPATCH_DENIED", Outcome = "DENIED",
                    Details = $"Authenticated actor {actor} was denied command dispatch." }, context.RequestAborted);
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                logger.LogError("Unable to record denied command dispatch ({ErrorType}).", ex.GetType().Name);
            }
        }
        var action = GetSecurityWrite(context.Request.Method, path);
        if (action == null || context.User.Identity?.IsAuthenticated != true)
        {
            await _default.HandleAsync(next, context, policy, result);
            return;
        }

        try
        {
            await _default.HandleAsync(next, context, policy, result);
        }
        catch (Exception) when (!context.RequestAborted.IsCancellationRequested)
        {
            await RecordSecurityWriteOutcomeAsync(context, action, StatusCodes.Status500InternalServerError);
            throw;
        }

        if (context.Response.StatusCode >= 400 && context.Response.StatusCode != StatusCodes.Status429TooManyRequests)
            await RecordSecurityWriteOutcomeAsync(context, action, context.Response.StatusCode);
    }

    private static string? GetSecurityWrite(string method, string path)
    {
        if ((HttpMethods.IsPost(method) || HttpMethods.IsPut(method)) &&
            (path.Equals("/api/users", StringComparison.OrdinalIgnoreCase) ||
             path.StartsWith("/api/users/", StringComparison.OrdinalIgnoreCase)))
            return "USER_ADMINISTRATION";

        if (HttpMethods.IsPut(method) && path.StartsWith("/api/settings/", StringComparison.OrdinalIgnoreCase))
            return "SYSTEM_SETTING_UPDATE";

        return null;
    }

    private async Task RecordSecurityWriteOutcomeAsync(HttpContext context, string action, int status)
    {
        try
        {
            // The request scope may still track changes from a rejected operation.
            await using var scope = context.RequestServices.CreateAsyncScope();
            var repository = scope.ServiceProvider.GetRequiredService<ILogRepository>();
            var actor = HumanAuthorization.TryReadClaimIdentity(context.User, out var userId, out _) ? $"human {userId}"
                : DeviceEnrollment.IsDevice(context.User) && Guid.TryParse(context.User.FindFirstValue("device_id"), out var deviceId)
                    ? $"device {deviceId}"
                    : "authenticated identity unavailable";
            var target = action == "SYSTEM_SETTING_UPDATE" ? "SystemSetting"
                : context.Request.RouteValues.TryGetValue("id", out var routeId) && Guid.TryParse(routeId as string, out var id)
                    ? $"User {id}" : "User";
            await repository.AddSecurityEventAsync(new SecurityEvent
            {
                EventType = action,
                Outcome = status is 401 or 403 ? "DENIED" : "FAILURE",
                Details = $"Actor: {actor}; target: {target}; HTTP status: {status}."
            }, context.RequestAborted);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            logger.LogError("Unable to record the security write outcome ({ErrorType}).", ex.GetType().Name);
        }
    }
}
