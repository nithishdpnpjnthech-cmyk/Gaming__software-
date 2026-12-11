using System;
using System.Text;
using System.Linq;
using System.Security.Authentication;
using System.Threading.RateLimiting;
using System.Threading.Tasks;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Authentication.JwtBearer;
using Microsoft.AspNetCore.SignalR;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.Logging;
using Microsoft.AspNetCore.RateLimiting;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Hosting.WindowsServices;
using Microsoft.IdentityModel.Tokens;
using Npgsql;
using Serilog;
using GamingCafe.Api.Authentication;
using GamingCafe.Api.BackgroundServices;
using GamingCafe.Api.Data;
using GamingCafe.Api.Hubs;
using GamingCafe.Api.Hosting;
using GamingCafe.Api.Interfaces;
using GamingCafe.Api.Middleware;
using GamingCafe.Api.Repositories;
using GamingCafe.Api.Services;
using GamingCafe.Shared.Constants;
using Scalar.AspNetCore;
using Microsoft.OpenApi;
using Microsoft.AspNetCore.Authorization;

var runningAsWindowsService = OperatingSystem.IsWindows() && WindowsServiceHelpers.IsWindowsService();
var builder = WebApplication.CreateBuilder(new WebApplicationOptions
{
    Args = args,
    // Services otherwise inherit C:\Windows\System32 as their working directory.
    // Keep configuration, static Admin files and logs beside the installed binary.
    ContentRootPath = runningAsWindowsService ? AppContext.BaseDirectory : null
});
if (runningAsWindowsService)
    builder.Host.UseWindowsService();
builder.Configuration.AddJsonFile(
    System.IO.Path.Combine(builder.Environment.ContentRootPath, "appsettings.LanTls.json"),
    optional: true,
    reloadOnChange: false);

if (args.Contains("--provision-first-admin", StringComparer.Ordinal))
{
    if (!OperatingSystem.IsWindows() || Console.IsInputRedirected || Console.IsOutputRedirected ||
        !new System.Security.Principal.WindowsPrincipal(System.Security.Principal.WindowsIdentity.GetCurrent())
            .IsInRole(System.Security.Principal.WindowsBuiltInRole.Administrator))
        throw new UnauthorizedAccessException("First administrator setup requires an elevated interactive Windows console on the server.");
    var setupConnection = builder.Configuration.GetConnectionString("DefaultConnection");
    if (string.IsNullOrWhiteSpace(setupConnection) || new NpgsqlConnectionStringBuilder(setupConnection).SslMode != SslMode.VerifyFull)
        throw new InvalidOperationException("Provisioning requires a configured PostgreSQL connection with SSL Mode=VerifyFull.");
    Console.Write("Administrator username: ");
    var username = Console.ReadLine() ?? "";
    static string ReadSecret(string prompt)
    {
        Console.Write(prompt);
        var chars = new System.Collections.Generic.List<char>();
        ConsoleKeyInfo key;
        while ((key = Console.ReadKey(intercept: true)).Key != ConsoleKey.Enter)
        {
            if (key.Key == ConsoleKey.Backspace) { if (chars.Count > 0) chars.RemoveAt(chars.Count - 1); }
            else if (!char.IsControl(key.KeyChar)) chars.Add(key.KeyChar);
        }
        Console.WriteLine();
        return new string(chars.ToArray());
    }
    var password = ReadSecret("Password (at least 12 characters): ");
    if (password != ReadSecret("Confirm password: ")) throw new InvalidOperationException("Passwords do not match.");
    var options = new DbContextOptionsBuilder<GamingCafeDbContext>().UseNpgsql(setupConnection).Options;
    await using var setupDb = new GamingCafeDbContext(options);
    await FirstAdminProvisioner.ProvisionAsync(setupDb, true, username, password);
    Console.WriteLine("Initial administrator created. The setup command is now closed.");
    return;
}

