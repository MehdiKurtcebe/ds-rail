using DsRail.Domain.Geo;
using DsRail.Domain.ValueObjects;

namespace DsRail.Domain.Algorithms;

public readonly record struct EngineUpdateSummary(
    bool TrainStateChanged,
    bool ClockSyncChanged,
    bool DefectsChanged);

/// <summary>
/// Pure-domain real-time telemetry processing engine coordinating GPS filtering, automatic clock
/// offset/drift estimation, tunnel-aware train localization, speed-normalized impact detection,
/// retroactive trajectory smoothing, and spatial rail defect clustering.
/// </summary>
public sealed class TelemetryProcessingEngine
{
    private const double ClockShiftRelocalizeThresholdS = 0.12;
    private const double BidirectionalResidualApplyThresholdS = 0.04;

    private readonly TrainTracker _tracker;
    private readonly ImpactDetector _impactDetector;
    private readonly TrajectoryResolver _trajectoryResolver;
    private readonly DefectClusterer _clusterer;

    private readonly Dictionary<long, PendingImpact> _impactsByRecordId = [];
    private readonly Dictionary<long, LocalizedImpactRecord> _localizedByRecordId = [];

    private IReadOnlyList<ClusteredDefect> _allClusters = [];
    private IReadOnlyList<ClusteredDefect> _confirmedDefects = [];
    private ClockSyncEstimate _lastRelocalizedClock = ClockSyncEstimate.Unsynchronized;
    private bool _hasUnfinalizedImpacts;
    private bool _wasInGpsOutage;
    private long? _lastSessionIdSeen;
    private int _lastBidirectionalGpsMeasurementCount;

    public TelemetryProcessingEngine(RailLine line)
    {
        ArgumentNullException.ThrowIfNull(line);
        _tracker = new TrainTracker(line);
        _impactDetector = new ImpactDetector();
        _trajectoryResolver = new TrajectoryResolver(line);
        _clusterer = new DefectClusterer(line);
    }

    public TrainState? CurrentTrainState => _tracker.CurrentState;
    public ClockSyncEstimate CurrentClockSync => _tracker.CurrentClockSync;
    public RmsSpeedCalibration CurrentSpeedModel => _tracker.CurrentSpeedModel;
    public IReadOnlyList<ClusteredDefect> AllClusters => _allClusters;
    public IReadOnlyList<ClusteredDefect> ConfirmedDefects => _confirmedDefects;
    public int TrackedImpactCount => _impactsByRecordId.Count;

    public EngineUpdateSummary ProcessGps(GpsObservation observation)
    {
        ClockSyncEstimate clockBefore = _tracker.CurrentClockSync;
        TrainState? stateBefore = _tracker.CurrentState;

        GpsFixResult gpsResult = _tracker.ProcessGps(observation);
        if (gpsResult.IsOutlier)
        {
            return new EngineUpdateSummary(false, false, false);
        }

        bool trainChanged = _tracker.CurrentState != stateBefore;
        bool clockChanged = HasClockChangedSignificantly(clockBefore, _tracker.CurrentClockSync);
        bool recoveredFromOutage = _wasInGpsOutage;
        _wasInGpsOutage = false;

        bool defectsChanged = false;
        if (_impactsByRecordId.Count > 0 &&
            (ShouldRelocalizeForClockChange() || _hasUnfinalizedImpacts || recoveredFromOutage || !gpsResult.IsNewerThanLatest))
        {
            defectsChanged = RelocalizeAndRecluster();
        }

        return new EngineUpdateSummary(trainChanged, clockChanged, defectsChanged);
    }

