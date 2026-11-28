using DsRail.Application.Abstractions;
using DsRail.Domain.Entities;
using DsRail.Infrastructure.Auth;
using DsRail.Infrastructure.Processing;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;

namespace DsRail.Infrastructure.Persistence;

/// <summary>
/// Startup hosted service that applies pending EF Core migrations (with retry while PostgreSQL initializes),
/// optionally seeds a configured demo operator user, and bootstraps live engine state from existing telemetry.
/// Registered before TelemetryBatchWriterService so schema readiness precedes ingestion writes.
/// </summary>
public sealed class DatabaseInitializerService(
    IServiceScopeFactory scopeFactory,
    LiveTelemetryProcessor liveProcessor,
    IPasswordHasher passwordHasher,
    ISystemClock clock,
    IOptions<SeedDemoUserOptions> seedOptions,
    ILogger<DatabaseInitializerService> logger) : IHostedService
{
    private const int MaxAttempts = 10;

    public async Task StartAsync(CancellationToken cancellationToken)
    {
        for (int attempt = 1; attempt <= MaxAttempts; attempt++)
        {
            try
            {
                await using AsyncServiceScope scope = scopeFactory.CreateAsyncScope();
                AppDbContext db = scope.ServiceProvider.GetRequiredService<AppDbContext>();

                await db.Database.MigrateAsync(cancellationToken);
                logger.LogInformation("PostgreSQL database migrations applied successfully.");

                await SeedDemoUserIfConfiguredAsync(db, cancellationToken);
                await liveProcessor.BootstrapFromDatabaseAsync(cancellationToken);
                return;
            }
            catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
            {
                throw;
            }
            catch (Exception ex) when (attempt < MaxAttempts)
            {
                TimeSpan delay = TimeSpan.FromSeconds(Math.Min(10, attempt * 2));
                logger.LogWarning(
                    ex,
                    "Database initialization attempt {Attempt}/{MaxAttempts} failed; retrying in {DelaySeconds}s.",
                    attempt,
                    MaxAttempts,
                    delay.TotalSeconds);
                await Task.Delay(delay, cancellationToken);
            }
        }
    }

    public Task StopAsync(CancellationToken cancellationToken) => Task.CompletedTask;

    private async Task SeedDemoUserIfConfiguredAsync(AppDbContext db, CancellationToken cancellationToken)
    {
        SeedDemoUserOptions cfg = seedOptions.Value;
        if (string.IsNullOrWhiteSpace(cfg.Email) || string.IsNullOrWhiteSpace(cfg.Password))
        {
            return;
        }

        string normalizedEmail = cfg.Email.Trim().ToLowerInvariant();
        bool exists = await db.Users.AsNoTracking().AnyAsync(u => u.Email == normalizedEmail, cancellationToken);
        if (exists)
        {
            return;
        }

        string displayName = string.IsNullOrWhiteSpace(cfg.DisplayName) ? "DS Rail Operator" : cfg.DisplayName.Trim();
        User demoUser = new(
            Guid.NewGuid(),
            normalizedEmail,
            displayName,
            passwordHasher.HashPassword(cfg.Password),
            clock.UtcNow);

        db.Users.Add(demoUser);
        await db.SaveChangesAsync(cancellationToken);
        logger.LogInformation("Seeded initial demo user '{Email}' from environment configuration.", normalizedEmail);
    }
}
