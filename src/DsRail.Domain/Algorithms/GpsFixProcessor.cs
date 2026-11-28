using DsRail.Domain.Enums;
using DsRail.Domain.Geo;

namespace DsRail.Domain.Algorithms;

public readonly record struct GpsObservation(
    DateTime RecordedAtUtc,
    double Lat,
    double Lon,
    string Route);

public readonly record struct GpsFixResult(
    DateTime RecordedAtUtc,
    double RawChainageM,
    double FilteredChainageM,
    double SpeedMs,
    TravelDirection Direction,
    double PerpendicularDistanceM,
    double UncertaintyM,
    bool IsOutlier,
    bool IsNewerThanLatest);

public readonly record struct AcceptedGpsPoint(
    DateTime RecordedAtUtc,
    double RawChainageM,
    double FilteredChainageM,
    double SpeedMs,
    TravelDirection Direction);

/// <summary>
/// Projects raw GPS fixes onto the rail line, rejects multipath/kinematic outliers,
/// runs a 1D constant-velocity Kalman filter along chainage, and maintains a time-sorted
/// history resilient to out-of-order cellular backlog delivery.
/// </summary>
public sealed class GpsFixProcessor
{
    public const double MaxPerpendicularDistanceM = 22.0;
    public const double MaxPlausibleSpeedMs = 36.0; // ~130 km/h (Marmaray max ~100 km/h)
    private const double MeasurementSigmaM = 4.5;
    private const double ProcessAccelSigmaMs2 = 1.25;
    private const double MaxKinematicCheckGapS = 25.0;
    private const int ConsensusRequiredCount = 3;
    private const double RetentionHours = 6.0;

    private readonly RailLine _line;
    private readonly List<AcceptedGpsPoint> _timeline = [];
    private readonly List<CandidateFix> _pendingConsensus = [];

    // 1D Kalman state at the chronological tip: x = [chainageM, signedVelocityMs]
    private bool _kalmanInitialized;
    private DateTime _kalmanUtc;
    private double _s;
    private double _v;
    private double _p00;
    private double _p01;
    private double _p11;
    private TravelDirection _latestDirection = TravelDirection.Gebze;

    public GpsFixProcessor(RailLine line)
    {
        _line = line ?? throw new ArgumentNullException(nameof(line));
    }

    public int AcceptedCount => _timeline.Count;
    public DateTime? LatestAcceptedUtc => _timeline.Count > 0 ? _timeline[^1].RecordedAtUtc : null;
    public AcceptedGpsPoint? LatestAccepted => _timeline.Count > 0 ? _timeline[^1] : null;
    public IReadOnlyList<AcceptedGpsPoint> Timeline => _timeline;

