using System.Data;
using System.Globalization;
using System.Security.Claims;
using System.Security.Cryptography;
using System.Text.Json;
using GamingCafe.Api.Data;
using GamingCafe.Api.Models;
using GamingCafe.Api.Services;
using GamingCafe.Shared.DTOs;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.Filters;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;
using Npgsql;

namespace GamingCafe.Api.Controllers;

internal sealed class SessionIdempotencyAttribute : TypeFilterAttribute
{
    public SessionIdempotencyAttribute(string operation) : base(typeof(SessionIdempotencyFilter)) =>
        Arguments = [operation];
}

internal sealed class SessionIdempotencyFilter(
    string operation,
    GamingCafeDbContext db,
    SessionPostCommitActions notifications,
    IOptions<JsonOptions> jsonOptions) : IAsyncActionFilter
{
    public async Task OnActionExecutionAsync(ActionExecutingContext context, ActionExecutionDelegate next)
    {
        if (!context.HttpContext.Request.Headers.TryGetValue("Idempotency-Key", out var keys))
        {
            await next();
            return;
        }

        if (keys.Count != 1 || keys[0] is not { } key || !IsValidKey(key))
        {
            context.Result = new BadRequestObjectResult(new
            {
                message = "Idempotency-Key must be a single value of 1 to 128 ASCII letters, digits, periods, underscores, or hyphens."
            });
            return;
        }

        if (!Guid.TryParse(context.HttpContext.User.FindFirstValue(ClaimTypes.NameIdentifier), out var caller) ||
            caller == Guid.Empty)
        {
            context.Result = new UnauthorizedResult();
            return;
        }

        if (!db.Database.IsNpgsql())
        {
            context.Result = new ObjectResult(new { message = "Durable session idempotency requires PostgreSQL." })
            {
                StatusCode = StatusCodes.Status503ServiceUnavailable
            };
            return;
        }

        var fingerprint = Fingerprint(operation, context.ActionArguments);
        if (db.AuthorizedBranchIds is { } branches)
        {
            // Keep the durable idempotency key but reject replay of a response recorded under a different scope.
            var scope = string.Join(",", branches.OrderBy(id => id));
            fingerprint = Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(
                System.Text.Encoding.UTF8.GetBytes(fingerprint + ":" + scope)));
        }
        var ct = context.HttpContext.RequestAborted;
        var records = db.Set<SessionOperation>();
        Task<SessionOperation?> FindAsync() => records.AsNoTracking().SingleOrDefaultAsync(
            row => row.CallerId == caller && row.Operation == operation && row.Key == key, ct);

        ActionExecutedContext? executed = null;
        SessionOperation? committed = null;
        try
        {
            await using var transaction = await db.Database.BeginTransactionAsync(IsolationLevel.ReadCommitted, ct);
            // Serialize the scoped key before executing any business writes. The primary key
            // remains the database invariant even for writers outside this request path.
            await DeviceWriteTransaction.LockAsync(db, $"session-operation:{caller:D}:{operation}:{key}", ct);
            var previous = await FindAsync();
            if (previous is not null)
            {
                context.Result = Replay(previous, fingerprint);
                return;
            }

            notifications.Begin();
            executed = await next();
            if (executed.Exception is not null || executed.Result is not OkObjectResult success)
                return;

            var record = new SessionOperation
            {
                CallerId = caller,
                Operation = operation,
                Key = key,
                Fingerprint = fingerprint,
                StatusCode = success.StatusCode ?? StatusCodes.Status200OK,
                ResponseBody = JsonSerializer.Serialize(success.Value, jsonOptions.Value.JsonSerializerOptions),
                CreatedAtUtc = DateTime.UtcNow
            };
            records.Add(record);
            await db.SaveChangesAsync(ct);
            await transaction.CommitAsync(ct);
            committed = record;
        }
        catch (DbUpdateException ex) when (ex.InnerException is PostgresException
        {
            SqlState: PostgresErrorCodes.UniqueViolation,
            ConstraintName: "pk_session_operations"
        })
        {
            // The transaction has been disposed and rolled back before querying
            // the winning committed row, including when an action already ran.
            var winner = await FindAsync();
            if (winner is null)
                throw;
            if (executed is null)
                context.Result = Replay(winner, fingerprint);
            else
                executed.Result = Replay(winner, fingerprint);
        }
        finally
        {
            if (committed is null)
                notifications.Discard();
        }

        if (committed is not null)
        {
            executed!.Result = Replay(committed, fingerprint);
            await notifications.RunAsync();
        }
    }

    internal static bool IsValidKey(string key) =>
        key.Length is >= 1 and <= 128 && key.All(c => char.IsAsciiLetterOrDigit(c) || c is '.' or '_' or '-');

    internal static string Fingerprint(string operation, IDictionary<string, object?> arguments)
    {
        // Use bound values and stable field order rather than transport JSON bytes.
        // Normalize decimal scale so numeric representations such as 1 and 1.00 match.
        static string? DecimalValue(decimal? value) => value?.ToString("G29", CultureInfo.InvariantCulture);

        object inputs = operation switch
        {
            "start" when arguments["request"] is StartSessionRequestDto request => new
            {
                request.StationId, request.DeviceId, request.CustomerId, request.CustomerName, request.CustomerPhone,
                request.PricingType, request.PackageId, request.DurationMinutes,
                DiscountAmount = DecimalValue(request.DiscountAmount), request.PaymentMethod, request.Notes
            },
            "extend" when arguments["request"] is ExtendSessionRequestDto request => new
            {
                Id = arguments["id"], request.AdditionalMinutes, CustomPrice = DecimalValue(request.CustomPrice),
                request.PaymentMethod, request.Notes
            },
            "end" or "cancel" => new
            {
                Id = arguments["id"],
                Reason = arguments.TryGetValue("reason", out var reason) ? reason :
                    operation == "end" ? "ADMIN_ENDED" : "ADMIN_CANCELLED"
            },
            "pause" or "resume" => new { Id = arguments["id"] },
            _ => throw new InvalidOperationException("Unknown session idempotency operation.")
        };

        return Convert.ToHexString(SHA256.HashData(JsonSerializer.SerializeToUtf8Bytes(inputs)));
    }

    private static IActionResult Replay(SessionOperation record, string fingerprint) =>
        record.Fingerprint == fingerprint
            ? new ContentResult
            {
                StatusCode = record.StatusCode,
                ContentType = "application/json; charset=utf-8",
                Content = record.ResponseBody
            }
            : new ConflictObjectResult(new { message = "The Idempotency-Key was already used for different session operation inputs." });
}
