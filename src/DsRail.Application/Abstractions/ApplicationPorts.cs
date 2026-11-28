using DsRail.Application.Contracts.Monitoring;
using DsRail.Domain.Entities;
using DsRail.Domain.Geo;
using DsRail.Domain.ValueObjects;

namespace DsRail.Application.Abstractions;

public interface IRailLineProvider
{
    RailLine Line { get; }
}

public interface ISystemClock
{
    DateTime UtcNow { get; }
}

/// <summary>
/// Non-blocking bounded ingestion queue feeding the batched telemetry persistence worker.
/// Keeps SignalR hub handlers fast and prevents per-message DB round-trips.
/// </summary>
public interface IIngestionQueue
{
    bool TryEnqueueGps(GpsTelemetryRecord record);
    bool TryEnqueueRail(RailTelemetryRecord record);
    int GpsQueueDepth { get; }
    int RailQueueDepth { get; }
}

/// <summary>
/// Read-only persistence port for monitoring endpoints (implemented with EF Core AsNoTracking projections).
/// </summary>
public interface IMonitoringReadStore
{
    Task<TrainStateDto?> GetLatestTrainStateAsync(CancellationToken cancellationToken);
    Task<IReadOnlyList<DefectSummaryDto>> GetConfirmedDefectsAsync(double? minConfidence, CancellationToken cancellationToken);
    Task<DefectDetailDto?> GetDefectDetailAsync(Guid id, CancellationToken cancellationToken);
}

/// <summary>
/// Exposes live in-memory telemetry processing state and diagnostics for fast UI updates.
/// </summary>
public interface ILiveMonitoringState
{
    TrainState? CurrentTrainState { get; }
    ClockSyncEstimate CurrentClockSync { get; }
    SystemDiagnosticsDto GetDiagnostics();
}

/// <summary>
/// Real-time push port used to notify web clients over SignalR without client polling.
/// </summary>
public interface IMonitoringNotifier
{
    Task NotifyTrainUpdatedAsync(TrainStateDto train, CancellationToken cancellationToken);
    Task NotifyDefectsUpdatedAsync(IReadOnlyList<DefectSummaryDto> defects, CancellationToken cancellationToken);
    Task NotifyDiagnosticsUpdatedAsync(SystemDiagnosticsDto diagnostics, CancellationToken cancellationToken);
}

public interface IUserAuthStore
{
    Task<User?> FindByEmailAsync(string normalizedEmail, CancellationToken cancellationToken);
    Task<User?> FindByIdAsync(Guid userId, CancellationToken cancellationToken);
    Task<bool> EmailExistsAsync(string normalizedEmail, CancellationToken cancellationToken);
    Task AddUserAsync(User user, CancellationToken cancellationToken);
    Task<RefreshToken?> FindRefreshTokenByHashAsync(string tokenHash, CancellationToken cancellationToken);
    Task AddRefreshTokenAsync(RefreshToken refreshToken, CancellationToken cancellationToken);
    Task RevokeAllUserRefreshTokensAsync(Guid userId, DateTime revokedAtUtc, CancellationToken cancellationToken);
    Task SaveChangesAsync(CancellationToken cancellationToken);
}

public interface IPasswordHasher
{
    string HashPassword(string plainPassword);
    bool VerifyPassword(string plainPassword, string passwordHash);
}

public readonly record struct IssuedAccessToken(string Token, DateTime ExpiresAtUtc);
public readonly record struct IssuedRefreshToken(string PlainToken, string TokenHash, DateTime ExpiresAtUtc);

public interface ITokenService
{
    IssuedAccessToken CreateAccessToken(User user, DateTime utcNow);
    IssuedRefreshToken CreateRefreshToken(DateTime utcNow);
    string HashRefreshToken(string plainToken);
}
