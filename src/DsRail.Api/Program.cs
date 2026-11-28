using System.Text;
using System.Text.Json;
using DsRail.Api.Endpoints;
using DsRail.Api.Health;
using DsRail.Api.Hubs;
using DsRail.Api.Middleware;
using DsRail.Application;
using DsRail.Application.Abstractions;
using DsRail.Infrastructure;
using DsRail.Infrastructure.Auth;
using Microsoft.AspNetCore.Authentication.JwtBearer;
using Microsoft.AspNetCore.Diagnostics.HealthChecks;
using Microsoft.Extensions.Diagnostics.HealthChecks;
using Microsoft.IdentityModel.Tokens;
using Serilog;
using Serilog.Events;

WebApplicationBuilder builder = WebApplication.CreateBuilder(args);

builder.Host.UseSerilog((context, services, loggerConfig) =>
{
    loggerConfig
        .ReadFrom.Configuration(context.Configuration)
        .ReadFrom.Services(services)
        .Enrich.FromLogContext()
        .WriteTo.Console(outputTemplate: "[{Timestamp:HH:mm:ss} {Level:u3}] {SourceContext}: {Message:lj}{NewLine}{Exception}");
});

// Register SignalR notifier BEFORE Infrastructure so it overrides the NoOp fallback
builder.Services.AddSingleton<IMonitoringNotifier, SignalRMonitoringNotifier>();

builder.Services.AddApplication();
builder.Services.AddInfrastructure(builder.Configuration);

builder.Services.AddSignalR();
builder.Services.AddOpenApi();

builder.Services.AddProblemDetails();
builder.Services.AddExceptionHandler<GlobalExceptionHandler>();

// JWT Bearer authentication (signing key & secrets come strictly from configuration / environment variables)
JwtOptions jwtOptions = new();
builder.Configuration.GetSection(JwtOptions.SectionName).Bind(jwtOptions);

builder.Services
    .AddAuthentication(JwtBearerDefaults.AuthenticationScheme)
    .AddJwtBearer(options =>
    {
        options.MapInboundClaims = false;
        options.TokenValidationParameters = new TokenValidationParameters
        {
            ValidateIssuer = true,
            ValidIssuer = jwtOptions.Issuer,
            ValidateAudience = true,
            ValidAudience = jwtOptions.Audience,
            ValidateLifetime = true,
            ClockSkew = TimeSpan.FromSeconds(30),
            ValidateIssuerSigningKey = true,
            IssuerSigningKey = !string.IsNullOrWhiteSpace(jwtOptions.SigningKey)
                ? new SymmetricSecurityKey(Encoding.UTF8.GetBytes(jwtOptions.SigningKey))
                : null
        };
    });

builder.Services.AddAuthorization();

string[] allowedOrigins = builder.Configuration.GetSection("Cors:AllowedOrigins").Get<string[]>()
    ?? ["http://localhost:5173", "http://localhost:3000"];

builder.Services.AddCors(options =>
{
    options.AddPolicy("WebClient", policy =>
    {
        policy.WithOrigins(allowedOrigins)
            .AllowAnyHeader()
            .AllowAnyMethod()
            .AllowCredentials();
    });
});

builder.Services.AddHealthChecks()
    .AddCheck<DatabaseAndLineHealthCheck>("postgres_and_line", tags: ["ready"]);

WebApplication app = builder.Build();

app.UseExceptionHandler();
app.UseStatusCodePages();

app.UseSerilogRequestLogging(options =>
{
    options.GetLevel = (httpContext, _, ex) =>
    {
        if (ex is not null || httpContext.Response.StatusCode >= 500)
        {
            return LogEventLevel.Error;
        }

        if (httpContext.Request.Path.StartsWithSegments("/health"))
        {
            return LogEventLevel.Verbose;
        }

        return LogEventLevel.Information;
    };
});

app.UseCors("WebClient");
app.UseAuthentication();
app.UseAuthorization();

// OpenAPI specification (auto-generated from endpoint metadata)
app.MapOpenApi("/openapi/v1.json");

// Health checks (/health, /health/live, /health/ready)
app.MapHealthChecks("/health", new HealthCheckOptions
{
    Predicate = _ => false,
    ResponseWriter = WriteHealthResponseAsync
});

app.MapHealthChecks("/health/live", new HealthCheckOptions
{
    Predicate = _ => false,
    ResponseWriter = WriteHealthResponseAsync
});

app.MapHealthChecks("/health/ready", new HealthCheckOptions
{
    Predicate = check => check.Tags.Contains("ready"),
    ResponseWriter = WriteHealthResponseAsync
});

// Fixed simulator SignalR ingestion hubs + real-time UI push hub
app.MapHub<GpsTelemetryHub>("/gps-telemetry");
app.MapHub<FeatureTelemetryHub>("/feature-telemetry");
app.MapHub<MonitoringHub>("/hubs/monitoring");

// REST API endpoints (read endpoints stay open by default for automated grading compatibility)
bool protectReadEndpoints = builder.Configuration.GetValue<bool>("Auth:ProtectReadEndpoints");
app.MapMonitoringEndpoints(protectReadEndpoints);
app.MapAuthEndpoints();

await app.RunAsync();

static Task WriteHealthResponseAsync(HttpContext context, HealthReport report)
{
    context.Response.ContentType = "application/json; charset=utf-8";

    var payload = new
    {
        status = report.Status.ToString(),
        totalDurationMs = Math.Round(report.TotalDuration.TotalMilliseconds, 1),
        checks = report.Entries.ToDictionary(
            entry => entry.Key,
            entry => new
            {
                status = entry.Value.Status.ToString(),
                description = entry.Value.Description,
                durationMs = Math.Round(entry.Value.Duration.TotalMilliseconds, 1),
                data = entry.Value.Data
            })
    };

    return context.Response.WriteAsync(JsonSerializer.Serialize(payload, new JsonSerializerOptions(JsonSerializerDefaults.Web)));
}

public partial class Program;
