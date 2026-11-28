using DsRail.Domain.Enums;
using DsRail.Domain.Geo;
using DsRail.Domain.ValueObjects;

namespace DsRail.Domain.Algorithms;

public readonly record struct LocalizedPosition(
    DateTime ImpactTimeUtc,
    double AntennaChainageM,
    double SensorChainageM,
    double SpeedMs,
    TravelDirection Direction,
    PositionSource Source,
    double UncertaintyM,
    bool IsFinalized);

/// <summary>
/// Resolves historical train antenna and rail-sensor chainage at any sensor timestamp.
/// Uses direct GPS interpolation when GPS coverage exists, and retroactive anchor-to-anchor
/// normalized RMS speed integration across tunnels and GPS outages (anchoring at both GPS portals
/// and underground station departures detected via rail session_id increments).
/// </summary>
public sealed class TrajectoryResolver
{
    private const double DirectGpsMaxGapS = 6.0;
    private const double RetentionHours = 6.0;
    private const double StationAnchorUncertaintyM = 9.0;
    private const double BridgeRelativeError = 0.018; // ~1.8% of anchor-to-anchor span at midpoint

    private readonly RailLine _line;
    private readonly List<RailSample> _railSamples = [];
    private readonly Dictionary<long, DateTime> _sessionFirstSensorTs = [];
    private readonly List<SpatialAnchor> _stationAnchors = [];

    public TrajectoryResolver(RailLine line)
    {
        _line = line ?? throw new ArgumentNullException(nameof(line));
    }

    public IReadOnlyList<SpatialAnchor> StationAnchors => _stationAnchors;

    /// <summary>
    /// Records every rail motion record (in any arrival order) so historical tunnel/outage
    /// segments can be integrated and normalized retroactively.
    /// </summary>
    public void AddRailSample(DateTime sensorTsUtc, long sessionId, long sequence, double rmsX, double rmsY)
    {
        DateTime utc = DateTime.SpecifyKind(sensorTsUtc, DateTimeKind.Utc);
        double proxy = ClockSyncEstimator.ComputeVibrationProxy(rmsX, rmsY);
        if (!double.IsFinite(proxy))
        {
            return;
        }

        int idx = BinarySearchRail(utc);
        if (idx < 0)
        {
            _railSamples.Insert(~idx, new RailSample(utc, sessionId, sequence, proxy));
            TrimOldRailSamples();
        }

        // Track earliest known timestamp (departure start) of each session_id
        if (!_sessionFirstSensorTs.TryGetValue(sessionId, out DateTime existing) || utc < existing)
        {
            _sessionFirstSensorTs[sessionId] = utc;
        }
    }