    public GpsFixResult Process(GpsObservation observation)
    {
        DateTime utc = DateTime.SpecifyKind(observation.RecordedAtUtc, DateTimeKind.Utc);
        TravelDirection direction = TravelDirectionExtensions.TryParseFromRoute(observation.Route, out TravelDirection parsed)
            ? parsed
            : _latestDirection;

        GeoPoint rawPoint = new(observation.Lat, observation.Lon);
        if (!rawPoint.IsValid)
        {
            return new GpsFixResult(utc, 0.0, _s, Math.Abs(_v), direction, double.PositiveInfinity, 100.0, IsOutlier: true, IsNewerThanLatest: false);
        }

        double? hintChainage = FindHintChainage(utc);
        TrackProjection projection = _line.Project(rawPoint, hintChainage);

        if (projection.PerpendicularDistanceM > MaxPerpendicularDistanceM)
        {
            return new GpsFixResult(
                utc,
                projection.ChainageM,
                _kalmanInitialized ? _s : projection.ChainageM,
                Math.Abs(_v),
                direction,
                projection.PerpendicularDistanceM,
                CurrentUncertaintyM(),
                IsOutlier: true,
                IsNewerThanLatest: false);
        }

        // Duplicate timestamp check
        int existingIdx = BinarySearchTime(utc);
        if (existingIdx >= 0)
        {
            AcceptedGpsPoint existing = _timeline[existingIdx];
            return new GpsFixResult(
                utc,
                projection.ChainageM,
                existing.FilteredChainageM,
                existing.SpeedMs,
                existing.Direction,
                projection.PerpendicularDistanceM,
                CurrentUncertaintyM(),
                IsOutlier: false,
                IsNewerThanLatest: false);
        }

        int insertIdx = ~existingIdx;
        bool isNewerThanLatest = insertIdx == _timeline.Count;

        // Kinematic consistency check against chronological neighbors
        if (!IsKinematicallyConsistent(utc, projection.ChainageM, insertIdx))
        {
            if (isNewerThanLatest && TryReachConsensus(utc, projection.ChainageM, direction))
            {
                // Consensus re-anchor succeeded; latest point was already inserted & Kalman re-initialized
                AcceptedGpsPoint latest = _timeline[^1];
                return new GpsFixResult(
                    utc,
                    projection.ChainageM,
                    latest.FilteredChainageM,
                    latest.SpeedMs,
                    latest.Direction,
                    projection.PerpendicularDistanceM,
                    CurrentUncertaintyM(),
                    IsOutlier: false,
                    IsNewerThanLatest: true);
            }

            return new GpsFixResult(
                utc,
                projection.ChainageM,
                _kalmanInitialized ? _s : projection.ChainageM,
                Math.Abs(_v),
                direction,
                projection.PerpendicularDistanceM,
                CurrentUncertaintyM(),
                IsOutlier: true,
                IsNewerThanLatest: false);
        }

        if (isNewerThanLatest)
        {
            _pendingConsensus.Clear();
            UpdateKalmanTip(utc, projection.ChainageM, direction);

            double speedMs = Math.Abs(_v) < 0.25 ? 0.0 : Math.Abs(_v);
            AcceptedGpsPoint point = new(utc, projection.ChainageM, _s, speedMs, direction);
            _timeline.Add(point);
            TrimOldHistory(utc);

            return new GpsFixResult(
                utc,
                projection.ChainageM,
                _s,
                speedMs,
                direction,
                projection.PerpendicularDistanceM,
                CurrentUncertaintyM(),
                IsOutlier: false,
                IsNewerThanLatest: true);
        }

        // Out-of-order historical backfill: insert into sorted timeline without disturbing live tip
        double localSpeed = EstimateLocalSpeed(utc, projection.ChainageM, insertIdx);
        AcceptedGpsPoint backfilled = new(utc, projection.ChainageM, projection.ChainageM, localSpeed, direction);
        _timeline.Insert(insertIdx, backfilled);

        return new GpsFixResult(
            utc,
            projection.ChainageM,
            projection.ChainageM,
            localSpeed,
            direction,
            projection.PerpendicularDistanceM,
            MeasurementSigmaM + 2.0,
            IsOutlier: false,
            IsNewerThanLatest: false);
    }

    /// <summary>
    /// Interpolates GPS antenna chainage and speed at <paramref name="gpsUtc"/> when bracketed by
    /// accepted GPS fixes separated by at most <paramref name="maxGapSeconds"/>.
    /// </summary>
    public bool TryInterpolatePosition(
        DateTime gpsUtc,
        double maxGapSeconds,
        out double chainageM,
        out double speedMs,
        out TravelDirection direction,
        out double uncertaintyM)
    {
        DateTime utc = DateTime.SpecifyKind(gpsUtc, DateTimeKind.Utc);
        if (_timeline.Count == 0)
        {
            chainageM = 0.0;
            speedMs = 0.0;
            direction = TravelDirection.Gebze;
            uncertaintyM = 100.0;
            return false;
        }

        int idx = BinarySearchTime(utc);
        if (idx >= 0)
        {
            AcceptedGpsPoint exact = _timeline[idx];
            chainageM = exact.FilteredChainageM;
            speedMs = exact.SpeedMs;
            direction = exact.Direction;
            uncertaintyM = 5.5;
            return true;
        }

        int rightIdx = ~idx;
        if (rightIdx > 0 && rightIdx < _timeline.Count)
        {
            AcceptedGpsPoint left = _timeline[rightIdx - 1];
            AcceptedGpsPoint right = _timeline[rightIdx];
            double gapS = (right.RecordedAtUtc - left.RecordedAtUtc).TotalSeconds;
            if (gapS > 0.0 && gapS <= maxGapSeconds)
            {
                double frac = (utc - left.RecordedAtUtc).TotalSeconds / gapS;
                chainageM = left.FilteredChainageM + (frac * (right.FilteredChainageM - left.FilteredChainageM));
                speedMs = Math.Abs(right.FilteredChainageM - left.FilteredChainageM) / gapS;
                direction = right.Direction;
                uncertaintyM = 5.0 + (0.6 * gapS);
                return true;
            }
        }

        // Allow very small extrapolation (<= 1.5 s) from latest point for immediate live matching
        if (rightIdx == _timeline.Count)
        {
            AcceptedGpsPoint last = _timeline[^1];
            double dt = (utc - last.RecordedAtUtc).TotalSeconds;
            if (dt >= 0.0 && dt <= Math.Min(1.5, maxGapSeconds))
            {
                chainageM = Math.Clamp(last.FilteredChainageM + (last.Direction.Sign() * last.SpeedMs * dt), 0.0, _line.LengthM);
                speedMs = last.SpeedMs;
                direction = last.Direction;
                uncertaintyM = 5.5 + (2.0 * dt);
                return true;
            }
        }

        chainageM = 0.0;
        speedMs = 0.0;
        direction = _latestDirection;
        uncertaintyM = 100.0;
        return false;
    }

