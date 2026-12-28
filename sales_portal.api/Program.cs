using System.Security.Claims;
using System.Text;
using System.Text.Json.Serialization;
using System.Threading.RateLimiting;
using DotNetEnv;
using Microsoft.AspNetCore.Authentication.JwtBearer;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.RateLimiting;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;
using Microsoft.IdentityModel.Tokens;
using sales_portal.api.Audit;
using sales_portal.api.Authorization;
using sales_portal.api.Jobs;
using sales_portal.api.Middleware;
using sales_portal.api.Notifications;
using sales_portal.core.Chat;
using sales_portal.core.Caching;
using sales_portal.core.Audit;
using sales_portal.core.Configuration;
using sales_portal.core.IService;
using sales_portal.core.Jobs;
using sales_portal.core.Jobs.Handlers;
using sales_portal.core.Live;
using sales_portal.core.Notifications;
using sales_portal.core.Services;
using sales_portal.domain.Interfaces;
using sales_portal.infrastructure;
using sales_portal.infrastructure.Chat;
using sales_portal.infrastructure.Contexts;
using sales_portal.infrastructure.Jobs;

Env.TraversePath().Load();

var builder = WebApplication.CreateBuilder(args);

// Add services to the container.
builder.Services
    .AddControllers(options => options.Filters.Add<AuditActionFilter>())
    .AddJsonOptions(options =>
    {
        options.JsonSerializerOptions.Converters.Add(new JsonStringEnumConverter());
        options.JsonSerializerOptions.PropertyNameCaseInsensitive = true;
    })
    .ConfigureApiBehaviorOptions(options =>
    {
        // Model-binding failures (e.g. an invalid GUID) get the same ProblemDetails shape as
        // other errors, with a readable `detail` the frontend can show as-is.
        options.InvalidModelStateResponseFactory = context =>
        {
            var messages = context.ModelState
                .Where(entry => entry.Value is { Errors.Count: > 0 })
                .SelectMany(entry => entry.Value!.Errors.Select(error =>
                {
                    var text = string.IsNullOrWhiteSpace(error.ErrorMessage)
                        ? error.Exception?.Message ?? "The value is not valid."
                        : error.ErrorMessage;

                    // System.Text.Json appends "Path: $.field | LineNumber: ..." to its messages.
                    var pathIndex = text.IndexOf(" Path: ", StringComparison.Ordinal);
                    if (pathIndex >= 0)
                    {
                        text = text[..pathIndex];
                    }

                    var field = entry.Key.TrimStart('$', '.');
                    return string.IsNullOrEmpty(field) ? text : $"{field}: {text}";
                }))
                .ToList();

            var detail = messages.Count > 0 ? string.Join(" ", messages) : "The request is not valid.";
            var problem = new ValidationProblemDetails(context.ModelState)
            {
                Status = StatusCodes.Status400BadRequest,
                Title = "One or more validation errors occurred.",
                Type = "https://httpstatuses.io/400",
                Detail = detail
            };
            problem.Extensions["message"] = detail;

            return new ObjectResult(problem)
            {
                StatusCode = StatusCodes.Status400BadRequest,
                ContentTypes = { "application/problem+json" }
            };
        };
    });

builder.Services.AddScoped(typeof(IRepository<>), typeof(Repository<>));
builder.Services.AddScoped<IDocumentSequenceStore, DocumentSequenceStore>();

// Reference data (customers, materials, catalog) is read on every offer and rarely written.
builder.Services.AddMemoryCache();

// Tells connected browsers that data changed (see EventsController). The cache announces what it
// invalidates, so it needs the broadcaster.
builder.Services.AddSingleton<IChangeBroadcaster, ChangeBroadcaster>();
builder.Services.AddSingleton<IReferenceDataCache, ReferenceDataCache>();
builder.Services.AddSingleton<INotificationBroadcaster, NotificationBroadcaster>();
builder.Services.AddSingleton<NotificationAnnouncer>();
builder.Services.AddSingleton<LatencyHistory>();
builder.Services.AddSingleton<NotificationPublisher>();
builder.Services.AddSingleton<QueuedNotificationPublisher>();
builder.Services.AddSingleton<INotificationPublisher>(services =>
    services.GetRequiredService<QueuedNotificationPublisher>());