    /// <summary>
    /// Rebuilds the chronologically ordered list of underground/outage station departure anchors
    /// by propagating station indices across consecutive session_id increments from known GPS fixes.
    /// </summary>
    public void RebuildStationAnchors(GpsFixProcessor gps, ClockSyncEstimate clockSync)
    {
        _stationAnchors.Clear();
        if (_sessionFirstSensorTs.Count == 0 || gps.Timeline.Count == 0)
        {
            return;
        }

        List<KeyValuePair<long, DateTime>> orderedSessions = _sessionFirstSensorTs
            .OrderBy(kv => kv.Key)
            .ToList();

        int? prevStationIdx = null;
        TravelDirection currentDirection = gps.Timeline[0].Direction;
        long? prevSessionId = null;

        for (int i = 0; i < orderedSessions.Count; i++)
        {
            long sessionId = orderedSessions[i].Key;
            DateTime depGpsUtc = clockSync.ToGpsUtc(orderedSessions[i].Value);

            // Check if a nearby accepted GPS fix directly identifies this departure station
            if (TryFindNearestGps(gps.Timeline, depGpsUtc, maxDeltaS: 20.0, out AcceptedGpsPoint nearGps))
            {
                Station nearestStation = _line.FindNearestStation(nearGps.FilteredChainageM);
                if (Math.Abs(nearestStation.ChainageM - nearGps.FilteredChainageM) <= 220.0)
                {
                    prevStationIdx = nearestStation.Index;
                    currentDirection = nearGps.Direction;
                    prevSessionId = sessionId;
                    _stationAnchors.Add(new SpatialAnchor(depGpsUtc, nearestStation.ChainageM, currentDirection, StationAnchorUncertaintyM, IsGps: false));
                    continue;
                }

                // GPS was available nearby even if mid-segment: refresh direction
                currentDirection = nearGps.Direction;
            }

            // Inside a tunnel or GPS outage: propagate sequentially from previous station departure!
            if (prevStationIdx.HasValue && prevSessionId.HasValue)
            {
                long sessionDelta = sessionId - prevSessionId.Value;
                if (sessionDelta is >= 1 and <= 6)
                {
                    int idx = prevStationIdx.Value;
                    TravelDirection dir = currentDirection;

                    for (long step = 0; step < sessionDelta; step++)
                    {
                        int candidate = idx + dir.Sign();
                        if (candidate < 0)
                        {
                            dir = TravelDirection.Gebze;
                            candidate = 1;
                        }
                        else if (candidate >= _line.Stations.Count)
                        {
                            dir = TravelDirection.Halkali;
                            candidate = _line.Stations.Count - 2;
                        }

                        idx = candidate;
                    }

                    // If arrived at a terminal station, departure starts in the opposite direction
                    if (idx == 0 && dir == TravelDirection.Halkali)
                    {
                        dir = TravelDirection.Gebze;
                    }
                    else if (idx == _line.Stations.Count - 1 && dir == TravelDirection.Gebze)
                    {
                        dir = TravelDirection.Halkali;
                    }

                    Station departed = _line.Stations[idx];
                    prevStationIdx = departed.Index;
                    currentDirection = dir;
                    prevSessionId = sessionId;

                    _stationAnchors.Add(new SpatialAnchor(
                        depGpsUtc,
                        departed.ChainageM,
                        currentDirection,
                        StationAnchorUncertaintyM,
                        IsGps: false));
                }
            }
        }
    }

    /// <summary>
    /// Resolves antenna and rail-sensor chainage at <paramref name="impactSensorUtc"/>.
    /// Applies the physical -47.5 m Halkalı-side sensor offset in both travel directions.
    /// </summary>
    public bool TryResolveImpactPosition(
        DateTime impactSensorUtc,
        GpsFixProcessor gps,
        ClockSyncEstimate clockSync,
        RmsSpeedCalibration speedModel,
        TrainState? fallbackLiveState,
        out LocalizedPosition position)
    {
        DateTime sensorUtc = DateTime.SpecifyKind(impactSensorUtc, DateTimeKind.Utc);
        DateTime impactGpsUtc = clockSync.ToGpsUtc(sensorUtc);

        // Tier 1: Direct bracketed GPS interpolation (highest precision, ~5-8 m)
        if (gps.TryInterpolatePosition(impactGpsUtc, DirectGpsMaxGapS, out double gpsAntennaS, out double gpsSpeedMs, out TravelDirection gpsDir, out double gpsUncM))
        {
            double sensorS = ToSensorChainage(gpsAntennaS);
            // Clock uncertainty penalty if clock sync is not yet calibrated
            double totalUncM = clockSync.IsCalibrated
                ? gpsUncM
                : Math.Sqrt((gpsUncM * gpsUncM) + Math.Pow(Math.Max(gpsSpeedMs, 5.0) * 2.5, 2));

            position = new LocalizedPosition(
                ImpactTimeUtc: impactGpsUtc,
                AntennaChainageM: gpsAntennaS,
                SensorChainageM: sensorS,
                SpeedMs: gpsSpeedMs,
                Direction: gpsDir,
                Source: PositionSource.Gps,
                UncertaintyM: Math.Round(totalUncM, 2),
                IsFinalized: clockSync.IsCalibrated);
            return true;
        }

        // Tier 2: Retroactive normalized anchor-to-anchor RMS speed integration (tunnels & GPS outages)
        if (TryResolveBracketedEstimate(impactGpsUtc, gps.Timeline, clockSync, speedModel, out position))
        {
            return true;
        }

        // Tier 3: Unbracketed live estimate fallback (train still inside active tunnel/outage -> not finalized yet)
        if (fallbackLiveState is not null && Math.Abs((impactGpsUtc - fallbackLiveState.TimestampUtc).TotalSeconds) <= 15.0)
        {
            double antennaS = fallbackLiveState.ChainageM;
            position = new LocalizedPosition(
                ImpactTimeUtc: impactGpsUtc,
                AntennaChainageM: antennaS,
                SensorChainageM: ToSensorChainage(antennaS),
                SpeedMs: fallbackLiveState.SpeedKmh / 3.6,
                Direction: fallbackLiveState.Direction,
                Source: PositionSource.Estimate,
                UncertaintyM: Math.Round(Math.Max(fallbackLiveState.UncertaintyM, 25.0), 2),
                IsFinalized: false);
            return true;
        }

        position = default;
        return false;
    }