if (builder.Environment.IsProduction())
{
    var endpoints = builder.Configuration.GetSection("Kestrel:Endpoints").GetChildren().ToArray();
    if ((!builder.Configuration.GetValue<bool>("LanTls:Enabled") && endpoints.Length == 0) || endpoints.Any(endpoint =>
        !Uri.TryCreate(endpoint["Url"], UriKind.Absolute, out var url) || url.Scheme != Uri.UriSchemeHttps))
        throw new InvalidOperationException("Production requires explicitly configured HTTPS-only Kestrel endpoints.");

    builder.WebHost.ConfigureKestrel(options =>
    {
        options.ConfigureHttpsDefaults(https =>
            https.SslProtocols = SslProtocols.Tls12 | SslProtocols.Tls13);
    });
}

// Request-start diagnostics include query strings. WebSocket bearer tokens may be in that query.
builder.Logging.AddFilter("Microsoft.AspNetCore.Hosting.Diagnostics", LogLevel.Warning);

// Configure Serilog
Log.Logger = new LoggerConfiguration()
    .ReadFrom.Configuration(builder.Configuration)
    .Enrich.FromLogContext()
    .WriteTo.Console()
    .MinimumLevel.Override("Microsoft.AspNetCore.Hosting.Diagnostics", Serilog.Events.LogEventLevel.Warning)
    .WriteTo.File("logs/server-.log", rollingInterval: RollingInterval.Day, retainedFileCountLimit: 30)
    .CreateLogger();

builder.Host.UseSerilog();

// Add Database Context
var useInMemory = builder.Configuration.GetValue<bool>("UseInMemoryDatabase");
if (builder.Environment.IsProduction() && useInMemory)
    throw new InvalidOperationException("Production requires PostgreSQL.");
var connectionString = builder.Configuration.GetConnectionString("DefaultConnection");
if (!useInMemory && string.IsNullOrWhiteSpace(connectionString))
{
    Console.Error.WriteLine("Database ConnectionStrings:DefaultConnection must be configured via User Secrets or Environment Variables.");
    Environment.ExitCode = 1;
    return;
}
if (!useInMemory)
{
    try
    {
        var databaseSettings = new NpgsqlConnectionStringBuilder(connectionString);
        DatabaseTargetGuard.ValidateApplicationConnection(databaseSettings);
        if (builder.Environment.IsProduction() && databaseSettings.SslMode != SslMode.VerifyFull)
            throw new InvalidOperationException("Production PostgreSQL connections require SSL Mode=VerifyFull.");
    }
    catch (ArgumentException)
    {
        throw new InvalidOperationException("PostgreSQL connection settings are invalid. Check ConnectionStrings:DefaultConnection.");
    }
}

builder.Services.AddDbContext<GamingCafeDbContext>(options =>
{
    if (useInMemory)
    {
        options.UseInMemoryDatabase("GamingCafeDb");
    }
    else
    {
        options.UseNpgsql(connectionString);
    }
});

// DI Registrations
builder.Services.AddHttpContextAccessor();
builder.Services.AddScoped<IBranchAccessService, BranchAccessService>();
builder.Services.AddScoped<IBranchManagementService, BranchManagementService>();
builder.Services.AddScoped<IUserRepository, UserRepository>();
builder.Services.AddSingleton<DeviceConnectionTracker>();
builder.Services.AddSingleton<AdminConnectionTracker>();
builder.Services.AddScoped<IDeviceRepository, DeviceRepository>();
builder.Services.AddScoped<ICommandRepository, CommandRepository>();
builder.Services.AddScoped<ILogRepository, LogRepository>();
builder.Services.AddScoped<ISystemSettingsRepository, SystemSettingsRepository>();
builder.Services.AddScoped<ISessionRepository, SessionRepository>();

builder.Services.AddSingleton<IJwtTokenService, JwtTokenService>();
builder.Services.AddScoped<IAuthService, AuthService>();
builder.Services.AddScoped<IDeviceService, DeviceService>();
builder.Services.AddSingleton<IWakeOnLanSender, UdpWakeOnLanSender>();
builder.Services.AddScoped<LayoutRepository>();
builder.Services.AddScoped<LayoutService>();
builder.Services.AddScoped<IDeviceCommandService, DeviceCommandService>();
builder.Services.AddScoped<IDashboardService, DashboardService>();
builder.Services.AddScoped<ITaxConfigurationProvider, TaxConfigurationProvider>();
builder.Services.AddScoped<IPricingEngine>(sp => new PricingEngine(
    sp.GetRequiredService<ISessionRepository>(), sp.GetRequiredService<ITaxConfigurationProvider>()));