    /// <summary>
    /// Computes zero-phase midpoint GPS speed samples evaluated at the midpoint (t + 0.5 s) of consecutive
    /// accepted 1 Hz fixes using a symmetric Savitzky-Golay derivative (6-point when contiguous, falling back
    /// to 4-point or 2-point near gaps). This cuts GPS speed differentiation noise by ~6x with zero phase lag.
    /// </summary>
    public IReadOnlyList<(DateTime MidUtc, double SpeedMs)> BuildMidpointSpeedSeries(DateTime? fromUtc = null)
    {
        if (_timeline.Count < 2)
        {
            return [];
        }

        int startIdx = 0;
        if (fromUtc.HasValue)
        {
            int pos = BinarySearchTime(DateTime.SpecifyKind(fromUtc.Value, DateTimeKind.Utc));
            startIdx = Math.Max(0, (pos >= 0 ? pos : ~pos) - 4);
        }

        List<(DateTime MidUtc, double SpeedMs)> result = new(_timeline.Count - startIdx);
        for (int i = startIdx; i < _timeline.Count - 1; i++)
        {
            AcceptedGpsPoint a = _timeline[i];
            AcceptedGpsPoint b = _timeline[i + 1];
            double dt = (b.RecordedAtUtc - a.RecordedAtUtc).TotalSeconds;
            if (dt is < 0.5 or > 2.5)
            {
                continue;
            }

            DateTime midUtc = a.RecordedAtUtc.AddSeconds(dt * 0.5);
            int dirSign = b.Direction.Sign();
            double signedSpeed;

            // 6-point symmetric Savitzky-Golay derivative centered at midpoint between i and i+1
            if (i >= 2 && i + 3 < _timeline.Count &&
                IsContiguousOneSecond(i - 2, i + 3))
            {
                double num =
                    (5.0 * (_timeline[i + 3].RawChainageM - _timeline[i - 2].RawChainageM)) +
                    (3.0 * (_timeline[i + 2].RawChainageM - _timeline[i - 1].RawChainageM)) +
                    (_timeline[i + 1].RawChainageM - _timeline[i].RawChainageM);
                signedSpeed = (num / 35.0) * dirSign;
            }
            // 4-point symmetric Savitzky-Golay derivative centered at midpoint between i and i+1
            else if (i >= 1 && i + 2 < _timeline.Count &&
                IsContiguousOneSecond(i - 1, i + 2))
            {
                double num =
                    (3.0 * (_timeline[i + 2].RawChainageM - _timeline[i - 1].RawChainageM)) +
                    (_timeline[i + 1].RawChainageM - _timeline[i].RawChainageM);
                signedSpeed = (num / 10.0) * dirSign;
            }
            else
            {
                signedSpeed = ((b.RawChainageM - a.RawChainageM) / dt) * dirSign;
            }

            double clampedSpeed = Math.Clamp(signedSpeed, 0.0, MaxPlausibleSpeedMs);
            result.Add((midUtc, clampedSpeed));
        }

        return result;
    }