    public double ToSensorChainage(double antennaChainageM) =>
        Math.Clamp(antennaChainageM - DomainConstants.SensorOffsetFromAntennaM, 0.0, _line.LengthM);

    private bool TryResolveBracketedEstimate(
        DateTime impactGpsUtc,
        IReadOnlyList<AcceptedGpsPoint> gpsTimeline,
        ClockSyncEstimate clockSync,
        RmsSpeedCalibration speedModel,
        out LocalizedPosition position)
    {
        position = default;

        bool hasLeft = TryFindBracketingAnchor(impactGpsUtc, gpsTimeline, before: true, out SpatialAnchor left);
        bool hasRight = TryFindBracketingAnchor(impactGpsUtc, gpsTimeline, before: false, out SpatialAnchor right);
        if (!hasLeft || !hasRight)
        {
            return false;
        }

        double spanS = (right.Utc - left.Utc).TotalSeconds;
        if (spanS <= 0.5 || spanS > 1200.0)
        {
            return false;
        }

        double signedDeltaM = right.ChainageM - left.ChainageM;
        double trueDistM = Math.Abs(signedDeltaM);
        TravelDirection direction = trueDistM >= 5.0
            ? (signedDeltaM >= 0.0 ? TravelDirection.Gebze : TravelDirection.Halkali)
            : left.Direction;

        // Integrate RMS-derived speed profile across [left.Utc, right.Utc] and compute fraction at impactGpsUtc
        double totalRawDistM = 0.0;
        double distToImpactM = 0.0;
        double impactSpeedMs = 0.0;

        DateTime leftSensor = clockSync.ToSensorUtc(left.Utc);
        DateTime rightSensor = clockSync.ToSensorUtc(right.Utc);
        DateTime impactSensor = clockSync.ToSensorUtc(impactGpsUtc);

        int startIdx = LowerBoundRail(leftSensor.AddSeconds(-1.5));
        int endIdx = LowerBoundRail(rightSensor.AddSeconds(1.5));

        int usedSamples = 0;
        for (int i = startIdx; i < Math.Min(endIdx, _railSamples.Count); i++)
        {
            RailSample sample = _railSamples[i];
            DateTime segStart = sample.SensorTsUtc;
            DateTime segEnd = sample.SensorTsUtc.AddSeconds(1.0);

            // Stationary 10s gaps have zero motion between emissions -> only each active 1s window moves
            DateTime clipStart = segStart > leftSensor ? segStart : leftSensor;
            DateTime clipEnd = segEnd < rightSensor ? segEnd : rightSensor;
            double dt = (clipEnd - clipStart).TotalSeconds;
            if (dt <= 0.0)
            {
                continue;
            }

            double vEst = speedModel.EstimateSpeedMs(sample.RmsProxy);
            double ds = vEst * dt;
            totalRawDistM += ds;
            usedSamples++;

            if (clipEnd <= impactSensor)
            {
                distToImpactM += ds;
            }
            else if (clipStart < impactSensor)
            {
                double partialDt = (impactSensor - clipStart).TotalSeconds;
                distToImpactM += vEst * partialDt;
                impactSpeedMs = vEst;
            }
        }

        double progressFraction;
        double scalePenalty = 1.0;
        if (totalRawDistM >= 20.0 && trueDistM >= 20.0)
        {
            double lambda = trueDistM / totalRawDistM;
            progressFraction = Math.Clamp(distToImpactM / totalRawDistM, 0.0, 1.0);
            if (impactSpeedMs > 0.0)
            {
                impactSpeedMs = Math.Clamp(impactSpeedMs * lambda, 0.0, 30.0);
            }

            // If scale factor is far from 1.0 (e.g., partial rail outage), widen uncertainty accordingly
            if (lambda is < 0.65 or > 1.55)
            {
                scalePenalty = 2.0;
            }
        }
        else
        {
            // Fallback to simple time interpolation if rail coverage was missing inside the outage
            progressFraction = Math.Clamp((impactGpsUtc - left.Utc).TotalSeconds / spanS, 0.0, 1.0);
            impactSpeedMs = trueDistM / spanS;
            scalePenalty = 3.0;
        }

        double antennaChainageM = Math.Clamp(left.ChainageM + (signedDeltaM * progressFraction), 0.0, _line.LengthM);
        double sensorChainageM = ToSensorChainage(antennaChainageM);

        // Brownian-bridge uncertainty peaks at midpoint (f = 0.5) and shrinks to anchor uncertainty at portals/stations
        double bridgeShape = Math.Sqrt(Math.Max(0.0, progressFraction * (1.0 - progressFraction)));
        double anchorUnc = Math.Max(left.UncertaintyM, right.UncertaintyM);
        double bridgeErrorM = BridgeRelativeError * trueDistM * bridgeShape * scalePenalty;
        double totalUncM = Math.Clamp(Math.Sqrt((anchorUnc * anchorUnc) + (bridgeErrorM * bridgeErrorM)), 8.0, 120.0);

        bool isFinalized = clockSync.IsCalibrated && usedSamples >= 3;
        position = new LocalizedPosition(
            ImpactTimeUtc: impactGpsUtc,
            AntennaChainageM: antennaChainageM,
            SensorChainageM: sensorChainageM,
            SpeedMs: impactSpeedMs,
            Direction: direction,
            Source: PositionSource.Estimate,
            UncertaintyM: Math.Round(totalUncM, 2),
            IsFinalized: isFinalized);
        return true;
    }