builder.Services.AddScoped<PricingAdminService>();
builder.Services.AddScoped<IGamingSessionService, GamingSessionService>();
builder.Services.AddScoped<SessionPostCommitActions>();
builder.Services.AddScoped<BillingService>();
builder.Services.AddScoped<InvoiceFinalizationService>();
#if EXPERIMENTAL_MEMBERSHIP
builder.Services.AddScoped<WalletAndMembershipService>();
#endif
builder.Services.AddScoped<CustomerService>();
builder.Services.AddScoped<CashDrawerService>();
builder.Services.AddScoped<ExpenseService>();
builder.Services.AddScoped<OfferService>();
builder.Services.AddScoped<PosService>();
builder.Services.AddScoped<BookingService>();
builder.Services.AddScoped<GameLibraryService>();
builder.Services.AddScoped<TournamentService>();
builder.Services.AddScoped<ArenaActionsService>();
builder.Services.AddScoped<NotificationService>();
builder.Services.AddScoped<CustomerWalletService>();
builder.Services.AddScoped<ReceiptService>();
builder.Services.AddScoped<ReportingAndAnalyticsService>();
builder.Services.AddSingleton<LanCertificateService>();

// Hosted Services
builder.Services.AddScoped<DatabaseSchemaCompatibility>();
builder.Services.AddHostedService<DatabaseSchemaStartupGuard>();
builder.Services.AddHostedService<DeviceTimeoutBackgroundService>();
// On by default. Hosts that share one database (integration tests) switch it off so one host's timer
// cannot complete sessions another host is in the middle of exercising.
if (builder.Configuration.GetValue("BackgroundServices:SessionTimer:Enabled", true))
    builder.Services.AddHostedService<GamingCafe.Api.BackgroundServices.SessionTimerBackgroundService>();
builder.Services.AddHostedService<CommandLifecycleBackgroundService>();
// On by default; integration-test hosts share one database and turn it off (see TestHostDefaults).
if (builder.Configuration.GetValue("BackgroundServices:OperationalAlerts:Enabled", true))
    builder.Services.AddHostedService<GamingCafe.Api.BackgroundServices.OperationalAlertBackgroundService>();
builder.Services.AddSingleton<SessionCompletionLockDispatcher>();
builder.Services.AddHostedService<NotificationOutboxDispatcher>();

// SignalR Hardened for Production WSS
builder.Services.AddSingleton<AgentConnections>();
builder.Services.AddSingleton<HumanDashboardLifetimeManager>();
builder.Services.AddSingleton<HubLifetimeManager<AgentHub>>(sp =>
    sp.GetRequiredService<HumanDashboardLifetimeManager>());
builder.Services.AddHostedService<HumanConnectionRevalidationService>();
builder.Services.AddSignalR(options =>
{
    options.AddFilter<DeviceEnrollmentHubFilter>();
    options.AddFilter<HumanAccessHubFilter>();
    options.EnableDetailedErrors = builder.Environment.IsDevelopment();
    options.KeepAliveInterval = TimeSpan.FromSeconds(5);
    options.ClientTimeoutInterval = TimeSpan.FromSeconds(15);
    options.HandshakeTimeout = TimeSpan.FromSeconds(15);
    options.MaximumReceiveMessageSize = 64 * 1024; // 64 KB strictly bounded payload limit
    options.StreamBufferCapacity = 10;
});

