using DsRail.Application.Abstractions;
using DsRail.Application.Common.Mapping;
using DsRail.Application.Contracts.Monitoring;
using DsRail.Domain.Algorithms;
using DsRail.Domain.Entities;
using DsRail.Domain.Enums;
using DsRail.Domain.ValueObjects;
using DsRail.Infrastructure.Ingestion;
using DsRail.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;

namespace DsRail.Infrastructure.Processing;

/// <summary>
/// Singleton telemetry processing coordinator bridging persisted GPS/RAIL batches into the pure-domain
/// TelemetryProcessingEngine, persisting derived train snapshots & defect clusters atomically via short-lived
/// scoped DbContexts, and pushing throttled real-time updates to connected UI clients over IMonitoringNotifier.
/// </summary>
public sealed class LiveTelemetryProcessor(
    IRailLineProvider railLineProvider,
    TelemetryIngestionQueue queue,
    IServiceScopeFactory scopeFactory,
    IMonitoringNotifier notifier,
    ISystemClock systemClock,
    ILogger<LiveTelemetryProcessor> logger)
    : ITelemetryBatchSink, ILiveMonitoringState, IDisposable
{
    private static readonly TimeSpan TrainPushMinInterval = TimeSpan.FromMilliseconds(200);
    private static readonly TimeSpan SnapshotPersistMinInterval = TimeSpan.FromMilliseconds(500);
    private static readonly TimeSpan DiagnosticsPushMinInterval = TimeSpan.FromSeconds(1);

    private readonly TelemetryProcessingEngine _engine = new(railLineProvider.Line);
    private readonly SemaphoreSlim _gate = new(1, 1);
    private readonly SemaphoreSlim _persistGate = new(1, 1);
    private readonly HashSet<long> _flaggedImpactRecordIds = [];

    private long _gpsRecordsIngested;
    private long _railRecordsIngested;
    private DateTime? _lastGpsUtc;
    private DateTime? _lastRailUtc;
    private DateTime _lastTrainPushWallUtc = DateTime.MinValue;
    private DateTime _lastSnapshotPersistWallUtc = DateTime.MinValue;
    private DateTime _lastDiagnosticsPushWallUtc = DateTime.MinValue;
    private PositionSource? _lastPushedSource;

    public TrainState? CurrentTrainState => _engine.CurrentTrainState;
    public ClockSyncEstimate CurrentClockSync => _engine.CurrentClockSync;

    public SystemDiagnosticsDto GetDiagnostics()
    {
        ClockSyncEstimate clock = _engine.CurrentClockSync;
        return new SystemDiagnosticsDto(
            IsClockCalibrated: clock.IsCalibrated,
            ClockOffsetSeconds: Math.Round(clock.OffsetSeconds, 3),
            ClockDriftPpm: Math.Round(clock.DriftPpm, 2),
            ClockConfidence: Math.Round(clock.Confidence, 3),
            ClockSampleCount: clock.SampleCount,
            GpsRecordsIngested: Interlocked.Read(ref _gpsRecordsIngested),
            RailRecordsIngested: Interlocked.Read(ref _railRecordsIngested),
            GpsQueueDepth: queue.GpsQueueDepth,
            RailQueueDepth: queue.RailQueueDepth,
            ConfirmedDefectCount: _engine.ConfirmedDefects.Count,
            CandidateClusterCount: _engine.AllClusters.Count,
            LastGpsUtc: _lastGpsUtc,
            LastRailUtc: _lastRailUtc);
    }

    public async Task OnGpsBatchPersistedAsync(IReadOnlyList<PersistedGpsRecord> records, CancellationToken cancellationToken)
    {
        if (records.Count == 0)
        {
            return;
        }

        List<PersistedGpsRecord> ordered = records.OrderBy(r => r.Record.RecordedAtUtc).ToList();

        TrainState? trainToPublish = null;
        ClockSyncEstimate clockSnapshot;
        IReadOnlyList<ClusteredDefect>? clustersToPersist = null;
        IReadOnlyList<DefectSummaryDto>? confirmedToPush = null;
        bool clockChanged = false;
        bool trainChanged = false;

        await _gate.WaitAsync(cancellationToken);
        try
        {
            foreach (PersistedGpsRecord item in ordered)
            {
                GpsTelemetryRecord r = item.Record;
                EngineUpdateSummary summary = _engine.ProcessGps(new GpsObservation(
                    r.RecordedAtUtc,
                    r.Lat,
                    r.Lon,
                    r.Route));

                trainChanged |= summary.TrainStateChanged;
                clockChanged |= summary.ClockSyncChanged;
                if (summary.DefectsChanged)
                {
                    clustersToPersist = _engine.AllClusters;
                }

                Interlocked.Increment(ref _gpsRecordsIngested);
                if (!_lastGpsUtc.HasValue || r.RecordedAtUtc > _lastGpsUtc.Value)
                {
                    _lastGpsUtc = r.RecordedAtUtc;
                }
            }

            trainToPublish = _engine.CurrentTrainState;
            clockSnapshot = _engine.CurrentClockSync;
            if (clustersToPersist is not null)
            {
                confirmedToPush = _engine.ConfirmedDefects.Select(d => d.ToSummaryDto()).ToList();
            }
        }
        finally
        {
            _gate.Release();
        }

        await PersistAndNotifyAsync(
            trainToPublish,
            clockSnapshot,
            clustersToPersist,
            confirmedToPush,
            trainChanged,
            clockChanged,
            cancellationToken);
    }

    public async Task OnRailBatchPersistedAsync(IReadOnlyList<PersistedRailRecord> records, CancellationToken cancellationToken)
    {
        if (records.Count == 0)
        {
            return;
        }

        List<PersistedRailRecord> ordered = records.OrderBy(r => r.Record.SensorTsUtc).ToList();

        TrainState? trainToPublish = null;
        ClockSyncEstimate clockSnapshot;
        IReadOnlyList<ClusteredDefect>? clustersToPersist = null;
        IReadOnlyList<DefectSummaryDto>? confirmedToPush = null;
        bool clockChanged = false;
        bool trainChanged = false;

        await _gate.WaitAsync(cancellationToken);
        try
        {
            foreach (PersistedRailRecord item in ordered)
            {
                RailTelemetryRecord r = item.Record;
                EngineUpdateSummary summary = _engine.ProcessRail(new RailSignalInput(
                    RailRecordId: item.Id,
                    SensorTsUtc: r.SensorTsUtc,
                    SessionId: r.SessionId,
                    Sequence: r.Sequence,
                    RmsX: r.RmsX,
                    RmsY: r.RmsY,
                    RmsZ: r.RmsZ,
                    MaxMicroRmsX: r.MaxMicroRmsX,
                    MaxMicroRmsY: r.MaxMicroRmsY,
                    MaxMicroRmsZ: r.MaxMicroRmsZ,
                    PeakRawX: r.PeakRawX,
                    PeakRawY: r.PeakRawY,
                    PeakRawZ: r.PeakRawZ,
                    PeakOffsetX: r.PeakOffsetX,
                    PeakOffsetY: r.PeakOffsetY,
                    PeakOffsetZ: r.PeakOffsetZ,
                    Flags: r.Flags));

                trainChanged |= summary.TrainStateChanged;
                clockChanged |= summary.ClockSyncChanged;
                if (summary.DefectsChanged)
                {
                    clustersToPersist = _engine.AllClusters;
                }

                Interlocked.Increment(ref _railRecordsIngested);
                if (!_lastRailUtc.HasValue || r.SensorTsUtc > _lastRailUtc.Value)
                {
                    _lastRailUtc = r.SensorTsUtc;
                }
            }

            trainToPublish = _engine.CurrentTrainState;
            clockSnapshot = _engine.CurrentClockSync;
            if (clustersToPersist is not null)
            {
                confirmedToPush = _engine.ConfirmedDefects.Select(d => d.ToSummaryDto()).ToList();
            }
        }
        finally
        {
            _gate.Release();
        }

        await PersistAndNotifyAsync(
            trainToPublish,
            clockSnapshot,
            clustersToPersist,
            confirmedToPush,
            trainChanged,
            clockChanged,
            cancellationToken);
    }

    /// <summary>
    /// Replays existing telemetry records from PostgreSQL on startup so the live engine recovers
    /// train state, clock offset/drift, and defect clusters seamlessly after an API restart.
    /// </summary>
    public async Task BootstrapFromDatabaseAsync(CancellationToken cancellationToken)
    {
        await using AsyncServiceScope scope = scopeFactory.CreateAsyncScope();
        AppDbContext db = scope.ServiceProvider.GetRequiredService<AppDbContext>();

        List<GpsTelemetryRecord> gpsRecords = await db.GpsTelemetryRecords
            .AsNoTracking()
            .OrderBy(g => g.RecordedAtUtc)
            .ToListAsync(cancellationToken);

        List<RailTelemetryRecord> railRecords = await db.RailTelemetryRecords
            .AsNoTracking()
            .OrderBy(r => r.SensorTsUtc)
            .ToListAsync(cancellationToken);

        if (gpsRecords.Count == 0 && railRecords.Count == 0)
        {
            return;
        }

        await _gate.WaitAsync(cancellationToken);
        try
        {
            // Merge-interleave GPS and RAIL records chronologically so ClockSyncEstimator and TrainTracker
            // see the exact same sliding-window timeline as during live ingestion.
            int gi = 0;
            int ri = 0;
            while (gi < gpsRecords.Count || ri < railRecords.Count)
            {
                bool takeGps = ri >= railRecords.Count ||
                    (gi < gpsRecords.Count && gpsRecords[gi].RecordedAtUtc <= railRecords[ri].SensorTsUtc);

                if (takeGps)
                {
                    GpsTelemetryRecord g = gpsRecords[gi++];
                    _engine.ProcessGps(new GpsObservation(g.RecordedAtUtc, g.Lat, g.Lon, g.Route));
                }
                else
                {
                    RailTelemetryRecord r = railRecords[ri++];
                    _engine.ProcessRail(new RailSignalInput(
                        RailRecordId: r.Id,
                        SensorTsUtc: r.SensorTsUtc,
                        SessionId: r.SessionId,
                        Sequence: r.Sequence,
                        RmsX: r.RmsX,
                        RmsY: r.RmsY,
                        RmsZ: r.RmsZ,
                        MaxMicroRmsX: r.MaxMicroRmsX,
                        MaxMicroRmsY: r.MaxMicroRmsY,
                        MaxMicroRmsZ: r.MaxMicroRmsZ,
                        PeakRawX: r.PeakRawX,
                        PeakRawY: r.PeakRawY,
                        PeakRawZ: r.PeakRawZ,
                        PeakOffsetX: r.PeakOffsetX,
                        PeakOffsetY: r.PeakOffsetY,
                        PeakOffsetZ: r.PeakOffsetZ,
                        Flags: r.Flags));
                }
            }

            _engine.ForceRecluster();

            Interlocked.Exchange(ref _gpsRecordsIngested, gpsRecords.Count);
            Interlocked.Exchange(ref _railRecordsIngested, railRecords.Count);
            _lastGpsUtc = gpsRecords.Count > 0 ? gpsRecords[^1].RecordedAtUtc : null;
            _lastRailUtc = railRecords.Count > 0 ? railRecords[^1].SensorTsUtc : null;
        }
        finally
        {
            _gate.Release();
        }

        logger.LogInformation(
            "Bootstrapped live engine from PostgreSQL: {GpsCount} GPS, {RailCount} RAIL records, {ConfirmedDefects} confirmed defects, clock offset {ClockOffset:F3}s ({DriftPpm:F1} ppm).",
            gpsRecords.Count,
            railRecords.Count,
            _engine.ConfirmedDefects.Count,
            _engine.CurrentClockSync.OffsetSeconds,
            _engine.CurrentClockSync.DriftPpm);
    }

    private async Task PersistAndNotifyAsync(
        TrainState? trainState,
        ClockSyncEstimate clockSync,
        IReadOnlyList<ClusteredDefect>? clustersToPersist,
        IReadOnlyList<DefectSummaryDto>? confirmedToPush,
        bool trainChanged,
        bool clockChanged,
        CancellationToken cancellationToken)
    {
        DateTime nowWallUtc = systemClock.UtcNow;

        bool sourceFlipped = trainState is not null && _lastPushedSource.HasValue && _lastPushedSource.Value != trainState.Source;
        bool shouldPersistSnapshot = trainState is not null &&
            (trainChanged || clockChanged) &&
            (sourceFlipped || clockChanged || (nowWallUtc - _lastSnapshotPersistWallUtc) >= SnapshotPersistMinInterval);

        if (shouldPersistSnapshot || clustersToPersist is not null)
        {
            await PersistDerivedStateAsync(
                shouldPersistSnapshot ? trainState : null,
                clockSync,
                clustersToPersist,
                nowWallUtc,
                cancellationToken);

            if (shouldPersistSnapshot)
            {
                _lastSnapshotPersistWallUtc = nowWallUtc;
            }
        }

        if (clockChanged && clockSync.IsCalibrated)
        {
            logger.LogInformation(
                "Clock sync updated: offset={OffsetSeconds:F3}s, drift={DriftPpm:F1}ppm, confidence={Confidence:F2}, samples={Samples}.",
                clockSync.OffsetSeconds,
                clockSync.DriftPpm,
                clockSync.Confidence,
                clockSync.SampleCount);
        }

        if (trainState is not null &&
            (sourceFlipped || (trainChanged && (nowWallUtc - _lastTrainPushWallUtc) >= TrainPushMinInterval)))
        {
            _lastTrainPushWallUtc = nowWallUtc;
            _lastPushedSource = trainState.Source;
            await notifier.NotifyTrainUpdatedAsync(trainState.ToDto(), cancellationToken);
        }

        if (confirmedToPush is not null)
        {
            await notifier.NotifyDefectsUpdatedAsync(confirmedToPush, cancellationToken);
        }

        if (clockChanged || clustersToPersist is not null || (nowWallUtc - _lastDiagnosticsPushWallUtc) >= DiagnosticsPushMinInterval)
        {
            _lastDiagnosticsPushWallUtc = nowWallUtc;
            await notifier.NotifyDiagnosticsUpdatedAsync(GetDiagnostics(), cancellationToken);
        }
    }

    private async Task PersistDerivedStateAsync(
        TrainState? trainState,
        ClockSyncEstimate clockSync,
        IReadOnlyList<ClusteredDefect>? clusters,
        DateTime nowWallUtc,
        CancellationToken cancellationToken)
    {
        await _persistGate.WaitAsync(cancellationToken);
        try
        {
            // Refresh latest derived snapshots under the fast in-memory gate so an earlier batch
            // can never overwrite a newer cluster or train state in PostgreSQL.
            await _gate.WaitAsync(cancellationToken);
            try
            {
                if (trainState is not null && _engine.CurrentTrainState is not null)
                {
                    trainState = _engine.CurrentTrainState;
                    clockSync = _engine.CurrentClockSync;
                }

                if (clusters is not null)
                {
                    clusters = _engine.AllClusters;
                }
            }
            finally
            {
                _gate.Release();
            }

            await using AsyncServiceScope scope = scopeFactory.CreateAsyncScope();
            AppDbContext db = scope.ServiceProvider.GetRequiredService<AppDbContext>();

            Microsoft.EntityFrameworkCore.Storage.IExecutionStrategy strategy = db.Database.CreateExecutionStrategy();
            await strategy.ExecuteAsync(async () =>
            {
                await using Microsoft.EntityFrameworkCore.Storage.IDbContextTransaction tx =
                    await db.Database.BeginTransactionAsync(cancellationToken);

                if (trainState is not null)
                {
                    TrainStateSnapshot? snapshot = await db.TrainStateSnapshots
                        .FirstOrDefaultAsync(x => x.Id == TrainStateSnapshot.ActiveKey, cancellationToken);

                    if (snapshot is null)
                    {
                        db.TrainStateSnapshots.Add(new TrainStateSnapshot(
                            TrainStateSnapshot.ActiveKey,
                            trainState,
                            clockSync,
                            nowWallUtc));
                    }
                    else
                    {
                        snapshot.Apply(trainState, clockSync, nowWallUtc);
                    }
                }

                if (clusters is not null)
                {
                    await SyncDefectClustersAsync(db, clusters, nowWallUtc, cancellationToken);
                }

                await db.SaveChangesAsync(cancellationToken);
                await tx.CommitAsync(cancellationToken);
            });
        }
        finally
        {
            _persistGate.Release();
        }
    }

    private async Task SyncDefectClustersAsync(
        AppDbContext db,
        IReadOnlyList<ClusteredDefect> clusters,
        DateTime nowWallUtc,
        CancellationToken cancellationToken)
    {
        Dictionary<Guid, RailDefect> existingDefects = await db.RailDefects
            .ToDictionaryAsync(d => d.Id, cancellationToken);

        Dictionary<long, DefectMeasurement> existingMeasurements = await db.DefectMeasurements
            .ToDictionaryAsync(m => m.RailRecordId, cancellationToken);

        HashSet<Guid> activeDefectIds = new(clusters.Count);
        List<long> newlyFlaggedRailIds = [];

        // Step 1: Upsert all active defect clusters
        foreach (ClusteredDefect cluster in clusters)
        {
            activeDefectIds.Add(cluster.Id);

            if (existingDefects.TryGetValue(cluster.Id, out RailDefect? defect))
            {
                defect.UpdateSummary(
                    cluster.ChainageM,
                    cluster.Lat,
                    cluster.Lon,
                    cluster.Confidence,
                    cluster.PassCount,
                    cluster.FirstSeenUtc,
                    cluster.LastSeenUtc,
                    cluster.IsConfirmed,
                    nowWallUtc);
            }
            else
            {
                db.RailDefects.Add(new RailDefect(
                    cluster.Id,
                    cluster.ChainageM,
                    cluster.Lat,
                    cluster.Lon,
                    cluster.Confidence,
                    cluster.PassCount,
                    cluster.FirstSeenUtc,
                    cluster.LastSeenUtc,
                    cluster.IsConfirmed,
                    nowWallUtc));
            }
        }

        // Step 2: Upsert / relocalize measurements pointing to active defect clusters
        HashSet<long> seenRailRecordIds = [];
        foreach (ClusteredDefect cluster in clusters)
        {
            foreach (ClusteredMeasurement m in cluster.Measurements)
            {
                if (!seenRailRecordIds.Add(m.RailRecordId))
                {
                    continue;
                }

                if (_flaggedImpactRecordIds.Add(m.RailRecordId))
                {
                    newlyFlaggedRailIds.Add(m.RailRecordId);
                }

                if (existingMeasurements.TryGetValue(m.RailRecordId, out DefectMeasurement? existing))
                {
                    existing.Relocalize(
                        cluster.Id,
                        m.ImpactTimeUtc,
                        m.EstimatedChainageM,
                        m.PositionUncertaintyM,
                        m.PositionSource,
                        m.SpeedKmh);
                }
                else
                {
                    db.DefectMeasurements.Add(new DefectMeasurement(
                        id: Guid.NewGuid(),
                        defectId: cluster.Id,
                        railRecordId: m.RailRecordId,
                        impactTimeUtc: m.ImpactTimeUtc,
                        estimatedChainageM: m.EstimatedChainageM,
                        positionUncertaintyM: m.PositionUncertaintyM,
                        positionSource: m.PositionSource,
                        direction: m.Direction,
                        speedKmh: m.SpeedKmh,
                        sessionId: m.SessionId,
                        passKey: m.PassKey,
                        peakRawZ: m.PeakRawZ,
                        maxMicroRmsZ: m.MaxMicroRmsZ,
                        rmsZ: m.RmsZ,
                        impactScore: m.ImpactScore,
                        isSaturated: m.IsSaturated));
                }
            }
        }

        // Flush defect upserts & measurement relocalizations BEFORE removing merged/obsolete clusters
        // so ON DELETE CASCADE never removes a relocalized measurement!
        await db.SaveChangesAsync(cancellationToken);

        foreach ((Guid defectId, RailDefect existingDefect) in existingDefects)
        {
            if (!activeDefectIds.Contains(defectId))
            {
                db.RailDefects.Remove(existingDefect);
            }
        }

        if (newlyFlaggedRailIds.Count > 0)
        {
            await db.RailTelemetryRecords
                .Where(r => newlyFlaggedRailIds.Contains(r.Id))
                .ExecuteUpdateAsync(
                    setters => setters
                        .SetProperty(r => r.IsImpactCandidate, true)
                        .SetProperty(r => r.IsProcessed, true),
                    cancellationToken);
        }
    }

    public void Dispose()
    {
        _gate.Dispose();
        _persistGate.Dispose();
    }
}
