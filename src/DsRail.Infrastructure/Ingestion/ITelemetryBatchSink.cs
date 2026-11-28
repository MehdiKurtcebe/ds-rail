using DsRail.Domain.Entities;

namespace DsRail.Infrastructure.Ingestion;

public readonly record struct PersistedGpsRecord(long Id, GpsTelemetryRecord Record);
public readonly record struct PersistedRailRecord(long Id, RailTelemetryRecord Record);

/// <summary>
/// Internal handoff seam invoked after a telemetry batch has been durably and idempotently
/// persisted to PostgreSQL with assigned database IDs (genuinely new non-duplicate rows only).
/// </summary>
public interface ITelemetryBatchSink
{
    Task OnGpsBatchPersistedAsync(IReadOnlyList<PersistedGpsRecord> records, CancellationToken cancellationToken);
    Task OnRailBatchPersistedAsync(IReadOnlyList<PersistedRailRecord> records, CancellationToken cancellationToken);
}

internal sealed class NoOpTelemetryBatchSink : ITelemetryBatchSink
{
    public Task OnGpsBatchPersistedAsync(IReadOnlyList<PersistedGpsRecord> records, CancellationToken cancellationToken) =>
        Task.CompletedTask;

    public Task OnRailBatchPersistedAsync(IReadOnlyList<PersistedRailRecord> records, CancellationToken cancellationToken) =>
        Task.CompletedTask;
}
