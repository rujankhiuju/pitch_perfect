using System.Text;
using System.Threading.RateLimiting;
using Ims.Api;
using Ims.Api.Data;
using Ims.Api.Infrastructure;
using Ims.Api.Outbox;
using Ims.Modules.Accounting;
using Ims.Modules.Catalog;
using Ims.Modules.Identity;
using Ims.Modules.Inventory;
using Ims.Modules.Purchase;
using Ims.Modules.Reporting;
using Ims.Modules.Sales;
using Ims.Modules.Sync;
using Ims.Modules.Tax;
using Ims.Shared.Audit;
using Ims.Shared.Contracts;
using Ims.Shared.Errors;
using Ims.Shared.Events;
using Ims.Shared.Idempotency;
using Ims.Shared.Outbox;
using Ims.Shared.Security;
using Ims.Shared.Time;
using Microsoft.AspNetCore.Authentication.JwtBearer;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using Microsoft.IdentityModel.Tokens;
using Serilog;
using Serilog.Formatting.Compact;

var builder = WebApplication.CreateBuilder(args);

builder.Host.UseSerilog((context, services, loggerConfiguration) =>
{
    loggerConfiguration
        .ReadFrom.Configuration(context.Configuration)
        .ReadFrom.Services(services)
        .Enrich.FromLogContext()
        .Enrich.WithProperty("Application", "Ims.Api")
        .WriteTo.Console(new CompactJsonFormatter());
});

var configuredConnection = builder.Configuration.GetConnectionString("Default")
    ?? builder.Configuration["IMS_DB_CONNECTION"]
    ?? throw new InvalidOperationException("ConnectionStrings:Default is not configured.");
var connectionString = EnvironmentPlaceholders.Expand(configuredConnection)
    ?? throw new InvalidOperationException("ConnectionStrings:Default is not configured.");

builder.Services.AddDbContext<AppDbContext>((sp, options) =>
{
    options.UseNpgsql(connectionString, npgsql => npgsql.EnableRetryOnFailure(0))
        .AddInterceptors(sp.GetRequiredService<TenantContextInterceptor>());
});
builder.Services.AddScoped<DbContext>(sp => sp.GetRequiredService<AppDbContext>());

builder.Services.Configure<JwtOptions>(builder.Configuration.GetSection(JwtOptions.SectionName));
builder.Services.PostConfigure<JwtOptions>(options =>
    options.SigningKey = EnvironmentPlaceholders.Expand(options.SigningKey) ?? string.Empty);
builder.Services.Configure<Argon2Options>(builder.Configuration.GetSection("Argon2"));
builder.Services.Configure<OutboxOptions>(builder.Configuration.GetSection(OutboxOptions.SectionName));

var calendarPath = ResolveCalendarPath(builder.Configuration, builder.Environment);
builder.Services.AddSingleton<INepaliCalendar>(_ => new JsonNepaliCalendar(calendarPath));
builder.Services.AddSingleton<ITaxCalculator, VatTaxCalculator>();
builder.Services.AddSingleton<IClock, SystemClock>();

builder.Services.AddHttpContextAccessor();
builder.Services.AddScoped<ICurrentUser, HttpCurrentUser>();
builder.Services.AddScoped<TenantContext>(sp =>
{
    var user = sp.GetRequiredService<ICurrentUser>();
    return new TenantContext(user.OrgId, user.BranchId, user.UserId);
});
builder.Services.AddScoped<TenantContextInterceptor>();
builder.Services.AddScoped<IAuditContext, HttpAuditContext>();
builder.Services.AddScoped<ITenantContextSetter, DbTenantContextSetter>();
builder.Services.AddScoped<IDomainEventDispatcher, DomainEventDispatcher>();
builder.Services.AddScoped<IAuditWriter, AuditWriter>();
builder.Services.AddScoped<IIdempotencyService, IdempotencyService>();
builder.Services.AddScoped<IOutboxWriter, OutboxWriter>();

// Identity
builder.Services.AddScoped<IJwtTokenService, JwtTokenService>();
builder.Services.AddScoped<IPasswordHasher, Argon2PasswordHasher>();
builder.Services.AddScoped<StoreStateLoader>();
builder.Services.AddScoped<IStoreSettingsProvider, StoreSettingsProvider>();
builder.Services.AddScoped<BranchDirectory>();
builder.Services.AddScoped<IBranchDirectory>(sp => sp.GetRequiredService<BranchDirectory>());
builder.Services.AddScoped<SetupAndSettingsService>();
builder.Services.AddScoped<AuthService>();

