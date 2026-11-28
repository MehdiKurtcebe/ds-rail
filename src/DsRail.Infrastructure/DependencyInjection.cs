using DsRail.Application.Abstractions;
using DsRail.Infrastructure.Ingestion;
using DsRail.Infrastructure.Persistence;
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

        services.AddDbContext<AppDbContext>(options =>
            options.UseNpgsql(connectionString, npgsql =>
            {
                npgsql.MigrationsAssembly(typeof(AppDbContext).Assembly.FullName);
                npgsql.EnableRetryOnFailure(maxRetryCount: 5, maxRetryDelay: TimeSpan.FromSeconds(5), errorCodesToAdd: null);
            }));

        services.AddScoped<IMonitoringReadStore, MonitoringReadStore>();

        services.AddSingleton<IRailLineProvider, RailLineProvider>();
        services.AddSingleton<ISystemClock, SystemClock>();
        services.AddSingleton<TelemetryIngestionQueue>();
        services.AddSingleton<IIngestionQueue>(sp => sp.GetRequiredService<TelemetryIngestionQueue>());
        services.TryAddSingleton<ITelemetryBatchSink, NoOpTelemetryBatchSink>();

        services.AddHostedService<TelemetryBatchWriterService>();

        return services;
    }
}