    private bool TryFindBracketingAnchor(
        DateTime targetUtc,
        IReadOnlyList<AcceptedGpsPoint> gpsTimeline,
        bool before,
        out SpatialAnchor best)
    {
        bool found = false;
        best = default;

        // Candidate 1: closest GPS fix on the requested side
        if (TryFindGpsOnSide(gpsTimeline, targetUtc, before, out AcceptedGpsPoint gpsPt))
        {
            best = new SpatialAnchor(gpsPt.RecordedAtUtc, gpsPt.FilteredChainageM, gpsPt.Direction, 6.0, IsGps: true);
            found = true;
        }

        // Candidate 2: closest underground/station departure anchor on the requested side
        for (int i = 0; i < _stationAnchors.Count; i++)
        {
            SpatialAnchor a = _stationAnchors[i];
            bool onSide = before ? a.Utc <= targetUtc : a.Utc >= targetUtc;
            if (!onSide)
            {
                continue;
            }

            if (!found || (before ? a.Utc > best.Utc : a.Utc < best.Utc))
            {
                best = a;
                found = true;
            }
        }

        return found;
    }

    private static bool TryFindGpsOnSide(
        IReadOnlyList<AcceptedGpsPoint> timeline,
        DateTime targetUtc,
        bool before,
        out AcceptedGpsPoint point)
    {
        point = default;
        if (timeline.Count == 0)
        {
            return false;
        }

        int lo = 0;
        int hi = timeline.Count - 1;
        while (lo <= hi)
        {
            int mid = lo + ((hi - lo) / 2);
            int cmp = timeline[mid].RecordedAtUtc.CompareTo(targetUtc);
            if (cmp == 0)
            {
                point = timeline[mid];
                return true;
            }

            if (cmp < 0)
            {
                lo = mid + 1;
            }
            else
            {
                hi = mid - 1;
            }
        }

        if (before)
        {
            if (hi >= 0)
            {
                point = timeline[hi];
                return true;
            }

            return false;
        }

        if (lo < timeline.Count)
        {
            point = timeline[lo];
            return true;
        }

        return false;
    }

