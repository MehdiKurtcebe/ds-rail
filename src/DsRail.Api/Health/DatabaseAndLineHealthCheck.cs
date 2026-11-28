using DsRail.Application.Abstractions;
using DsRail.Infrastructure.Persistence;
using Microsoft.Extensions.Diagnostics.HealthChecks;

namespace DsRail.Api.Health;

public sealed class DatabaseAndLineHealthCheck(
    IServiceScopeFactory scopeFactory,
    IRailLineProvider railLineProvider) : IHealthCheck
{
    public async Task<HealthCheckResult> CheckHealthAsync(
        HealthCheckContext context,
        CancellationToken cancellationToken = default)
    {
        if (railLineProvider.Line.Stations.Count < 2)
        {
            return HealthCheckResult.Unhealthy("Marmaray rail line data is not loaded.");
        }

        try
        {
            await using AsyncServiceScope scope = scopeFactory.CreateAsyncScope();
            AppDbContext db = scope.ServiceProvider.GetRequiredService<AppDbContext>();

            bool canConnect = await db.Database.CanConnectAsync(cancellationToken);
            if (!canConnect)
            {
                return HealthCheckResult.Unhealthy("Unable to connect to PostgreSQL.");
            }

            Dictionary<string, object> data = new()
            {
                ["stations"] = railLineProvider.Line.Stations.Count,
                ["tunnels"] = railLineProvider.Line.Tunnels.Count,
                ["lineLengthM"] = Math.Round(railLineProvider.Line.LengthM, 1)
            };
            return HealthCheckResult.Healthy("PostgreSQL reachable and Marmaray line loaded.", data);
        }
        catch (Exception ex)
        {
            return HealthCheckResult.Unhealthy("PostgreSQL connectivity check failed.", ex);
        }
    }
}