builder.Services.AddSingleton<sales_portal.api.Live.ILiveListenerStatus, sales_portal.api.Live.LiveListenerStatus>();
builder.Services.AddHostedService<sales_portal.api.Live.PortalChangeNotificationService>();
builder.Services.AddHostedService<sales_portal.api.Notifications.PortalEventNotificationService>();
builder.Services.AddHostedService<sales_portal.api.Notifications.NotificationPublishWorker>();
builder.Services.AddHostedService<sales_portal.api.Notifications.NotificationRetentionService>();

builder.Services.AddScoped<IAuditContext, AuditContext>();
builder.Services.AddSingleton<QueuedAuditWriter>();
builder.Services.AddSingleton<IAuditWriter>(services => services.GetRequiredService<QueuedAuditWriter>());
builder.Services.AddSingleton<IAuditStatus>(services => services.GetRequiredService<QueuedAuditWriter>());
builder.Services.AddHostedService<AuditWriteWorker>();
builder.Services.AddHostedService<AuditRetentionService>();

// The actor behind a write; absent outside an authenticated HTTP request.
builder.Services.AddHttpContextAccessor();
builder.Services.AddScoped<ICurrentActor, CurrentActor>();

builder.Services.AddScoped<INotificationService, NotificationService>();
builder.Services.AddScoped<IAuthService, AuthService>();
builder.Services.AddScoped<ICatalogService, CatalogService>();
builder.Services.AddScoped<ICustomerService, CustomerService>();
builder.Services.AddScoped<IMaterialService, MaterialService>();
builder.Services.AddScoped<IBankAccountService, BankAccountService>();
builder.Services.AddScoped<ISettingsService, SettingsService>();
builder.Services.AddScoped<IOfferCalculator, OfferCalculator>();
builder.Services.AddScoped<IOfferDocumentBuilder, OfferDocumentBuilder>();
builder.Services.AddScoped<IOfferService, OfferService>();
builder.Services.AddScoped<IReviewService, ReviewService>();
builder.Services.AddScoped<IImportService, ImportService>();
builder.Services.AddScoped<IUserService, UserService>();
builder.Services.AddScoped<IChatService, ChatService>();
builder.Services.AddScoped<IChatStore, PostgresChatStore>();
builder.Services.AddSingleton<IChatPresenceTracker, ChatPresenceTracker>();
builder.Services.AddSignalR();
builder.Services.AddSingleton<IChatNotifier, sales_portal.api.Chat.ChatNotifier>();
builder.Services.AddHostedService<sales_portal.api.Chat.ChatPresenceBroadcaster>();

builder.Services
    .AddOptions<ChatStorageOptions>()
    .Bind(builder.Configuration.GetSection(ChatStorageOptions.SectionName))
    .PostConfigure(options => options.StoragePath =
        ChatStorageOptions.ResolvePath(options.StoragePath, builder.Environment.ContentRootPath));
builder.Services.AddSingleton<IChatFileStore, LocalDiskChatFileStore>();
builder.Services.AddScoped<IChatAttachmentService, ChatAttachmentService>();
builder.Services.AddScoped<IAnnouncementStore, AnnouncementStore>();
builder.Services.AddScoped<IAnnouncementService, AnnouncementService>();
builder.Services.AddScoped<IChatStorageService, ChatStorageService>();
builder.Services.AddHostedService<sales_portal.api.Chat.ChatAttachmentCleanupService>();
builder.Services.AddHostedService<sales_portal.api.Chat.ChatPurgeWorker>();

// Durable background jobs: Postgres is the queue, one recovery loop and a bounded worker pool.
builder.Services
    .AddOptions<JobOptions>()
    .Bind(builder.Configuration.GetSection(JobOptions.SectionName));
builder.Services.AddSingleton<ExportFileStore>();
builder.Services.AddScoped<IJobStore, BackgroundJobStore>();
builder.Services.AddScoped<IJobService, JobService>();
builder.Services.AddScoped<IJobHandler, ImportCommitJobHandler>();
builder.Services.AddScoped<IJobHandler, sales_portal.infrastructure.Jobs.Handlers.AuditExportJobHandler>();
builder.Services.AddScoped<JobHandlerRegistry>();
builder.Services.AddHostedService<BackgroundJobWorker>();
builder.Services.AddHostedService<JobRetentionService>();

builder.Services.AddDbContext<AppDbContext>(options =>
    options.UseNpgsql(
        builder.Configuration.GetConnectionString("Default")
        ?? Environment.GetEnvironmentVariable("DB_CONNECTION_STRING"),
        npgsqlOptions => npgsqlOptions.MigrationsAssembly("sales_portal.infrastructure"))
    .UseSnakeCaseNamingConvention());

