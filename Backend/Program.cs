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
// Backend\.env (the content root's .env) is read automatically when this API is the running program: under VS Code and
// `dotnet run` that is Backend\.env, for the installed service the Server folder. Test hosts (WebApplicationFactory) do
// not pick up a developer's file; they and other tools opt in with GCMS_CONFIG_DIR.
var apiIsEntryProgram = string.Equals(System.Reflection.Assembly.GetEntryAssembly()?.GetName().Name, "GamingCafe.Api", StringComparison.Ordinal);
var gcmsConfigDirectory = Environment.GetEnvironmentVariable("GCMS_CONFIG_DIR");
string? environmentFromFile = null;
if (apiIsEntryProgram && string.IsNullOrWhiteSpace(gcmsConfigDirectory) &&
    string.IsNullOrWhiteSpace(Environment.GetEnvironmentVariable("ASPNETCORE_ENVIRONMENT")) &&
    string.IsNullOrWhiteSpace(Environment.GetEnvironmentVariable("DOTNET_ENVIRONMENT")))
    environmentFromFile = EnvironmentFiles.ReadEnvironmentName(runningAsWindowsService ? AppContext.BaseDirectory : System.IO.Directory.GetCurrentDirectory());
var builder = WebApplication.CreateBuilder(new WebApplicationOptions
{
    Args = args,
    // Services otherwise inherit C:\Windows\System32 as their working directory.
    // Keep configuration, static Admin files and logs beside the installed binary.
    ContentRootPath = runningAsWindowsService ? AppContext.BaseDirectory : null,
    EnvironmentName = environmentFromFile
});
if (runningAsWindowsService)
    builder.Host.UseWindowsService();
// Order (lowest to highest): appsettings*.json and user secrets < .env files < GCMS_* translations <
// appsettings.LanTls.json (protected certificate approval) < GCMS_TLS_MODE listener selection < environment < command line.
IDictionary<string, string?> environmentFileValues = new Dictionary<string, string?>(StringComparer.OrdinalIgnoreCase);
IReadOnlyList<string> environmentFileSources = [];
if (!string.IsNullOrWhiteSpace(gcmsConfigDirectory))
{
    environmentFileValues = EnvironmentFiles.Read(gcmsConfigDirectory, builder.Environment.EnvironmentName);
    environmentFileSources = [$"GCMS_CONFIG_DIR={gcmsConfigDirectory}"];
}
else if (apiIsEntryProgram)
{
    environmentFileValues = EnvironmentFiles.ReadComponent(builder.Environment.ContentRootPath, builder.Environment.EnvironmentName);
    environmentFileSources = EnvironmentFiles.LoadedFiles(builder.Environment.ContentRootPath, builder.Environment.EnvironmentName);
}
var gcmsTranslation = GcmsSettings.Translate(environmentFileValues, builder.Environment.EnvironmentName);
builder.Configuration.AddInMemoryCollection(environmentFileValues);
builder.Configuration.AddInMemoryCollection(gcmsTranslation.Settings);
// The certificate approval applies to the real server only; in-process test hosts never listen on the LAN.
if (apiIsEntryProgram)
    builder.Configuration.AddJsonFile(
        System.IO.Path.Combine(builder.Environment.ContentRootPath, "appsettings.LanTls.json"),
        optional: true,
        reloadOnChange: false);
