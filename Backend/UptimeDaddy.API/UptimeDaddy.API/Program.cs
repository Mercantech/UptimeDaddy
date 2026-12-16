using HealthChecks.UI.Client;
using Microsoft.AspNetCore.Authentication.JwtBearer;
using Microsoft.AspNetCore.Diagnostics.HealthChecks;
using Microsoft.AspNetCore.ResponseCompression;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Diagnostics.HealthChecks;
using Microsoft.Extensions.Options;
using Microsoft.IdentityModel.Tokens;
using Microsoft.AspNetCore.RateLimiting;
using UptimeDaddy.API.Data;
using UptimeDaddy.API.HealthChecks;
using UptimeDaddy.API.Options;
using UptimeDaddy.API.Services;
using Microsoft.AspNetCore.DataProtection;
using UptimeDaddy.API.Operations;
using Prometheus;

var builder = WebApplication.CreateBuilder(args);

if (builder.Configuration["RUNTIME_CONFIG_DIR"] is {Length: > 0} configPath)
    builder.Configuration.AddKeyPerFile(configPath, optional:true, reloadOnChange:true);

builder.Services.AddControllers();
builder.Services.AddRateLimiter(options =>
{
    options.RejectionStatusCode = StatusCodes.Status429TooManyRequests;
    options.AddFixedWindowLimiter("lup-sync", limiter =>
    {
        limiter.PermitLimit = 60;
        limiter.Window = TimeSpan.FromMinutes(1);
    });
    options.AddFixedWindowLimiter("subscriptions", limiter =>
    {
        limiter.PermitLimit = 60;
        limiter.Window = TimeSpan.FromMinutes(1);
    });
});
builder.Services.AddEndpointsApiExplorer();
builder.Services.AddSwaggerGen();
builder.Services.AddResponseCompression(options => options.EnableForHttps = true);
builder.Services.AddResponseCaching();

builder.Services.Configure<EmailOptions>(builder.Configuration.GetSection(EmailOptions.SectionName));

// DbContext
builder.Services.AddDbContext<AppDbContext>(options =>
    options.UseNpgsql(builder.Configuration.GetConnectionString("DefaultConnection")));

// Application services
builder.Services.AddSingleton<IMqttPublishService, MqttPublishService>();
builder.Services.AddSingleton<INotificationEventPublisher, MqttNotificationEventPublisher>();
builder.Services.AddSingleton<IEmailService>(sp =>
{
    var opts = sp.GetRequiredService<IOptions<EmailOptions>>().Value;
    if (!opts.Enabled || string.IsNullOrWhiteSpace(opts.SmtpHost))
        return new NoOpEmailService(sp.GetRequiredService<ILogger<NoOpEmailService>>());
    return new SmtpEmailService(
        sp.GetRequiredService<IOptions<EmailOptions>>(),
        sp.GetRequiredService<ILogger<SmtpEmailService>>(),
        sp.GetRequiredService<EmailTemplateRenderer>());
});
builder.Services.AddSingleton<EmailTemplateRenderer>();
builder.Services.AddScoped<MonitorStatusEmailNotifier>();
builder.Services.AddScoped<MonitorStatusAlertService>();
builder.Services.AddScoped<MonitorDashboardService>();
builder.Services.AddSingleton<ILupTargetPolicy, LupTargetPolicy>();
builder.Services.AddScoped<LupMonitorSync>();
builder.Services.AddScoped<PublicBoardShareService>();
builder.Services.AddSingleton<BoardMascot>();
builder.Services.AddScoped<SslExpiryAlertService>();
builder.Services.AddSingleton<PingPreviewService>();
builder.Services.AddHostedService<MqttService>();
builder.Services.AddHostedService<HeartbeatService>();
builder.Services.AddUptimeOperations(builder.Configuration);
builder.Services.AddScoped<ISubscriberNotifier, SubscriberNotifier>();
builder.Services.AddHostedService<SubscriberOutbox>();
builder.Services.AddHttpClient();
var protection = builder.Services.AddDataProtection().SetApplicationName("UptimeDaddy");
if (builder.Configuration["KEY_DIRECTORY"] is { Length: >0 } directory)
    protection.PersistKeysToFileSystem(new DirectoryInfo(directory));