// JWT settings are bound through the Options pattern. The secret must come from
// configuration (Jwt:Secret) or the legacy JWT_SECRET environment variable; there is
// deliberately no fallback value so a missing secret fails startup instead of silently
// signing tokens with a well-known key.
builder.Services
    .AddOptions<JwtOptions>()
    .Bind(builder.Configuration.GetSection(JwtOptions.SectionName))
    .PostConfigure(options =>
    {
        options.Secret = FirstNonEmpty(Environment.GetEnvironmentVariable("JWT_SECRET"), options.Secret);
        options.Issuer = FirstNonEmpty(Environment.GetEnvironmentVariable("JWT_ISSUER"), options.Issuer);
        options.Audience = FirstNonEmpty(Environment.GetEnvironmentVariable("JWT_AUDIENCE"), options.Audience);
    })
    .Validate(options => !string.IsNullOrWhiteSpace(options.Secret), "Jwt:Secret (or JWT_SECRET) must be configured.")
    .Validate(options => options.Secret.Length >= 32, "Jwt:Secret (or JWT_SECRET) must be at least 32 characters long.")
    .Validate(options => !string.IsNullOrWhiteSpace(options.Issuer), "Jwt:Issuer must be configured.")
    .Validate(options => !string.IsNullOrWhiteSpace(options.Audience), "Jwt:Audience must be configured.")
    .ValidateOnStart();

builder.Services
    .AddAuthentication(JwtBearerDefaults.AuthenticationScheme)
    .AddJwtBearer();

builder.Services
    .AddOptions<JwtBearerOptions>(JwtBearerDefaults.AuthenticationScheme)
    .Configure<IOptions<JwtOptions>>((options, jwtOptions) =>
    {
        var jwt = jwtOptions.Value;
        options.TokenValidationParameters = new TokenValidationParameters
        {
            ValidateIssuer = true,
            ValidIssuer = jwt.Issuer,
            ValidateAudience = true,
            ValidAudience = jwt.Audience,
            ValidateIssuerSigningKey = true,
            IssuerSigningKey = new SymmetricSecurityKey(Encoding.UTF8.GetBytes(jwt.Secret)),
            ValidateLifetime = true,
            ClockSkew = TimeSpan.FromMinutes(1)
        };

        // Deactivated users and role changes apply on the next request, not when the token expires.
        options.Events = new JwtBearerEvents
        {
            OnTokenValidated = ActiveUserTokenValidator.OnTokenValidated,

            // Browsers cannot set headers on a WebSocket, so the hub receives the JWT in the
            // query string. Only that path accepts it, and the middleware above has already
            // moved it out of the URL so it never reaches a log.
            OnMessageReceived = context =>
            {
                var accessToken = context.HttpContext.Items[
                    sales_portal.api.Chat.ChatHubTokenRedactionMiddleware.TokenItemKey] as string;
                if (!string.IsNullOrEmpty(accessToken) &&
                    context.HttpContext.Request.Path.StartsWithSegments("/hubs/chat"))
                {
                    context.Token = accessToken;
                }

                return Task.CompletedTask;
            }
        };
    });

// 1. Register CORS before builder.Build()
const string CorsPolicyName = "SalesPortalCors";

var configuredOrigins = builder.Configuration
    .GetSection("Cors:AllowedOrigins")
    .Get<string[]>() ?? [];

builder.Services.AddCors(options =>
{
    options.AddPolicy(CorsPolicyName, policy =>
    {
        policy
            .SetIsOriginAllowed(origin =>
            {
                // In development allow any localhost / 127.0.0.1 port (e.g. 8443, 5173, 3000).
                // Other environments only allow the explicitly configured origins.
                if (builder.Environment.IsDevelopment() &&
                    Uri.TryCreate(origin, UriKind.Absolute, out var uri) &&
                    (uri.Host.Equals("localhost", StringComparison.OrdinalIgnoreCase) ||
                     uri.Host.Equals("127.0.0.1", StringComparison.OrdinalIgnoreCase)))
                {
                    return true;
                }

                return configuredOrigins.Contains(origin, StringComparer.OrdinalIgnoreCase);
            })
            .AllowAnyHeader()
            .AllowAnyMethod()
            .AllowCredentials();
    });
});