    private bool IsContiguousOneSecond(int fromIdx, int toIdx)
    {
        for (int k = fromIdx; k < toIdx; k++)
        {
            double dt = (_timeline[k + 1].RecordedAtUtc - _timeline[k].RecordedAtUtc).TotalSeconds;
            if (dt is < 0.8 or > 1.2)
            {
                return false;
            }
        }

        return true;
    }

    private double? FindHintChainage(DateTime utc)
    {
        if (_timeline.Count == 0)
        {
            return null;
        }

        int idx = BinarySearchTime(utc);
        if (idx >= 0)
        {
            return _timeline[idx].FilteredChainageM;
        }

        int right = ~idx;
        if (right == 0)
        {
            return _timeline[0].FilteredChainageM;
        }

        if (right >= _timeline.Count)
        {
            return _timeline[^1].FilteredChainageM;
        }

        AcceptedGpsPoint prev = _timeline[right - 1];
        AcceptedGpsPoint next = _timeline[right];
        return (utc - prev.RecordedAtUtc) <= (next.RecordedAtUtc - utc)
            ? prev.FilteredChainageM
            : next.FilteredChainageM;
    }

    private bool IsKinematicallyConsistent(DateTime utc, double rawChainageM, int insertIdx)
    {
        if (_timeline.Count == 0)
        {
            return true;
        }

        if (insertIdx > 0)
        {
            AcceptedGpsPoint prev = _timeline[insertIdx - 1];
            double dt = (utc - prev.RecordedAtUtc).TotalSeconds;
            if (dt > 0.0 && dt <= MaxKinematicCheckGapS)
            {
                double dist = Math.Abs(rawChainageM - prev.RawChainageM);
                // Allow GPS noise floor (16 m) plus physical travel envelope
                double allowedDist = 16.0 + (MaxPlausibleSpeedMs * dt);
                if (dist > allowedDist)
                {
                    return false;
                }
            }
        }

        if (insertIdx < _timeline.Count)
        {
            AcceptedGpsPoint next = _timeline[insertIdx];
            double dt = (next.RecordedAtUtc - utc).TotalSeconds;
            if (dt > 0.0 && dt <= MaxKinematicCheckGapS)
            {
                double dist = Math.Abs(next.RawChainageM - rawChainageM);
                double allowedDist = 16.0 + (MaxPlausibleSpeedMs * dt);
                if (dist > allowedDist)
                {
                    return false;
                }
            }
        }

        return true;
    }

    private bool TryReachConsensus(DateTime utc, double rawChainageM, TravelDirection direction)
    {
        // Keep only recent sequential candidates that agree with each other
        if (_pendingConsensus.Count > 0)
        {
            CandidateFix last = _pendingConsensus[^1];
            double dt = (utc - last.Utc).TotalSeconds;
            double dist = Math.Abs(rawChainageM - last.ChainageM);
            if (dt <= 0.0 || dt > 10.0 || dist > 16.0 + (MaxPlausibleSpeedMs * dt))
            {
                _pendingConsensus.Clear();
            }
        }

        _pendingConsensus.Add(new CandidateFix(utc, rawChainageM, direction));
        if (_pendingConsensus.Count < ConsensusRequiredCount)
        {
            return false;
        }

        // Re-anchor Kalman filter onto the agreed consensus cluster
        CandidateFix first = _pendingConsensus[0];
        _kalmanInitialized = false;
        UpdateKalmanTip(first.Utc, first.ChainageM, first.Direction);
        _timeline.Add(new AcceptedGpsPoint(first.Utc, first.ChainageM, _s, 0.0, first.Direction));

        for (int i = 1; i < _pendingConsensus.Count; i++)
        {
            CandidateFix c = _pendingConsensus[i];
            UpdateKalmanTip(c.Utc, c.ChainageM, c.Direction);
            _timeline.Add(new AcceptedGpsPoint(c.Utc, c.ChainageM, _s, Math.Abs(_v), c.Direction));
        }

        _pendingConsensus.Clear();
        TrimOldHistory(utc);
        return true;
    }

