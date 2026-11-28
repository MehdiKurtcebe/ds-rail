using DsRail.Domain.Enums;
using DsRail.Domain.Geo;
using DsRail.Domain.ValueObjects;

namespace DsRail.Domain.Algorithms;

public readonly record struct RailMotionObservation(
    DateTime SensorTsUtc,
    long SessionId,
    long Sequence,
    double RmsX,
    double RmsY,
    double RmsZ);

/// <summary>
/// Tracks live train position along the Marmaray line by fusing GPS fixes with rail vibration telemetry.
/// During GPS outages and inside the 12.4 km Bosphorus tunnel, switches to "estimate" mode using
/// self-calibrated RMS speed integration plus exact station departure anchoring via rail session_id increments.
/// </summary>
public sealed class TrainTracker
{
    private const double GpsFreshnessThresholdS = 3.0;
    private const double MaxAccelMs2 = 1.25;
    private const double MaxDecelMs2 = 1.6;
    private const double TunnelSpeedCapMs = 23.0; // ~82.8 km/h
    private const double StationSnapProximityM = 160.0;
    private const double StationAnchorUncertaintyM = 10.0;
    private const double DistanceUncertaintyRate = 0.09; // ~9% of dead-reckoned distance since anchor
    private const double MaxUncertaintyM = 500.0;

    private readonly RailLine _line;
    private readonly GpsFixProcessor _gps;
    private readonly ClockSyncEstimator _clockSync;

    private TrainState? _currentState;
    private DateTime? _lastGpsUtc;
    private DateTime? _lastLiveRailGpsUtc;
    private long? _lastLiveSessionId;
    private int _lastStationIndex;
    private bool _hasStationReference;

    // Dead-reckoning state during GPS absence
    private double _estChainageM;
    private double _estSpeedMs;
    private TravelDirection _estDirection = TravelDirection.Gebze;
    private double _anchorUncertaintyM = 6.0;
    private double _distanceSinceAnchorM;
    private DateTime? _lastClockSyncTriggerUtc;

    public TrainTracker(RailLine line, GpsFixProcessor? gpsProcessor = null, ClockSyncEstimator? clockSync = null)
    {
        _line = line ?? throw new ArgumentNullException(nameof(line));
        _gps = gpsProcessor ?? new GpsFixProcessor(line);
        _clockSync = clockSync ?? new ClockSyncEstimator();
    }

    public TrainState? CurrentState => _currentState;
    public ClockSyncEstimate CurrentClockSync => _clockSync.CurrentEstimate;
    public RmsSpeedCalibration CurrentSpeedModel => _clockSync.SpeedModel;
    public GpsFixProcessor GpsProcessor => _gps;
    public ClockSyncEstimator ClockSync => _clockSync;

    public GpsFixResult ProcessGps(GpsObservation observation)
    {
        GpsFixResult result = _gps.Process(observation);
        if (result.IsOutlier)
        {
            return result;
        }

        // Periodically refresh clock sync from GPS + Rail timelines
        MaybeUpdateClockSync(result.RecordedAtUtc);

        if (!result.IsNewerThanLatest)
        {
            return result;
        }

        _lastGpsUtc = result.RecordedAtUtc;
        _estChainageM = result.FilteredChainageM;
        _estSpeedMs = result.SpeedMs;
        _estDirection = result.Direction;
        _anchorUncertaintyM = result.UncertaintyM;
        _distanceSinceAnchorM = 0.0;

        UpdateStationReferenceFromPosition(_estChainageM, _estDirection);

        GeoPoint pos = _line.PositionAt(_estChainageM);
        _currentState = new TrainState(
            TimestampUtc: result.RecordedAtUtc,
            ChainageM: Math.Round(_estChainageM, 2),
            Lat: Math.Round(pos.Lat, 7),
            Lon: Math.Round(pos.Lon, 7),
            SpeedKmh: Math.Round(_estSpeedMs * 3.6, 2),
            Direction: _estDirection,
            Source: PositionSource.Gps,
            UncertaintyM: Math.Round(result.UncertaintyM, 2));

        return result;
    }