// GCMS_TLS_MODE=DevelopmentCertificate (Development only) binds localhost with the .NET development certificate even if
// an approved LAN binding exists, so a Wi-Fi change never blocks local work and appsettings.LanTls.json need not be renamed.
builder.Configuration.AddInMemoryCollection(gcmsTranslation.TlsOverrides);
// The LAN TLS file is added after the default sources, so without this it would override environment variables and the
// command line. Local development could then not turn LAN TLS off (LanTls__Enabled=false or --LanTls:Enabled=false) and
// the API refused to start whenever the approved LAN IP was no longer on an adapter (Wi-Fi address changed). Re-adding
// the two sources restores the documented precedence: file < environment < command line.
builder.Configuration.AddEnvironmentVariables();
builder.Configuration.AddCommandLine(args);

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
builder.Services.AddSingleton<IClientUpdateCatalog, ClientUpdateCatalog>();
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
builder.Services.AddSingleton<SecretCodeHasher>();
builder.Services.AddScoped<CustomerAuthService>();
builder.Services.AddScoped<CustomerSessionService>();
builder.Services.AddScoped<SessionActivationReconciler>();
builder.Services.AddScoped<TimerSettingsService>();
builder.Services.AddScoped<FoodOrderService>();
builder.Services.AddHostedService<SessionActivationReconcilerService>();
builder.Services.AddScoped<DeviceEnrollmentService>();
// SMS for customer OTP (and later invoice links). Default None: sending fails clearly instead of pretending.
switch ((builder.Configuration["Sms:Provider"] ?? "None").Trim())
{
    case "Test":
        // Development-only: keeps messages in memory (and optionally a local file). Never an OTP bypass in production.
        if (!builder.Environment.IsDevelopment())
            throw new InvalidOperationException("Sms:Provider=Test is a development-only provider and is refused outside Development.");
        builder.Services.AddSingleton(new TestSmsSender(builder.Configuration["Sms:TestOutboxFile"]));
        builder.Services.AddSingleton<ISmsSender>(sp => sp.GetRequiredService<TestSmsSender>());
        break;
    case "Http":
        var smsUrl = builder.Configuration["Sms:Http:Url"];
        var smsKey = builder.Configuration["Sms:Http:ApiKey"];
        if (string.IsNullOrWhiteSpace(smsUrl) || !smsUrl.StartsWith("https://", StringComparison.OrdinalIgnoreCase) || string.IsNullOrWhiteSpace(smsKey))
            throw new InvalidOperationException("Sms:Provider=Http needs Sms:Http:Url (https) and Sms:Http:ApiKey (a secret: user-secrets or the service environment).");
        builder.Services.AddHttpClient("sms", c => c.Timeout = TimeSpan.FromSeconds(15));
        builder.Services.AddSingleton<ISmsSender>(sp => new HttpSmsSender(sp.GetRequiredService<IHttpClientFactory>().CreateClient("sms"),
            smsUrl, smsKey, builder.Configuration["Sms:Http:Sender"]));
        break;
    case "None":
        builder.Services.AddSingleton<ISmsSender, DisabledSmsSender>();
        break;
    default:
        throw new InvalidOperationException("Sms:Provider must be None, Http or Test.");
}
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
    // A signed-in gaming PC polls while unlocking, loads menu photos one by one and refreshes orders and the bill, so it
    // needs far more than the sign-in limit. Counted per station (not per address: several PCs can share one behind NAT).
    options.AddPolicy("StationPortalPolicy", context => RateLimitPartition.GetFixedWindowLimiter(
        context.User.FindFirst("device_id")?.Value ?? context.Connection.RemoteIpAddress?.ToString() ?? "unknown",
        _ => new FixedWindowRateLimiterOptions
        {
            Window = TimeSpan.FromMinutes(1),
            PermitLimit = 600,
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

// Times from callers are read as UTC (see UtcDateInput).
builder.Services.AddControllers(o => o.ModelBinderProviders.Insert(0, new GamingCafe.Api.Middleware.UtcDateTimeModelBinderProvider()))
    .AddJsonOptions(o =>
    {
        o.JsonSerializerOptions.ReferenceHandler = System.Text.Json.Serialization.ReferenceHandler.IgnoreCycles;
        o.JsonSerializerOptions.Converters.Add(new GamingCafe.Api.Middleware.UtcDateTimeJsonConverter());
    });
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
    GcmsSettings.ValidateAgainstApproval(builder.Configuration, gcmsTranslation.Host);
    LanTls.Configure(builder);
    // One line of configuration facts for diagnostics. Never values of secrets: only where a connection came from.
    var connectionSource = builder.Configuration is IConfigurationRoot configurationRoot
        ? configurationRoot.Providers.Reverse().FirstOrDefault(provider => provider.TryGet("ConnectionStrings:DefaultConnection", out _))?.ToString() ?? "none"
        : "unknown";
    Console.WriteLine($"GCMS configuration: environment {builder.Environment.EnvironmentName}; TLS mode {gcmsTranslation.Host.Mode ?? "(not set)"}; " +
        $"endpoint {gcmsTranslation.Host.Describe()}; files {(environmentFileSources.Count == 0 ? "none" : string.Join(", ", environmentFileSources))}; " +
        $"database {(builder.Configuration.GetValue<bool>("UseInMemoryDatabase") ? "in-memory (Development)" : "PostgreSQL, connection from " + connectionSource)}.");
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
// After authentication so that a policy can count per gaming PC; anonymous requests are still counted per address.
app.UseRateLimiter();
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