// Configure JWT Authentication
var jwtSecret = builder.Configuration["Jwt:SecretKey"];
if (string.IsNullOrWhiteSpace(jwtSecret) || jwtSecret.Contains("ReplaceInProduction", StringComparison.OrdinalIgnoreCase))
{
    if (!useInMemory)
    {
        Console.Error.WriteLine("Jwt:SecretKey must be configured via User Secrets or Environment Variables.");
        Environment.ExitCode = 1;
        return;
    }
    jwtSecret = "GamingCafeTestOnlySecretKey_DoNotUseInProduction_32Bytes!";
    // JwtTokenService reads Jwt:SecretKey as well; share the in-memory fallback so the tokens it issues
    // (staff and device) validate against the bearer handler configured below.
    builder.Configuration["Jwt:SecretKey"] = jwtSecret;
}
if (builder.Environment.IsProduction() && Encoding.UTF8.GetByteCount(jwtSecret) < 32)
    throw new InvalidOperationException("Production JWT signing key must be at least 32 bytes.");
var jwtIssuer = builder.Configuration["Jwt:Issuer"] ?? "GamingCafeServer";
var jwtAudience = builder.Configuration["Jwt:Audience"] ?? "GamingCafeClients";
var key = Encoding.UTF8.GetBytes(jwtSecret);

builder.Services.AddAuthentication(options =>
{
    options.DefaultAuthenticateScheme = JwtBearerDefaults.AuthenticationScheme;
    options.DefaultChallengeScheme = JwtBearerDefaults.AuthenticationScheme;
})
.AddJwtBearer(options =>
{
    options.RequireHttpsMetadata = builder.Environment.IsProduction();
    options.SaveToken = true;
    options.TokenValidationParameters = new TokenValidationParameters
    {
        ValidateIssuerSigningKey = true,
        IssuerSigningKey = new SymmetricSecurityKey(key),
        ValidateIssuer = true,
        ValidIssuer = jwtIssuer,
        ValidateAudience = true,
        ValidAudience = jwtAudience,
        ClockSkew = TimeSpan.FromSeconds(30)
    };

    // Extract JWT from SignalR query string
    options.Events = new JwtBearerEvents
    {
        OnMessageReceived = context =>
        {
            var accessToken = context.Request.Query["access_token"];
            var path = context.HttpContext.Request.Path;
            if (!string.IsNullOrEmpty(accessToken) && path.StartsWithSegments("/hubs/agent"))
            {
                context.Token = accessToken;
            }
            return Task.CompletedTask;
        },
        OnTokenValidated = async context =>
        {
            var principal = context.Principal;
            if (DeviceEnrollment.IsDevice(principal) &&
                !await DeviceEnrollment.IsCurrentAsync(principal,
                    context.HttpContext.RequestServices.GetRequiredService<IDeviceRepository>(),
                    context.HttpContext.RequestAborted))
            {
                context.HttpContext.Items[typeof(DeviceEnrollment)] = true;
                context.Fail("Device enrollment or credential is inactive.");
                return;
            }
            if (principal == null || (principal.FindFirst("token_type")?.Value != "device" &&
                !principal.IsInRole("Device")))
            {
                var authDb = context.HttpContext.RequestServices.GetRequiredService<GamingCafeDbContext>();
                var validation = await HumanAuthorization.AuthorizePrincipalAsync(
                    authDb, principal, context.HttpContext.RequestAborted);
                if (!validation.Succeeded || validation.Authority == null)
                {
                    context.Fail(validation.FailureReason ?? "Human token is no longer valid.");
                    return;
                }

                HumanAuthorization.ApplyAuthoritativeClaims(principal!, validation.Authority);

                var tokenUserId = validation.Authority.UserId;
                var tokenState = await authDb.Users.AsNoTracking()
                    .Where(u => u.Id == tokenUserId)
                    .Select(u => new { u.TokenVersion })
                    .FirstOrDefaultAsync(context.HttpContext.RequestAborted);
                if (tokenState == null ||
                    !int.TryParse(principal!.FindFirst("token_version")?.Value, System.Globalization.NumberStyles.None, System.Globalization.CultureInfo.InvariantCulture, out var tokenVersion) ||
                    tokenVersion != tokenState.TokenVersion)
                {
                    context.Fail("Access token has been revoked.");
                    return;
                }
                return;
            }

            var thumbprint = principal.FindFirst("thumbprint")?.Value;
            if (!principal.IsInRole("Device") || !Guid.TryParse(principal.FindFirst("device_id")?.Value, out var deviceId) ||
                thumbprint is not { Length: 64 })
            {
                context.Fail("Invalid device identity.");
                return;
            }

            var db = context.HttpContext.RequestServices.GetRequiredService<GamingCafeDbContext>();
            var now = DateTime.UtcNow;
            if (!await db.DeviceCredentials.AnyAsync(c => c.DeviceId == deviceId &&
                c.Device != null && c.Device.RegistrationStatus == RegistrationStatuses.Approved &&
                c.CertificateThumbprint == thumbprint && c.CredentialStatus == CredentialStatuses.Active &&
                (c.ExpiresAt == null || c.ExpiresAt > now), context.HttpContext.RequestAborted))
                context.Fail("Device credential is unavailable.");
        }
    };
});