    public TrainState? ProcessRail(RailMotionObservation observation)
    {
        DateTime sensorUtc = DateTime.SpecifyKind(observation.SensorTsUtc, DateTimeKind.Utc);
        _clockSync.AddRailObservation(sensorUtc, observation.RmsX, observation.RmsY);

        DateTime gpsUtc = _clockSync.CurrentEstimate.ToGpsUtc(sensorUtc);
        MaybeUpdateClockSync(gpsUtc);

        // Recompute corrected UTC in case clock sync just updated
        gpsUtc = _clockSync.CurrentEstimate.ToGpsUtc(sensorUtc);

        // Ignore out-of-order historical rail records for live train position (already added to ClockSync buffer!)
        if (_lastLiveRailGpsUtc.HasValue && gpsUtc <= _lastLiveRailGpsUtc.Value)
        {
            return _currentState;
        }

        double dt = _lastLiveRailGpsUtc.HasValue
            ? (gpsUtc - _lastLiveRailGpsUtc.Value).TotalSeconds
            : 1.0;

        bool sessionIncremented = _lastLiveSessionId.HasValue && observation.SessionId > _lastLiveSessionId.Value;
        _lastLiveSessionId = observation.SessionId;
        _lastLiveRailGpsUtc = gpsUtc;

        // If we haven't received a single GPS fix yet, wait until initial GPS anchors the train
        if (_currentState is null || !_lastGpsUtc.HasValue)
        {
            return _currentState;
        }

        // If GPS is still fresh (<= 3 s old), keep GPS as authoritative live source
        double gpsAgeS = (gpsUtc - _lastGpsUtc.Value).TotalSeconds;
        if (gpsAgeS <= GpsFreshnessThresholdS)
        {
            if (sessionIncremented)
            {
                Station nearest = _line.FindNearestStation(_estChainageM);
                _lastStationIndex = nearest.Index;
                _hasStationReference = true;
            }

            return _currentState;
        }

        // --- GPS Unavailable: Dead-Reckoning + Station Departure Anchoring ---
        double rmsProxy = ClockSyncEstimator.ComputeVibrationProxy(observation.RmsX, observation.RmsY);
        double rawEstSpeedMs = _clockSync.SpeedModel.EstimateSpeedMs(rmsProxy);

        // Stationary detection: either 10-second idle emission gap or RMS at idle baseline
        bool isStationaryGap = dt >= 4.5 && observation.Sequence > 0 && !sessionIncremented;
        bool isIdle = isStationaryGap || rawEstSpeedMs < 0.4;

        if (sessionIncremented)
        {
            AnchorOnStationDeparture();
        }
        else if (isIdle)
        {
            _estSpeedMs = 0.0;
            // If stationary very close to the upcoming station, hold smoothly near it
            // (do NOT advance _lastStationIndex until session_id actually increments on departure;
            // this distinguishes station arrivals from mid-segment red-signal holds!)
            Station? upcoming = _line.FindNextStation(_estChainageM, _estDirection, toleranceM: 5.0);
            if (upcoming is not null && Math.Abs(upcoming.ChainageM - _estChainageM) <= StationSnapProximityM)
            {
                _estChainageM = upcoming.ChainageM;
            }
        }
        else
        {
            double clampedDt = Math.Clamp(dt, 0.2, 5.0);
            double targetSpeed = _line.InTunnel(_estChainageM)
                ? Math.Min(rawEstSpeedMs, TunnelSpeedCapMs)
                : rawEstSpeedMs;

            // Smooth estimated speed within physical train acceleration/braking limits
            double maxUp = _estSpeedMs + (MaxAccelMs2 * clampedDt);
            double maxDown = Math.Max(0.0, _estSpeedMs - (MaxDecelMs2 * clampedDt));
            double nextSpeed = Math.Clamp(targetSpeed, maxDown, maxUp);

            double avgSpeed = 0.5 * (_estSpeedMs + nextSpeed);
            double ds = avgSpeed * clampedDt;
            double candidateChainage = _estChainageM + (_estDirection.Sign() * ds);

            // Prevent overshooting the next station before session_id increments
            Station? nextStation = GetExpectedNextStation();
            if (nextStation is not null)
            {
                if (_estDirection == TravelDirection.Gebze && candidateChainage > nextStation.ChainageM)
                {
                    candidateChainage = nextStation.ChainageM;
                }
                else if (_estDirection == TravelDirection.Halkali && candidateChainage < nextStation.ChainageM)
                {
                    candidateChainage = nextStation.ChainageM;
                }
            }

            candidateChainage = Math.Clamp(candidateChainage, 0.0, _line.LengthM);
            _distanceSinceAnchorM += Math.Abs(candidateChainage - _estChainageM);
            _estChainageM = candidateChainage;
            _estSpeedMs = nextSpeed;
        }

        double uncertaintyM = Math.Clamp(
            Math.Sqrt((_anchorUncertaintyM * _anchorUncertaintyM) + Math.Pow(DistanceUncertaintyRate * _distanceSinceAnchorM, 2)),
            6.0,
            MaxUncertaintyM);

        GeoPoint estPos = _line.PositionAt(_estChainageM);
        _currentState = new TrainState(
            TimestampUtc: gpsUtc,
            ChainageM: Math.Round(_estChainageM, 2),
            Lat: Math.Round(estPos.Lat, 7),
            Lon: Math.Round(estPos.Lon, 7),
            SpeedKmh: Math.Round(_estSpeedMs * 3.6, 2),
            Direction: _estDirection,
            Source: PositionSource.Estimate,
            UncertaintyM: Math.Round(uncertaintyM, 2));

        return _currentState;
    }