// Catalog
builder.Services.AddScoped<CatalogService>();
builder.Services.AddScoped<ICatalogLookup>(sp => sp.GetRequiredService<CatalogService>());
builder.Services.AddScoped<ICatalogSyncSource>(sp => sp.GetRequiredService<CatalogService>());

// Inventory
builder.Services.AddScoped<InventoryService>();
builder.Services.AddScoped<IStockService>(sp => sp.GetRequiredService<InventoryService>());
builder.Services.AddScoped<IDefaultWarehouseProvisioner>(sp => sp.GetRequiredService<InventoryService>());
builder.Services.AddScoped<IInventorySyncSource>(sp => sp.GetRequiredService<InventoryService>());
builder.Services.AddScoped<InventoryAdjustmentService>();

// Sales
builder.Services.AddScoped<InvoiceNumberService>();
builder.Services.AddScoped<IInvoiceNumberService>(sp => sp.GetRequiredService<InvoiceNumberService>());
builder.Services.AddScoped<IInvoicePostingService, InvoicePostingService>();
builder.Services.AddScoped<IInvoiceChainVerifier, InvoiceChainVerifier>();
builder.Services.AddScoped<SalesQueryService>();

// Purchase
builder.Services.AddScoped<PurchaseService>();
builder.Services.AddScoped<IPurchaseBillService>(sp => sp.GetRequiredService<PurchaseService>());

// Accounting
builder.Services.AddScoped<AccountingService>();
builder.Services.AddScoped<IDomainEventHandler<InvoicePostedEvent>, InvoiceAccountingHandler>();
builder.Services.AddScoped<IDomainEventHandler<CreditNotePostedEvent>, CreditNoteAccountingHandler>();
builder.Services.AddScoped<IDomainEventHandler<PurchaseBillPostedEvent>, PurchaseBillAccountingHandler>();

// Sync, Reporting and outbox
builder.Services.AddScoped<SyncService>();
builder.Services.AddScoped<ReportingService>();
builder.Services.AddScoped<ICbmsClient, CbmsClient>();
builder.Services.AddScoped<IOutboxDispatcher, OutboxDispatcher>();
builder.Services.AddHostedService<OutboxWorker>();
builder.Services.AddHttpClient("cbms", client => { client.Timeout = TimeSpan.FromSeconds(15); });
builder.Services.AddDataProtection();
builder.Services.AddScoped<CbmsCredentialService>();
builder.Services.AddScoped<IReauthService, ReauthService>();

// Authentication
var jwtOptions = builder.Configuration.GetSection(JwtOptions.SectionName).Get<JwtOptions>() ?? new JwtOptions();
jwtOptions.SigningKey = EnvironmentPlaceholders.Expand(jwtOptions.SigningKey) ?? string.Empty;
if (string.IsNullOrWhiteSpace(jwtOptions.SigningKey) || Encoding.UTF8.GetByteCount(jwtOptions.SigningKey) < 32)
    throw new InvalidOperationException("Jwt:SigningKey must be configured with at least 32 bytes of entropy.");
var signingKey = new SymmetricSecurityKey(Encoding.UTF8.GetBytes(jwtOptions.SigningKey));

builder.Services.AddAuthentication(JwtBearerDefaults.AuthenticationScheme)
    .AddJwtBearer(options =>
    {
        options.MapInboundClaims = false;
        options.TokenValidationParameters = new TokenValidationParameters
        {
            ValidateIssuerSigningKey = true,
            IssuerSigningKey = signingKey,
            ValidateIssuer = true,
            ValidIssuer = jwtOptions.Issuer,
            ValidateAudience = true,
            ValidAudience = jwtOptions.Audience,
            ValidateLifetime = true,
            ClockSkew = TimeSpan.FromSeconds(30),
            NameClaimType = IdentityClaimTypes.FullName,
            RoleClaimType = IdentityClaimTypes.Role
        };
        options.Events = new JwtBearerEvents
        {
            OnTokenValidated = context =>
            {
                var tokenType = context.Principal?.FindFirst(IdentityClaimTypes.TokenType)?.Value;
                if (!string.Equals(tokenType, IdentityClaimTypes.TokenTypeAccess, StringComparison.Ordinal))
                    context.Fail("Only access tokens can authenticate API requests.");
                return Task.CompletedTask;
            },
            OnChallenge = async context =>
            {
                context.HandleResponse();
                if (context.Response.HasStarted) return;
                var problem = ProblemResponse.Create(context.HttpContext, StatusCodes.Status401Unauthorized,
                    ErrorCodes.Unauthenticated, "Authentication is required.", title: "Unauthorized");
                await ProblemResponse.WriteAsync(context.HttpContext, problem, context.HttpContext.RequestAborted);
            },
            OnForbidden = async context =>
            {
                if (context.Response.HasStarted) return;
                var problem = ProblemResponse.Create(context.HttpContext, StatusCodes.Status403Forbidden,
                    ErrorCodes.Forbidden, "You do not have permission to perform this action.", title: "Forbidden");
                await ProblemResponse.WriteAsync(context.HttpContext, problem, context.HttpContext.RequestAborted);
            }
        };
    });