    public EngineUpdateSummary ProcessRail(RailSignalInput input)
    {
        ClockSyncEstimate clockBefore = _tracker.CurrentClockSync;
        TrainState? stateBefore = _tracker.CurrentState;

        DateTime sensorTs = DateTime.SpecifyKind(input.SensorTsUtc, DateTimeKind.Utc);
        _trajectoryResolver.AddRailSample(sensorTs, input.SessionId, input.Sequence, input.RmsX, input.RmsY);

        TrainState? stateAfter = _tracker.ProcessRail(new RailMotionObservation(
            sensorTs,
            input.SessionId,
            input.Sequence,
            input.RmsX,
            input.RmsY,
            input.RmsZ));

        if (stateAfter is { Source: Enums.PositionSource.Estimate })
        {
            _wasInGpsOutage = true;
        }

        bool sessionAdvanced = _lastSessionIdSeen.HasValue && input.SessionId > _lastSessionIdSeen.Value;
        if (!_lastSessionIdSeen.HasValue || input.SessionId > _lastSessionIdSeen.Value)
        {
            _lastSessionIdSeen = input.SessionId;
        }

        bool trainChanged = stateAfter != stateBefore;
        bool clockChanged = HasClockChangedSignificantly(clockBefore, _tracker.CurrentClockSync);

        ImpactDetectionResult detection = _impactDetector.Evaluate(input);
        bool impactAdded = false;

        if (detection.IsImpactCandidate && !_impactsByRecordId.ContainsKey(input.RailRecordId))
        {
            DateTime impactSensorUtc = sensorTs.AddMilliseconds(Math.Clamp(input.PeakOffsetZ, 0, DomainConstants.SampleRateHz - 1));
            _impactsByRecordId[input.RailRecordId] = new PendingImpact(
                RailRecordId: input.RailRecordId,
                SensorImpactUtc: impactSensorUtc,
                SessionId: input.SessionId,
                PeakRawZ: input.PeakRawZ,
                MaxMicroRmsZ: input.MaxMicroRmsZ,
                RmsZ: input.RmsZ,
                ImpactScore: detection.ImpactScore,
                IsSaturated: detection.IsSaturated);
            impactAdded = true;
        }

        bool defectsChanged = false;
        if (impactAdded || (sessionAdvanced && _hasUnfinalizedImpacts) || ShouldRelocalizeForClockChange())
        {
            defectsChanged = RelocalizeAndRecluster();
        }

        return new EngineUpdateSummary(trainChanged, clockChanged, defectsChanged);
    }

    /// <summary>
    /// Forces a full retroactive re-localization and re-clustering pass (useful after bulk backfill).
    /// </summary>
    public bool ForceRecluster() => RelocalizeAndRecluster();