builder.Services.AddAuthorization(Policies.Register);

// Chat writes are the only endpoints with a rate limit: sends 30/min and uploads 10/min per user.
builder.Services.AddRateLimiter(options =>
{
    options.RejectionStatusCode = StatusCodes.Status429TooManyRequests;

    static string Partition(HttpContext context) =>
        context.User.FindFirstValue(ClaimTypes.NameIdentifier)
        ?? context.Connection.RemoteIpAddress?.ToString()
        ?? "anonymous";

    static RateLimitPartition<string> FixedWindow(HttpContext context, int permits) =>
        RateLimitPartition.GetFixedWindowLimiter(Partition(context), _ => new FixedWindowRateLimiterOptions
        {
            PermitLimit = permits,
            Window = TimeSpan.FromMinutes(1),
            QueueLimit = 0
        });

    options.AddPolicy("chat-send", context => FixedWindow(context, 30));
    options.AddPolicy("chat-upload", context => FixedWindow(context, 10));
    options.AddPolicy("chat-search", context => FixedWindow(context, 30));

    options.OnRejected = async (context, cancellationToken) =>
    {
        if (context.Lease.TryGetMetadata(MetadataName.RetryAfter, out var retryAfter))
        {
            context.HttpContext.Response.Headers.RetryAfter =
                ((int)Math.Ceiling(retryAfter.TotalSeconds)).ToString();
        }

        context.HttpContext.Response.StatusCode = StatusCodes.Status429TooManyRequests;
        context.HttpContext.Response.ContentType = "application/problem+json";
        await context.HttpContext.Response.WriteAsJsonAsync(new
        {
            type = "https://httpstatuses.io/429",
            title = "Too Many Requests",
            status = StatusCodes.Status429TooManyRequests,
            detail = "Too many chat requests. Wait a moment and try again.",
            code = "chat.rate_limited"
        }, cancellationToken);
    };
});

var app = builder.Build();

// Chat attachments need an absolute, writable storage folder: fail here, not on the first upload.
app.Services.GetRequiredService<IChatFileStore>();

app.UseCors(CorsPolicyName);

using (var scope = app.Services.CreateScope())
{
    var dbContext = scope.ServiceProvider.GetRequiredService<AppDbContext>();

    if (builder.Configuration.GetValue<bool>("Database:AutoMigrate"))
    {
        await dbContext.Database.MigrateAsync();
    }

    if (dbContext.Database.IsRelational())
    {
        var sequenceStore = scope.ServiceProvider.GetRequiredService<IDocumentSequenceStore>();
        await sequenceStore.SyncAsync();
    }

    // The demo admin account is a development convenience only.
    await DbInitializer.SeedAsync(dbContext, seedDemoUser: app.Environment.IsDevelopment());
    
    // Production first-login bootstrap (no-op when users exist or variables missing)
    await DbInitializer.BootstrapAdminAsync(dbContext);
}

// Configure the HTTP request pipeline.
app.UseMiddleware<ExceptionHandlingMiddleware>();
app.UseMiddleware<sales_portal.api.Chat.ChatHubTokenRedactionMiddleware>();

app.UseHttpsRedirection();

app.UseAuthentication();
app.UseAuthorization();
app.UseRateLimiter();

app.MapControllers();
app.MapHub<sales_portal.api.Chat.ChatHub>("/hubs/chat");

app.MapGet("/health", async (
    AppDbContext dbContext,
    sales_portal.api.Live.ILiveListenerStatus liveListener,
    CancellationToken cancellationToken) =>
{
    try
    {
        var databaseUp = await dbContext.Database.CanConnectAsync(cancellationToken);

        return databaseUp
            ? Results.Ok(new { status = "Healthy", database = "Up", liveListener = liveListener.State })
            : Results.Json(
                new { status = "Unhealthy", database = "Down", liveListener = liveListener.State },
                statusCode: StatusCodes.Status503ServiceUnavailable);
    }
    catch (Exception)
    {
        return Results.Json(
            new { status = "Unhealthy", database = "Down", liveListener = liveListener.State },
            statusCode: StatusCodes.Status503ServiceUnavailable);
    }
}).AllowAnonymous();

app.Run();

static string FirstNonEmpty(string? value, string? fallback) =>
    string.IsNullOrWhiteSpace(value) ? fallback ?? string.Empty : value;

public partial class Program;