builder.Services.AddAuthorization();

// Rate limiting: login/refresh, manager PIN and sync endpoints. Limits are configurable for tests/ops.
var loginPermitLimit = builder.Configuration.GetValue("RateLimiting:LoginPermitLimit", 10);
var pinPermitLimit = builder.Configuration.GetValue("RateLimiting:PinPermitLimit", 5);
var syncPermitLimit = builder.Configuration.GetValue("RateLimiting:SyncPermitLimit", 60);
builder.Services.AddRateLimiter(options =>
{
    options.RejectionStatusCode = StatusCodes.Status429TooManyRequests;
    options.OnRejected = async (context, token) =>
    {
        if (context.HttpContext.Response.HasStarted) return;
        var problem = ProblemResponse.Create(context.HttpContext, StatusCodes.Status429TooManyRequests,
            ErrorCodes.RateLimited, "Too many requests. Please try again later.", title: "Too many requests");
        await ProblemResponse.WriteAsync(context.HttpContext, problem, token);
    };
    options.AddPolicy("login", httpContext => RateLimitPartition.GetFixedWindowLimiter(
        partitionKey: "login:" + (httpContext.Connection.RemoteIpAddress?.ToString() ?? "unknown"),
        factory: _ => new FixedWindowRateLimiterOptions
        {
            PermitLimit = loginPermitLimit,
            Window = TimeSpan.FromMinutes(1),
            QueueLimit = 0,
            AutoReplenishment = true
        }));
    options.AddPolicy("pin", httpContext => RateLimitPartition.GetFixedWindowLimiter(
        partitionKey: "pin:" + (httpContext.User.FindFirst(System.IdentityModel.Tokens.Jwt.JwtRegisteredClaimNames.Sub)?.Value
            ?? httpContext.Connection.RemoteIpAddress?.ToString() ?? "unknown"),
        factory: _ => new FixedWindowRateLimiterOptions
        {
            PermitLimit = pinPermitLimit,
            Window = TimeSpan.FromMinutes(1),
            QueueLimit = 0,
            AutoReplenishment = true
        }));
    options.AddPolicy("sync", httpContext => RateLimitPartition.GetFixedWindowLimiter(
        partitionKey: "sync:" + (httpContext.User.FindFirst(System.IdentityModel.Tokens.Jwt.JwtRegisteredClaimNames.Sub)?.Value
            ?? httpContext.Connection.RemoteIpAddress?.ToString() ?? "unknown"),
        factory: _ => new FixedWindowRateLimiterOptions
        {
            PermitLimit = syncPermitLimit,
            Window = TimeSpan.FromMinutes(1),
            QueueLimit = 0,
            AutoReplenishment = true
        }));
});

// API behavior: RFC 7807 problem details for every error.
builder.Services.AddProblemDetails();
builder.Services.AddExceptionHandler<ProblemDetailsExceptionHandler>();
builder.Services.AddControllers().ConfigureApiBehaviorOptions(options =>
{
    options.InvalidModelStateResponseFactory = context =>
    {
        var problem = ProblemResponse.Create(context.HttpContext, StatusCodes.Status400BadRequest,
            ErrorCodes.ValidationFailed, "One or more validation errors occurred.", title: "Validation failed");
        problem.Extensions["errors"] = context.ModelState
            .Where(kv => kv.Value is { Errors.Count: > 0 })
            .ToDictionary(
                kv => kv.Key,
                kv => kv.Value!.Errors.Select(e => string.IsNullOrWhiteSpace(e.ErrorMessage) ? "Invalid value." : e.ErrorMessage).ToArray());
        return new ObjectResult(problem)
        {
            StatusCode = StatusCodes.Status400BadRequest,
            ContentTypes = { "application/problem+json" }
        };
    };
});