    private void AnchorOnStationDeparture()
    {
        int departedIdx;
        if (_hasStationReference)
        {
            Station currentStation = _line.Stations[_lastStationIndex];
            int candidateNextIdx = _lastStationIndex + _estDirection.Sign();

            // Case 1: GPS was lost while dwelling at currentStation and the train is only now departing it
            double distToCurrent = Math.Abs(_estChainageM - currentStation.ChainageM);
            if (distToCurrent <= 250.0 && _distanceSinceAnchorM < 300.0)
            {
                departedIdx = _lastStationIndex;
            }
            // Case 2: Terminal turnaround beyond bounds
            else if (candidateNextIdx < 0)
            {
                _estDirection = TravelDirection.Gebze;
                departedIdx = 0;
            }
            else if (candidateNextIdx >= _line.Stations.Count)
            {
                _estDirection = TravelDirection.Halkali;
                departedIdx = _line.Stations.Count - 1;
            }
            // Case 3: Normal progression to next station (with nearest-station sanity check)
            else
            {
                departedIdx = candidateNextIdx;
                Station expected = _line.Stations[departedIdx];
                Station nearest = _line.FindNearestStation(_estChainageM);
                if (Math.Abs(nearest.ChainageM - _estChainageM) < Math.Abs(expected.ChainageM - _estChainageM) &&
                    Math.Abs(nearest.Index - _lastStationIndex) <= 2 &&
                    Math.Sign(nearest.Index - _lastStationIndex) == _estDirection.Sign())
                {
                    departedIdx = nearest.Index;
                }
            }
        }
        else
        {
            departedIdx = _line.FindNearestStation(_estChainageM).Index;
            _hasStationReference = true;
        }

        // If departing a terminal station after turnaround, ensure travel direction points into the line
        if (departedIdx == 0 && _estDirection == TravelDirection.Halkali)
        {
            _estDirection = TravelDirection.Gebze;
        }
        else if (departedIdx == _line.Stations.Count - 1 && _estDirection == TravelDirection.Gebze)
        {
            _estDirection = TravelDirection.Halkali;
        }

        Station departed = _line.Stations[departedIdx];
        _lastStationIndex = departed.Index;
        _estChainageM = departed.ChainageM;
        _estSpeedMs = 0.5;
        _anchorUncertaintyM = StationAnchorUncertaintyM;
        _distanceSinceAnchorM = 0.0;
    }

    private Station? GetExpectedNextStation()
    {
        if (_hasStationReference)
        {
            int nextIdx = _lastStationIndex + _estDirection.Sign();
            return _line.FindStationByIndex(nextIdx);
        }

        return _line.FindNextStation(_estChainageM, _estDirection, toleranceM: 25.0);
    }

    private void UpdateStationReferenceFromPosition(double chainageM, TravelDirection direction)
    {
        // Track the last passed (or currently visited) station index along direction
        if (direction == TravelDirection.Gebze)
        {
            int idx = 0;
            for (int i = 0; i < _line.Stations.Count; i++)
            {
                if (_line.Stations[i].ChainageM <= chainageM + 40.0)
                {
                    idx = i;
                }
                else
                {
                    break;
                }
            }

            _lastStationIndex = idx;
            _hasStationReference = true;
        }
        else
        {
            int idx = _line.Stations.Count - 1;
            for (int i = _line.Stations.Count - 1; i >= 0; i--)
            {
                if (_line.Stations[i].ChainageM >= chainageM - 40.0)
                {
                    idx = i;
                }
                else
                {
                    break;
                }
            }

            _lastStationIndex = idx;
            _hasStationReference = true;
        }
    }

    private void MaybeUpdateClockSync(DateTime latestUtc)
    {
        if (_gps.AcceptedCount < 65)
        {
            return;
        }

        if (_lastClockSyncTriggerUtc.HasValue && (latestUtc - _lastClockSyncTriggerUtc.Value).TotalSeconds < 20.0)
        {
            return;
        }

        _lastClockSyncTriggerUtc = latestUtc;
        IReadOnlyList<(DateTime MidUtc, double SpeedMs)> gpsSpeeds = _gps.BuildMidpointSpeedSeries(latestUtc.AddMinutes(-35));
        _clockSync.TryUpdate(gpsSpeeds);
    }
}