builder.Services.AddAuthorization(options =>
{
    options.AddPolicy("RequireAdminRole", policy => policy.RequireRole("SUPER_ADMIN", "ADMIN"));
    options.AddPolicy("RequireDeviceRole", policy => policy.RequireRole("Device"));
});
builder.Services.AddSingleton<Microsoft.AspNetCore.Authorization.IAuthorizationMiddlewareResultHandler, CommandAuthorizationAuditHandler>();

// CORS (Restricted to configured Admin Dashboard origins)
var allowedOrigins = builder.Configuration.GetSection("AllowedCorsOrigins").Get<string[]>()
    ?? Array.Empty<string>();
if (builder.Environment.IsProduction() && allowedOrigins.Any(origin =>
    !Uri.TryCreate(origin, UriKind.Absolute, out var uri) || uri.Scheme != Uri.UriSchemeHttps))
    throw new InvalidOperationException("Production CORS origins must use HTTPS.");

builder.Services.AddCors(options =>
{
    options.AddPolicy("AdminDashboardPolicy", policy =>
    {
        policy.WithOrigins(allowedOrigins)
              .AllowAnyHeader()
              .AllowAnyMethod()
              .WithExposedHeaders("X-Total-Count")
              .AllowCredentials();
    });
});

// Rate Limiting for Auth & Enrollment Endpoints
builder.Services.AddRateLimiter(options =>
{
    options.RejectionStatusCode = 429;
    options.AddPolicy("AuthPolicy", context => RateLimitPartition.GetFixedWindowLimiter(
        context.Connection.RemoteIpAddress?.ToString() ?? "unknown", _ => new FixedWindowRateLimiterOptions
    {
        Window = TimeSpan.FromMinutes(1),
        PermitLimit = 30,
        QueueLimit = 0
    }));
});

if (builder.Configuration["DataProtection:KeyRingPath"] is { Length: > 0 } keyRingPath)
{
    if (!OperatingSystem.IsWindows() || !System.IO.Path.IsPathFullyQualified(keyRingPath))
        throw new InvalidOperationException("Configure an absolute Windows Data Protection key ring path for DPAPI protection.");

    var directory = System.IO.Directory.CreateDirectory(keyRingPath);
    builder.Services.AddDataProtection().PersistKeysToFileSystem(directory).ProtectKeysWithDpapi();
}

builder.Services.AddControllers()
    .AddJsonOptions(o => o.JsonSerializerOptions.ReferenceHandler = System.Text.Json.Serialization.ReferenceHandler.IgnoreCycles);
builder.Services.AddEndpointsApiExplorer();
builder.Services.AddOpenApi(options =>
{
    options.AddDocumentTransformer(
        async (document, context, cancellationToken) =>
    {
        var schemeProvider = context.ApplicationServices
            .GetRequiredService<IAuthenticationSchemeProvider>();

        var schemes = await schemeProvider.GetAllSchemesAsync();

        if (!schemes.Any(s => s.Name == JwtBearerDefaults.AuthenticationScheme))
        {
            return;
        }

        document.Components ??= new OpenApiComponents();

        document.Components.SecuritySchemes ??=
            new Dictionary<string, IOpenApiSecurityScheme>();

        document.Components.SecuritySchemes[JwtBearerDefaults.AuthenticationScheme] =
            new OpenApiSecurityScheme
            {
                Type = SecuritySchemeType.Http,
                Scheme = "bearer",
                BearerFormat = "JWT",
                Description = "Enter your JWT access token."
            };
    });

    options.AddOperationTransformer(
        (operation, context, cancellationToken) =>
    {
        var metadata = context.Description
            .ActionDescriptor.EndpointMetadata;

        var allowAnonymous = metadata
            .OfType<IAllowAnonymous>().Any();

        var requiresAuthorization = metadata
            .OfType<IAuthorizeData>().Any();

        if (!allowAnonymous && requiresAuthorization)
        {
            operation.Security ??= [];

            operation.Security.Add(
                new OpenApiSecurityRequirement
                {
                    [new OpenApiSecuritySchemeReference(
                        JwtBearerDefaults.AuthenticationScheme,
                        context.Document)] = []
                });
        }

        return Task.CompletedTask;
    });
});