builder.Services.AddOpenApi();

var corsOrigins = builder.Configuration.GetSection("Cors:AllowedOrigins").Get<string[]>()
    ?? new[] { "http://localhost:5173" };
builder.Services.AddCors(options =>
{
    options.AddPolicy("web", policy =>
    {
        if (corsOrigins.Length == 0) return;
        policy.WithOrigins(corsOrigins).AllowAnyHeader().AllowAnyMethod();
    });
});

var app = builder.Build();

if (args.Contains("--bootstrap", StringComparer.OrdinalIgnoreCase)
    || string.Equals(Environment.GetEnvironmentVariable("IMS_BOOTSTRAP"), "1", StringComparison.Ordinal))
{
    await ApiBootstrapper.RunAsync(app.Services, builder.Configuration, app.Logger);
    return;
}

app.UseMiddleware<CorrelationIdMiddleware>();
app.UseSerilogRequestLogging(options =>
{
    options.MessageTemplate = "HTTP {RequestMethod} {RequestPath} responded {StatusCode} in {Elapsed:0.0000} ms";
});
app.UseExceptionHandler();
app.UseMiddleware<SecurityHeadersMiddleware>();
app.UseRouting();
app.UseCors("web");
app.UseRateLimiter();
app.UseAuthentication();
app.UseMiddleware<TenantTransactionMiddleware>();
app.UseAuthorization();

app.MapOpenApi();
app.MapControllers();

app.MapGet("/health", () => Results.Ok(new HealthStatus("ok", DateTimeOffset.UtcNow)))
    .AllowAnonymous()
    .WithName("Health")
    .WithTags("Health")
    .Produces<HealthStatus>(StatusCodes.Status200OK);

app.MapGet("/health/ready", async (AppDbContext db, ILogger<Program> logger, CancellationToken cancellationToken) =>
    {
        try
        {
            if (await db.Database.CanConnectAsync(cancellationToken))
                return Results.Ok(new ReadinessStatus("ready", "ok", DateTimeOffset.UtcNow));
            logger.LogWarning("Readiness check failed because the database connection is not available.");
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            logger.LogWarning(ex, "Readiness check failed while connecting to the database.");
        }

        return Results.Problem(
            statusCode: StatusCodes.Status503ServiceUnavailable,
            title: "Service unavailable",
            detail: "The database is not reachable.");
    })
    .AllowAnonymous()
    .WithName("HealthReady")
    .WithTags("Health")
    .Produces<ReadinessStatus>(StatusCodes.Status200OK)
    .ProducesProblem(StatusCodes.Status503ServiceUnavailable);

app.Run();

static string ResolveCalendarPath(IConfiguration configuration, IHostEnvironment environment)
{
    var configured = configuration["NepaliCalendar:CalendarPath"];
    if (!string.IsNullOrWhiteSpace(configured))
    {
        var candidate = Path.IsPathRooted(configured)
            ? configured
            : Path.GetFullPath(Path.Combine(environment.ContentRootPath, configured));
        if (File.Exists(candidate)) return candidate;
        throw new InvalidOperationException($"NepaliCalendar:CalendarPath '{configured}' does not exist.");
    }

    var outputCandidate = Path.Combine(AppContext.BaseDirectory, "Data", "bs-calendar.json");
    if (File.Exists(outputCandidate)) return outputCandidate;
    var contentCandidate = Path.Combine(environment.ContentRootPath, "Data", "bs-calendar.json");
    if (File.Exists(contentCandidate)) return contentCandidate;

    // When tests run from their own bin directory, walk up to locate the API's data file.
    var dir = new DirectoryInfo(AppContext.BaseDirectory);
    for (var i = 0; i < 8 && dir is not null; i++, dir = dir.Parent)
    {
        var probe = Path.Combine(dir.FullName, "src", "Api", "Data", "bs-calendar.json");
        if (File.Exists(probe)) return probe;
    }

    throw new InvalidOperationException("Data/bs-calendar.json was not found. Ensure it is copied to the API output directory.");
}

public partial class Program;

public sealed record HealthStatus(string Status, DateTimeOffset TimeUtc);

public sealed record ReadinessStatus(string Status, string Database, DateTimeOffset TimeUtc);
