using System.Collections.Concurrent;
using System.Globalization;
using System.Text.Json;
using System.Text.RegularExpressions;
using GamingCafe.Api.Middleware;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Authentication.JwtBearer;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.DependencyInjection;
using Serilog;
using Serilog.Core;
using Serilog.Events;
using Serilog.Extensions.Logging;
using Xunit.Abstractions;

namespace GamingCafe.Api.Tests;

[CollectionDefinition("Exception middleware console capture", DisableParallelization = true)]
public sealed class ExceptionMiddlewareConsoleCapture;

[Collection("Exception middleware console capture")]
public sealed class ExceptionHandlingMiddlewareLoggingTests(ITestOutputHelper output)
{
    private const string ErrorMessage = "An unexpected internal server error occurred.";

    [Fact]
    public async Task SensitiveInputsAreExcludedFromRawEventsAndOriginalOutputs()
    {
        string[] ids =
        [
            "Message", "Inner", "Nested", "Data", "CustomProperty", "AccessToken",
            "RefreshToken", "Authorization", "Password", "DatabaseCredential",
            "DeviceCredential", "EnrollmentSecret", "Query", "Path", "Body", "Method", "Trace"
        ];
        var markers = ids.ToDictionary(id => id, _ => CreateMarker());
        var exception = new SensitiveTestException(
            string.Join(" ", new[]
            {
                markers["Message"], markers["AccessToken"], markers["RefreshToken"],
                markers["Password"], markers["DatabaseCredential"], markers["DeviceCredential"],
                markers["EnrollmentSecret"]
            }),
            new InvalidOperationException(markers["Inner"], new Exception(markers["Nested"])),
            markers["CustomProperty"]);
        exception.Data["Diagnostic"] = markers["Data"];

        var context = CreateContext("CUSTOM-" + markers["Method"]);
        context.TraceIdentifier = markers["Trace"];
        context.Request.Path = "/sample/" + Uri.EscapeDataString(markers["Path"]);
        context.Request.QueryString = QueryString.Create("secret", markers["Query"]);
        context.Request.Headers.Authorization = "Bearer " + markers["Authorization"];
        using var requestBody = new MemoryStream(System.Text.Encoding.UTF8.GetBytes(markers["Body"]));
        context.Request.Body = requestBody;

        var directory = Directory.CreateTempSubdirectory("gcms-k04-f05-");
        var capture = new EventCapture();
        using var console = new StringWriter(CultureInfo.InvariantCulture);
        var originalConsole = Console.Out;
        try
        {
            Console.SetOut(console);
            using (var logger = new LoggerConfiguration()
                .WriteTo.Sink(capture)
                .WriteTo.Console()
                .WriteTo.File(Path.Combine(directory.FullName, "server-.log"), rollingInterval: RollingInterval.Day)
                .CreateLogger())
            {
                await InvokeAsync(_ => throw exception, context, logger);
            }

            var entry = Assert.Single(capture.Events);
            var file = Assert.Single(directory.GetFiles("server-*.log"));
            var response = await ReadResponseAsync(context);
            var rawException = entry.Exception;
            var exceptionText = rawException?.ToString() ?? string.Empty;
            var views = new Dictionary<string, string>
            {
                ["RawException"] = string.Join("\n", exceptionText, rawException?.Data["Diagnostic"],
                    (rawException as SensitiveTestException)?.Diagnostic),
                ["RawProperties"] = string.Join("\n", entry.Properties.Select(p => $"{p.Key}={p.Value}")),
                ["RenderedMessage"] = entry.RenderMessage(CultureInfo.InvariantCulture),
                ["Console"] = console.ToString(),
                ["RollingFile"] = await File.ReadAllTextAsync(file.FullName),
                ["HttpResponse"] = response
            };
            var matches = 0;
            foreach (var (view, content) in views)
            {
                var counts = markers.Select(marker => (marker.Key, Count: CountMatches(content, marker.Value)))
                    .Where(marker => marker.Count > 0).ToArray();
                matches += counts.Sum(marker => marker.Count);
                output.WriteLine($"{view}: {counts.Sum(marker => marker.Count)} occurrences"
                    + string.Concat(counts.Select(marker => $" {marker.Key}={marker.Count}")));
            }

            output.WriteLine($"Original exception reference retained: {ReferenceEquals(exception, rawException)}");
            output.WriteLine($"Message marker in raw exception: {CountMatches(exceptionText, markers["Message"]) > 0}");
            Assert.True(rawException is null && matches == 0,
                $"K04-F05: expected no exception object or sensitive matches. Exception present={rawException is not null}; occurrences={matches}.");
            var correlation = AssertErrorResponse(context, response);
            AssertDiagnostics(entry, correlation, "Other", "Other");
            Assert.True(console.ToString().Contains(correlation.ToString(), StringComparison.Ordinal));
            Assert.True(views["RollingFile"].Contains(correlation.ToString(), StringComparison.Ordinal));
        }
        finally
        {
            Console.SetOut(originalConsole);
            // The directory was created by this test and the logger has closed its file.
            foreach (var file in directory.GetFiles("server-*.log"))
                file.Delete();
            directory.Delete();
        }
    }