try
{
    LanTls.Configure(builder);
}
catch (InvalidOperationException ex)
{
    Console.Error.WriteLine($"HTTPS startup configuration rejected: {ex.Message}");
    Environment.ExitCode = 1;
    return;
}
var app = builder.Build();

if (useInMemory)
{
    // Development-only: the in-memory database has no SQL seed, so mirror Scripts/Database/Seeds/02_seeds.sql
    // (roles, permissions, default admin). Production rejects in-memory mode at startup.
    using var scope = app.Services.CreateScope();
    InMemoryDevSeeder.Seed(scope.ServiceProvider.GetRequiredService<GamingCafeDbContext>());
}

app.UseMiddleware<ExceptionHandlingMiddleware>();

if (app.Environment.IsProduction())
{
    app.Use(async (context, next) =>
    {
        if (!context.Request.IsHttps)
        {
            context.Response.StatusCode = StatusCodes.Status400BadRequest;
            return;
        }
        await next();
    });
    app.UseHsts();
}

if (System.IO.Directory.Exists(app.Environment.WebRootPath))
{
    app.UseDefaultFiles();
    app.UseStaticFiles();
    app.MapFallback(async context =>
    {
        if (context.Request.Path.StartsWithSegments("/api") ||
            context.Request.Path.StartsWithSegments("/hubs") ||
            context.Request.Path.StartsWithSegments("/openapi") ||
            context.Request.Path.StartsWithSegments("/scalar"))
        {
            context.Response.StatusCode = StatusCodes.Status404NotFound;
            return;
        }

        context.Response.ContentType = "text/html; charset=utf-8";
        await context.Response.SendFileAsync(System.IO.Path.Combine(app.Environment.WebRootPath, "index.html"));
    });
}

if (app.Environment.IsDevelopment())
{
    app.MapOpenApi();
    app.MapScalarApiReference(options =>
    {
        options.WithTitle("Gaming Cafe Management API");
    });
    app.UseSwaggerUI(options => options.SwaggerEndpoint("/openapi/v1.json", "Gaming Cafe API v1"));
}

app.UseRouting();
app.UseCors("AdminDashboardPolicy");
app.UseRateLimiter();

app.UseAuthentication();
app.Use(async (context, next) =>
{
    if (context.Items.ContainsKey(typeof(DeviceEnrollment)))
    {
        await context.ChallengeAsync();
        return;
    }
    await next(context);
});
app.UseAuthorization();

app.MapControllers();
app.MapHub<AgentHub>("/hubs/agent", options => options.CloseOnAuthenticationExpiration = true);

// Keep the API root response for deployments without the packaged dashboard.
if (!System.IO.File.Exists(System.IO.Path.Combine(app.Environment.WebRootPath ?? "", "index.html")))
    app.MapGet("/", () => Results.Ok(new
{
    system = "Gaming Cafe Management System Backend",
    version = "1.0.0",
    status = "RUNNING",
    openapi = app.Environment.IsDevelopment() ? "/openapi/v1.json" : null
}));

try
{
    app.Run();
}
catch (IOException ex) when (ex.InnerException is Microsoft.AspNetCore.Connections.AddressInUseException)
{
    Console.Error.WriteLine("Kestrel could not bind the configured endpoint because its address and port are already in use.");
    Environment.ExitCode = 1;
}

// For integration testing WebApplicationFactory
public partial class Program { }