    private static bool TryFindNearestGps(
        IReadOnlyList<AcceptedGpsPoint> timeline,
        DateTime targetUtc,
        double maxDeltaS,
        out AcceptedGpsPoint nearest)
    {
        nearest = default;
        if (timeline.Count == 0)
        {
            return false;
        }

        bool hasBefore = TryFindGpsOnSide(timeline, targetUtc, before: true, out AcceptedGpsPoint beforePt);
        bool hasAfter = TryFindGpsOnSide(timeline, targetUtc, before: false, out AcceptedGpsPoint afterPt);

        double bestDelta = double.PositiveInfinity;
        if (hasBefore)
        {
            double d = Math.Abs((targetUtc - beforePt.RecordedAtUtc).TotalSeconds);
            if (d <= maxDeltaS && d < bestDelta)
            {
                bestDelta = d;
                nearest = beforePt;
            }
        }

        if (hasAfter)
        {
            double d = Math.Abs((afterPt.RecordedAtUtc - targetUtc).TotalSeconds);
            if (d <= maxDeltaS && d < bestDelta)
            {
                bestDelta = d;
                nearest = afterPt;
            }
        }

        return double.IsFinite(bestDelta);
    }

    private int BinarySearchRail(DateTime sensorTsUtc)
    {
        int lo = 0;
        int hi = _railSamples.Count - 1;
        while (lo <= hi)
        {
            int mid = lo + ((hi - lo) / 2);
            int cmp = _railSamples[mid].SensorTsUtc.CompareTo(sensorTsUtc);
            if (cmp == 0)
            {
                return mid;
            }

            if (cmp < 0)
            {
                lo = mid + 1;
            }
            else
            {
                hi = mid - 1;
            }
        }

        return ~lo;
    }

    private int LowerBoundRail(DateTime sensorTsUtc)
    {
        int idx = BinarySearchRail(sensorTsUtc);
        return idx >= 0 ? idx : ~idx;
    }

    private void TrimOldRailSamples()
    {
        if (_railSamples.Count < 25_000)
        {
            return;
        }

        DateTime cutoff = _railSamples[^1].SensorTsUtc.AddHours(-RetentionHours);
        int removeCount = 0;
        while (removeCount < _railSamples.Count && _railSamples[removeCount].SensorTsUtc < cutoff)
        {
            removeCount++;
        }

        if (removeCount > 500)
        {
            _railSamples.RemoveRange(0, removeCount);
        }
    }

    public readonly record struct SpatialAnchor(
        DateTime Utc,
        double ChainageM,
        TravelDirection Direction,
        double UncertaintyM,
        bool IsGps);

    private readonly record struct RailSample(
        DateTime SensorTsUtc,
        long SessionId,
        long Sequence,
        double RmsProxy);
}