    [Theory]
    [InlineData("GET", "InvalidOperationException")]
    [InlineData("pOsT", "TimeoutException")]
    [InlineData("DELETE", "OperationCanceledException")]
    [InlineData("HEAD", "TaskCanceledException")]
    [InlineData("OPTIONS", "NpgsqlException")]
    [InlineData("PATCH", "PostgresException")]
    [InlineData("CUSTOM", "Other")]
    public async Task ErrorEventAndResponseUseAllowlistedDiagnostics(string method, string exceptionType)
    {
        var exception = exceptionType switch
        {
            "InvalidOperationException" => (Exception)new InvalidOperationException(),
            "TimeoutException" => new TimeoutException(),
            "OperationCanceledException" => new OperationCanceledException(),
            "TaskCanceledException" => new TaskCanceledException(),
            "NpgsqlException" => new Npgsql.NpgsqlException("Synthetic test exception"),
            "PostgresException" => new Npgsql.PostgresException("Synthetic test exception", "ERROR", "ERROR", "23505"),
            _ => new SensitiveTestException("Synthetic test exception", new Exception(), "Synthetic property")
        };
        var capture = new EventCapture();
        using var logger = new LoggerConfiguration().WriteTo.Sink(capture).CreateLogger();
        var context = CreateContext(method);
        await InvokeAsync(_ => throw exception, context, logger);
        var correlation = AssertErrorResponse(context, await ReadResponseAsync(context));
        AssertDiagnostics(Assert.Single(capture.Events), correlation, method == "CUSTOM" ? "Other" : method.ToUpperInvariant(),
            exceptionType);
    }

    [Theory]
    [InlineData(200)]
    [InlineData(401)]
    [InlineData(403)]
    public async Task OrdinaryResponsesPassThroughWithoutAnErrorEvent(int status)
    {
        var services = new ServiceCollection().AddLogging();
        services.AddAuthentication(JwtBearerDefaults.AuthenticationScheme).AddJwtBearer();
        using var provider = services.BuildServiceProvider();
        using var scope = provider.CreateScope();
        var capture = new EventCapture();
        using var logger = new LoggerConfiguration().WriteTo.Sink(capture).CreateLogger();
        var context = CreateContext(HttpMethods.Get);
        context.RequestServices = scope.ServiceProvider;

        await InvokeAsync(async current =>
        {
            if (status == 401)
                await current.ChallengeAsync();
            else if (status == 403)
                await current.ForbidAsync();
            else
                await current.Response.WriteAsync("success");
        }, context, logger);

        Assert.Equal(status, context.Response.StatusCode);
        Assert.Equal(status == 200 ? "success" : string.Empty, await ReadResponseAsync(context));
        if (status == 401)
            Assert.Equal("Bearer", context.Response.Headers.WWWAuthenticate.ToString());
        Assert.Empty(capture.Events);
    }

    [Fact]
    public async Task ConcurrentFailuresEmitOneIsolatedEventPerResponse()
    {
        var capture = new EventCapture();
        using var logger = new LoggerConfiguration().WriteTo.Sink(capture).CreateLogger();
        var release = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var markers = Enumerable.Range(0, 8).Select(_ => CreateMarker()).ToArray();
        var requests = markers.Select(async marker =>
        {
            var context = CreateContext(HttpMethods.Get);
            await InvokeAsync(async _ =>
            {
                await release.Task;
                throw new InvalidOperationException(marker);
            }, context, logger);
            var response = await ReadResponseAsync(context);
            Assert.True(markers.All(value => CountMatches(response, value) == 0));
            return AssertErrorResponse(context, response);
        }).ToArray();

        release.SetResult();
        var correlations = await Task.WhenAll(requests);
        Assert.Equal(markers.Length, correlations.Distinct().Count());
        Assert.Equal(markers.Length, capture.Events.Count);
        foreach (var correlation in correlations)
        {
            var entry = Assert.Single(capture.Events, e =>
                e.Properties.TryGetValue("CorrelationId", out var value) && value is ScalarValue { Value: Guid id }
                && id == correlation);
            AssertDiagnostics(entry, correlation, HttpMethods.Get, "InvalidOperationException");
            var text = entry.RenderMessage() + string.Join(" ", entry.Properties.Values);
            Assert.True(markers.All(value => CountMatches(text, value) == 0));
        }
    }