    private void UpdateKalmanTip(DateTime utc, double measuredChainageM, TravelDirection direction)
    {
        _latestDirection = direction;
        if (!_kalmanInitialized)
        {
            _kalmanInitialized = true;
            _kalmanUtc = utc;
            _s = measuredChainageM;
            _v = 0.0;
            _p00 = MeasurementSigmaM * MeasurementSigmaM;
            _p01 = 0.0;
            _p11 = 25.0;
            return;
        }

        double dt = (utc - _kalmanUtc).TotalSeconds;
        if (dt <= 0.0)
        {
            return;
        }

        // After a long GPS outage (> 20 s), re-initialize position directly with high velocity uncertainty
        if (dt > 20.0)
        {
            _kalmanUtc = utc;
            _s = measuredChainageM;
            _v = 0.0;
            _p00 = MeasurementSigmaM * MeasurementSigmaM;
            _p01 = 0.0;
            _p11 = 100.0;
            return;
        }

        // Predict: x^- = F x, P^- = F P F^T + Q
        double sPred = _s + (_v * dt);
        double vPred = _v;

        double q = ProcessAccelSigmaMs2 * ProcessAccelSigmaMs2;
        double dt2 = dt * dt;
        double dt3 = dt2 * dt;
        double dt4 = dt2 * dt2;

        double p00Pred = _p00 + (2.0 * dt * _p01) + (dt2 * _p11) + (0.25 * dt4 * q);
        double p01Pred = _p01 + (dt * _p11) + (0.5 * dt3 * q);
        double p11Pred = _p11 + (dt2 * q);

        // Update with z = measuredChainageM
        double r = MeasurementSigmaM * MeasurementSigmaM;
        double innovation = measuredChainageM - sPred;
        double sInnov = p00Pred + r;
        double k0 = p00Pred / sInnov;
        double k1 = p01Pred / sInnov;

        _s = Math.Clamp(sPred + (k0 * innovation), 0.0, _line.LengthM);
        _v = Math.Clamp(vPred + (k1 * innovation), -MaxPlausibleSpeedMs, MaxPlausibleSpeedMs);

        // If direction reversed at terminal or speed is tiny, avoid residual velocity opposite to travel direction
        if (Math.Abs(_v) < 0.3)
        {
            _v = 0.0;
        }

        _p00 = Math.Max(1.0, (1.0 - k0) * p00Pred);
        _p01 = (1.0 - k0) * p01Pred;
        _p11 = Math.Max(0.05, p11Pred - (k1 * p01Pred));
        _kalmanUtc = utc;
    }

    private double EstimateLocalSpeed(DateTime utc, double rawChainageM, int insertIdx)
    {
        if (insertIdx > 0)
        {
            AcceptedGpsPoint prev = _timeline[insertIdx - 1];
            double dt = (utc - prev.RecordedAtUtc).TotalSeconds;
            if (dt is >= 0.5 and <= 5.0)
            {
                return Math.Clamp(Math.Abs(rawChainageM - prev.RawChainageM) / dt, 0.0, MaxPlausibleSpeedMs);
            }
        }

        if (insertIdx < _timeline.Count)
        {
            AcceptedGpsPoint next = _timeline[insertIdx];
            double dt = (next.RecordedAtUtc - utc).TotalSeconds;
            if (dt is >= 0.5 and <= 5.0)
            {
                return Math.Clamp(Math.Abs(next.RawChainageM - rawChainageM) / dt, 0.0, MaxPlausibleSpeedMs);
            }
        }

        return 0.0;
    }

    private double CurrentUncertaintyM()
    {
        if (!_kalmanInitialized)
        {
            return 10.0;
        }

        // Report 95%-like practical position error margin (approx 1.5 * sigma)
        return Math.Round(Math.Clamp(Math.Sqrt(_p00) * 1.5, 4.0, 25.0), 2);
    }

    private int BinarySearchTime(DateTime utc)
    {
        int lo = 0;
        int hi = _timeline.Count - 1;
        while (lo <= hi)
        {
            int mid = lo + ((hi - lo) / 2);
            int cmp = _timeline[mid].RecordedAtUtc.CompareTo(utc);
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

    private void TrimOldHistory(DateTime latestUtc)
    {
        DateTime cutoff = latestUtc.AddHours(-RetentionHours);
        int removeCount = 0;
        while (removeCount < _timeline.Count && _timeline[removeCount].RecordedAtUtc < cutoff)
        {
            removeCount++;
        }

        if (removeCount > 200)
        {
            _timeline.RemoveRange(0, removeCount);
        }
    }

    private readonly record struct CandidateFix(DateTime Utc, double ChainageM, TravelDirection Direction);
}
