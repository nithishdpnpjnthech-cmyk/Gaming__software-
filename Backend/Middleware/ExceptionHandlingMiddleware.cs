using System;
using System.Collections.Generic;
using System.Net;
using System.Text.Json;
using System.Threading.Tasks;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.Logging;
using Npgsql;

namespace GamingCafe.Api.Middleware;

public class ExceptionHandlingMiddleware
{
    private static readonly Dictionary<Type, string> ExceptionTypes = new()
    {
        [typeof(InvalidOperationException)] = nameof(InvalidOperationException),
        [typeof(TimeoutException)] = nameof(TimeoutException),
        [typeof(OperationCanceledException)] = nameof(OperationCanceledException),
        [typeof(TaskCanceledException)] = nameof(TaskCanceledException),
        [typeof(NpgsqlException)] = nameof(NpgsqlException),
        [typeof(PostgresException)] = nameof(PostgresException)
    };

    private static readonly string[] RequestMethods =
    [
        HttpMethods.Connect, HttpMethods.Delete, HttpMethods.Get, HttpMethods.Head, HttpMethods.Options,
        HttpMethods.Patch, HttpMethods.Post, HttpMethods.Put, HttpMethods.Query, HttpMethods.Trace
    ];

    private readonly RequestDelegate _next;
    private readonly ILogger<ExceptionHandlingMiddleware> _logger;

    public ExceptionHandlingMiddleware(RequestDelegate next, ILogger<ExceptionHandlingMiddleware> logger)
    {
        _next = next;
        _logger = logger;
    }

    public async Task InvokeAsync(HttpContext context)
    {
        try
        {
            await _next(context);
        }
        catch (GamingCafe.Api.Services.BranchAccessException ex)
        {
            _logger.LogWarning("Branch access denied: {Message}", ex.Message);
            context.Response.ContentType = "application/json";
            context.Response.StatusCode = ex.StatusCode;
            await context.Response.WriteAsync(JsonSerializer.Serialize(new
            {
                status = ex.StatusCode,
                message = ex.Message
            }));
        }
        catch (Exception ex)
        {
            var correlationId = Guid.NewGuid();
            const int statusCode = (int)HttpStatusCode.InternalServerError;
            var exceptionType = ExceptionTypes.GetValueOrDefault(ex.GetType(), "Other");
            var method = Array.Find(RequestMethods,
                allowed => string.Equals(allowed, context.Request.Method, StringComparison.OrdinalIgnoreCase)) ?? "Other";

            _logger.LogError(
                "Unhandled exception occurred. CorrelationId: {CorrelationId}. " +
                "Operation: {Operation}, Category: {ExceptionCategory}, Type: {ExceptionType}, " +
                "Method: {HttpMethod}, Status: {StatusCode}",
                correlationId, "HttpRequest", "UnhandledException", exceptionType, method, statusCode);

            context.Response.ContentType = "application/json";
            context.Response.StatusCode = statusCode;

            var response = new
            {
                status = context.Response.StatusCode,
                message = "An unexpected internal server error occurred.",
                correlationId
            };

            await context.Response.WriteAsync(JsonSerializer.Serialize(response));
        }
    }
}