    private static async Task InvokeAsync(RequestDelegate next, HttpContext context, Logger logger)
    {
        using var factory = new SerilogLoggerFactory(logger);
        var middleware = new ExceptionHandlingMiddleware(next,
            Microsoft.Extensions.Logging.LoggerFactoryExtensions.CreateLogger<ExceptionHandlingMiddleware>(factory));
        await middleware.InvokeAsync(context);
    }

    private static DefaultHttpContext CreateContext(string method)
    {
        var context = new DefaultHttpContext();
        context.Request.Method = method;
        context.Response.Body = new MemoryStream();
        return context;
    }

    private static async Task<string> ReadResponseAsync(HttpContext context)
    {
        context.Response.Body.Position = 0;
        using var reader = new StreamReader(context.Response.Body);
        return await reader.ReadToEndAsync();
    }

    private static Guid AssertErrorResponse(HttpContext context, string response)
    {
        Assert.Equal(500, context.Response.StatusCode);
        Assert.Equal("application/json", context.Response.ContentType);
        using var json = JsonDocument.Parse(response);
        var body = json.RootElement;
        Assert.Equal(3, body.EnumerateObject().Count());
        Assert.Equal(500, body.GetProperty("status").GetInt32());
        Assert.True(body.GetProperty("message").GetString() == ErrorMessage, "Unexpected error response message.");
        var correlation = body.GetProperty("correlationId").GetGuid();
        Assert.NotEqual(Guid.Empty, correlation);
        return correlation;
    }

    private static void AssertDiagnostics(LogEvent entry, Guid correlation, string method, string type)
    {
        Assert.True(entry.Exception is null, "The event must omit the exception object.");
        Assert.Equal(LogEventLevel.Error, entry.Level);
        Assert.Equal(7, entry.Properties.Count);
        AssertProperty(entry, "SourceContext", typeof(ExceptionHandlingMiddleware).FullName!);
        AssertProperty(entry, "Operation", "HttpRequest");
        AssertProperty(entry, "ExceptionCategory", "UnhandledException");
        AssertProperty(entry, "ExceptionType", type);
        AssertProperty(entry, "HttpMethod", method);
        AssertProperty(entry, "StatusCode", 500);
        AssertProperty(entry, "CorrelationId", correlation);
        Assert.True(entry.Timestamp.UtcDateTime <= DateTime.UtcNow);
    }

    private static void AssertProperty(LogEvent entry, string name, object expected)
    {
        Assert.True(entry.Properties.TryGetValue(name, out var property)
            && property is ScalarValue scalar && Equals(expected, scalar.Value), $"Unexpected property {name}.");
    }

    private static string CreateMarker() => $"gcms-{Guid.NewGuid():N}- /+\"";

    private static int CountMatches(string text, string marker)
    {
        var forms = new[]
        {
            marker, Uri.EscapeDataString(marker), System.Net.WebUtility.UrlEncode(marker),
            JsonEncodedText.Encode(marker).ToString(), JsonEncodedText.Encode(marker,
                System.Text.Encodings.Web.JavaScriptEncoder.UnsafeRelaxedJsonEscaping).ToString()
        };
        return Regex.Matches(text, string.Join("|", forms.Distinct().OrderByDescending(form => form.Length)
            .Select(Regex.Escape)), RegexOptions.CultureInvariant).Count;
    }

    private sealed class EventCapture : ILogEventSink
    {
        public ConcurrentQueue<LogEvent> Events { get; } = new();
        public void Emit(LogEvent logEvent) => Events.Enqueue(logEvent);
    }

    private sealed class SensitiveTestException(string message, Exception inner, string diagnostic)
        : InvalidOperationException(message, inner)
    {
        public string Diagnostic { get; } = diagnostic;
    }
}
