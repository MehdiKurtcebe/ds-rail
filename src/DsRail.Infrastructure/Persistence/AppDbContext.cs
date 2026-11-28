using DsRail.Domain.Entities;
using Microsoft.EntityFrameworkCore;

namespace DsRail.Infrastructure.Persistence;

public sealed class AppDbContext(DbContextOptions<AppDbContext> options) : DbContext(options)
{
    public DbSet<GpsTelemetryRecord> GpsTelemetryRecords => Set<GpsTelemetryRecord>();
    public DbSet<RailTelemetryRecord> RailTelemetryRecords => Set<RailTelemetryRecord>();
    public DbSet<RailDefect> RailDefects => Set<RailDefect>();
    public DbSet<DefectMeasurement> DefectMeasurements => Set<DefectMeasurement>();
    public DbSet<TrainStateSnapshot> TrainStateSnapshots => Set<TrainStateSnapshot>();
    public DbSet<User> Users => Set<User>();
    public DbSet<RefreshToken> RefreshTokens => Set<RefreshToken>();

    protected override void OnModelCreating(ModelBuilder modelBuilder)
    {
        base.OnModelCreating(modelBuilder);
        modelBuilder.ApplyConfigurationsFromAssembly(typeof(AppDbContext).Assembly);
    }
}
