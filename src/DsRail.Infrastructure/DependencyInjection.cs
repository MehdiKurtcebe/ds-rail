using DsRail.Application.Abstractions;
using DsRail.Infrastructure.Auth;
using DsRail.Infrastructure.Ingestion;
using DsRail.Infrastructure.Persistence;
using DsRail.Infrastructure.Processing;
using DsRail.Infrastructure.Services;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;

namespace DsRail.Infrastructure;

public static class DependencyInjection
{
    public static IServiceCollection AddInfrastructure(
        this IServiceCollection services,
        IConfiguration configuration)
    {
        string connectionString = configuration.GetConnectionString("DefaultConnection")
            ?? throw new InvalidOperationException("ConnectionStrings:DefaultConnection must be configured.");

        services.Configure<JwtOptions>(opts =>
        {
            IConfigurationSection section = configuration.GetSection(JwtOptions.SectionName);
            opts.Issuer = section["Issuer"] ?? opts.Issuer;
            opts.Audience = section["Audience"] ?? opts.Audience;
            opts.SigningKey = section["SigningKey"] ?? opts.SigningKey;
            if (int.TryParse(section["AccessTokenMinutes"], out int accessMinutes))
            {
                opts.AccessTokenMinutes = accessMinutes;
            }

            if (int.TryParse(section["RefreshTokenDays"], out int refreshDays))
            {
                opts.RefreshTokenDays = refreshDays;
            }
        });

        services.Configure<SeedDemoUserOptions>(opts =>
        {
            IConfigurationSection section = configuration.GetSection(SeedDemoUserOptions.SectionName);
            opts.Email = section["Email"];
            opts.DisplayName = section["DisplayName"];
            opts.Password = section["Password"];
        });

        services.AddDbContext<AppDbContext>(options =>
            options.UseNpgsql(connectionString, npgsql =>
            {
                npgsql.MigrationsAssembly(typeof(AppDbContext).Assembly.FullName);
                npgsql.EnableRetryOnFailure(maxRetryCount: 5, maxRetryDelay: TimeSpan.FromSeconds(5), errorCodesToAdd: null);
            }));

        // Scoped persistence & auth ports (per HTTP request)
        services.AddScoped<IMonitoringReadStore, MonitoringReadStore>();
        services.AddScoped<IUserAuthStore, UserAuthStore>();

        // Singleton domain & crypto helpers
        services.AddSingleton<IRailLineProvider, RailLineProvider>();
        services.AddSingleton<ISystemClock, SystemClock>();
        services.AddSingleton<IPasswordHasher, Pbkdf2PasswordHasher>();
        services.AddSingleton<ITokenService, JwtTokenService>();

        // Default notifier (replaced by SignalR MonitoringHubNotifier in DsRail.Api)
        services.TryAddSingleton<IMonitoringNotifier, NoOpMonitoringNotifier>();

        // Bounded Channel queue & real-time telemetry processing engine
        services.AddSingleton<TelemetryIngestionQueue>();
        services.AddSingleton<IIngestionQueue>(sp => sp.GetRequiredService<TelemetryIngestionQueue>());
        services.AddSingleton<LiveTelemetryProcessor>();
        services.AddSingleton<ITelemetryBatchSink>(sp => sp.GetRequiredService<LiveTelemetryProcessor>());
        services.AddSingleton<ILiveMonitoringState>(sp => sp.GetRequiredService<LiveTelemetryProcessor>());

        // Order matters: apply EF Core migrations & bootstrap state BEFORE batch writer starts
        services.AddHostedService<DatabaseInitializerService>();
        services.AddHostedService<TelemetryBatchWriterService>();

        return services;
    }
}
