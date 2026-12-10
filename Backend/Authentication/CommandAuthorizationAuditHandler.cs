using System.Security.Claims;
using GamingCafe.Api.Interfaces;
using GamingCafe.Api.Models;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Authorization.Policy;

namespace GamingCafe.Api.Authentication;

// Record authenticated role denials without changing the framework's response.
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
        await _default.HandleAsync(next, context, policy, result);
    }
}