    private bool RelocalizeAndRecluster()
    {
        if (_impactsByRecordId.Count == 0)
        {
            return false;
        }

        ClockSyncEstimate clock = _tracker.CurrentClockSync;
        RmsSpeedCalibration speedModel = _tracker.CurrentSpeedModel;
        _trajectoryResolver.RebuildStationAnchors(_tracker.GpsProcessor, clock);

        bool anyChanged = false;
        bool stillUnfinalized = false;

        foreach (PendingImpact pending in _impactsByRecordId.Values)
        {
            if (!_trajectoryResolver.TryResolveImpactPosition(
                pending.SensorImpactUtc,
                _tracker.GpsProcessor,
                clock,
                speedModel,
                _tracker.CurrentState,
                out LocalizedPosition pos))
            {
                stillUnfinalized = true;
                continue;
            }

            if (!pos.IsFinalized)
            {
                stillUnfinalized = true;
            }

            LocalizedImpactRecord record = new(
                RailRecordId: pending.RailRecordId,
                SensorImpactUtc: pending.SensorImpactUtc,
                ImpactTimeUtc: pos.ImpactTimeUtc,
                SensorChainageM: pos.SensorChainageM,
                PositionUncertaintyM: pos.UncertaintyM,
                PositionSource: pos.Source,
                Direction: pos.Direction,
                SpeedKmh: pos.SpeedMs * 3.6,
                SessionId: pending.SessionId,
                PeakRawZ: pending.PeakRawZ,
                MaxMicroRmsZ: pending.MaxMicroRmsZ,
                RmsZ: pending.RmsZ,
                ImpactScore: pending.ImpactScore,
                IsSaturated: pending.IsSaturated,
                IsFinalized: pos.IsFinalized);

            if (!_localizedByRecordId.TryGetValue(pending.RailRecordId, out LocalizedImpactRecord? prev) ||
                Math.Abs(prev.SensorChainageM - record.SensorChainageM) >= 0.5 ||
                prev.IsFinalized != record.IsFinalized)
            {
                _localizedByRecordId[pending.RailRecordId] = record;
                anyChanged = true;
            }
        }

        _hasUnfinalizedImpacts = stillUnfinalized;
        _lastRelocalizedClock = clock;

        if (!anyChanged && _allClusters.Count > 0)
        {
            return false;
        }

        IReadOnlyList<ClusteredDefect> clusters = _clusterer.Recluster(_localizedByRecordId.Values.ToList());

        // Optional Stage C fine bidirectional residual clock check (only triggered when new GPS measurements arrive)
        int bidirGpsCount = clusters
            .Where(c => c.IsConfirmed)
            .Sum(c => c.Measurements.Count(m => m.PositionSource == Enums.PositionSource.Gps));

        if (bidirGpsCount > _lastBidirectionalGpsMeasurementCount)
        {
            double? residualS = DefectClusterer.EstimateBidirectionalClockResidualSeconds(clusters);
            if (residualS.HasValue)
            {
                _lastBidirectionalGpsMeasurementCount = bidirGpsCount;
                if (Math.Abs(residualS.Value) >= BidirectionalResidualApplyThresholdS)
                {
                    _tracker.ClockSync.ApplyBidirectionalResidual(residualS.Value * 0.4);
                    clock = _tracker.CurrentClockSync;
                    _lastRelocalizedClock = clock;
                    _trajectoryResolver.RebuildStationAnchors(_tracker.GpsProcessor, clock);

                    foreach (PendingImpact pending in _impactsByRecordId.Values)
                    {
                        if (_trajectoryResolver.TryResolveImpactPosition(
                            pending.SensorImpactUtc,
                            _tracker.GpsProcessor,
                            clock,
                            speedModel,
                            _tracker.CurrentState,
                            out LocalizedPosition refined))
                        {
                            _localizedByRecordId[pending.RailRecordId] = new LocalizedImpactRecord(
                                RailRecordId: pending.RailRecordId,
                                SensorImpactUtc: pending.SensorImpactUtc,
                                ImpactTimeUtc: refined.ImpactTimeUtc,
                                SensorChainageM: refined.SensorChainageM,
                                PositionUncertaintyM: refined.UncertaintyM,
                                PositionSource: refined.Source,
                                Direction: refined.Direction,
                                SpeedKmh: refined.SpeedMs * 3.6,
                                SessionId: pending.SessionId,
                                PeakRawZ: pending.PeakRawZ,
                                MaxMicroRmsZ: pending.MaxMicroRmsZ,
                                RmsZ: pending.RmsZ,
                                ImpactScore: pending.ImpactScore,
                                IsSaturated: pending.IsSaturated,
                                IsFinalized: refined.IsFinalized);
                        }
                    }

                    clusters = _clusterer.Recluster(_localizedByRecordId.Values.ToList());
                }
            }
        }

        _allClusters = clusters;
        _confirmedDefects = clusters.Where(c => c.IsConfirmed).ToList();
        return true;
    }

    private bool ShouldRelocalizeForClockChange()
    {
        ClockSyncEstimate current = _tracker.CurrentClockSync;
        if (!current.IsCalibrated)
        {
            return false;
        }

        if (!_lastRelocalizedClock.IsCalibrated)
        {
            return true;
        }

        return Math.Abs(current.OffsetSeconds - _lastRelocalizedClock.OffsetSeconds) >= ClockShiftRelocalizeThresholdS ||
               Math.Abs(current.DriftPpm - _lastRelocalizedClock.DriftPpm) >= 15.0;
    }

    private static bool HasClockChangedSignificantly(ClockSyncEstimate before, ClockSyncEstimate after) =>
        before.IsCalibrated != after.IsCalibrated ||
        Math.Abs(before.OffsetSeconds - after.OffsetSeconds) >= 0.05 ||
        Math.Abs(before.DriftPpm - after.DriftPpm) >= 5.0;

    private readonly record struct PendingImpact(
        long RailRecordId,
        DateTime SensorImpactUtc,
        long SessionId,
        int PeakRawZ,
        double MaxMicroRmsZ,
        double RmsZ,
        double ImpactScore,
        bool IsSaturated);
}