// Health checks (database + MQTT)
builder.Services.AddSingleton<MqttHealthCheck>();
builder.Services.AddHealthChecks()
    .AddDbContextCheck<AppDbContext>(
        "database",
        HealthStatus.Unhealthy,
        new[] { "db" },
        async (db, ct) =>
        {
            using var cts = CancellationTokenSource.CreateLinkedTokenSource(ct);
            cts.CancelAfter(TimeSpan.FromSeconds(3));
            try
            {
                return await db.Database.CanConnectAsync(cts.Token);
            }
            catch
            {
                return false;
            }
        }
    )
    .AddCheck<MqttHealthCheck>("mqtt", tags: new[] { "mqtt" });

// CORS — tilføj fx Cloudflare-/HTTPS-domæner via CORS_ALLOWED_ORIGINS (kommasepareret)
var origins = (builder.Configuration["CORS_ALLOWED_ORIGINS"] ?? "").Split(',',
    StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
builder.Services.AddCors(o => o.AddPolicy("AllowFrontend", policy =>
    policy.WithOrigins(origins).AllowAnyHeader().AllowAnyMethod()));

var issuer = (builder.Configuration["AUTH_ISSUER"] ?? "https://auth.mercantec.tech").TrimEnd('/');
builder.Services.AddAuthentication(JwtBearerDefaults.AuthenticationScheme).AddJwtBearer(options =>
{
    options.Authority = issuer;
    options.MapInboundClaims = false;
    options.TokenValidationParameters = new TokenValidationParameters
    {
        ValidIssuer = issuer,
        ValidAudience = builder.Configuration["AUTH_AUDIENCE"] ?? "mercantec-apps",
        TryAllIssuerSigningKeys = false,
        ValidAlgorithms = [SecurityAlgorithms.RsaSha256],
        ValidateIssuerSigningKey = true,
        ValidateIssuer = true,
        ValidateAudience = true,
        RequireExpirationTime = true,
        ValidateLifetime = true,
        ClockSkew = TimeSpan.FromSeconds(30)
    };
    options.Events = new JwtBearerEvents
    {
        OnTokenValidated = ctx =>
        {
            if (string.IsNullOrEmpty(ctx.SecurityToken.SigningKey?.KeyId)
                || !Guid.TryParse(ctx.Principal?.FindFirst("sub")?.Value, out var sub) || sub == Guid.Empty)
                ctx.Fail("Ugyldig identitet");
            return Task.CompletedTask;
        }
    };
});
builder.Services.AddAuthorization();

var app = builder.Build();

using (var scope = app.Services.CreateScope())
{
    var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
    db.Database.Migrate();
}

if (app.Environment.IsDevelopment()) { app.UseSwagger(); app.UseSwaggerUI(); }

app.UseStaticFiles();

app.UseRouting();

app.UseResponseCompression();
app.UseResponseCaching();

app.UseCors("AllowFrontend");

app.UseRateLimiter();
app.UseAuthentication();
app.UseAuthorization();
app.UseMiddleware<WorkspaceScope>();

// Prometheus metrics middleware (prometheus-net)
app.UseHttpMetrics();

// Health endpoints
app.MapHealthChecks("/health", new HealthCheckOptions
{
    Predicate = _ => true,
    ResponseWriter = UIResponseWriter.WriteHealthCheckUIResponse
});

app.MapHealthChecks("/health/database", new HealthCheckOptions
{
    Predicate = r => r.Tags.Contains("db"),
    ResponseWriter = UIResponseWriter.WriteHealthCheckUIResponse
});

app.MapHealthChecks("/health/mqtt", new HealthCheckOptions
{
    Predicate = r => r.Tags.Contains("mqtt"),
    ResponseWriter = UIResponseWriter.WriteHealthCheckUIResponse
});



// Prometheus scrape endpoint (default: /metrics)
app.MapMetrics();

// Liveness for Docker (undgår afhængighed af DB/MQTT i /health)
app.MapGet("/alive", () => Results.Ok());

app.MapControllers();

app.Run();

public partial class Program { }
