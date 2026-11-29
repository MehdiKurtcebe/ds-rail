using DsRail.Domain.ValueObjects;

namespace DsRail.Domain.Algorithms;

public readonly record struct RmsSpeedCalibration(
    double SlopeMsPerG,
    double InterceptMs,
    double IdleRmsThreshold,
    bool IsCalibrated,
    int SampleCount)
{
    // Rough physical fallback prior before first GPS+Rail calibration window completes
    public static RmsSpeedCalibration Uncalibrated { get; } = new(
        SlopeMsPerG: 400.0,
        InterceptMs: -3.4,
        IdleRmsThreshold: 0.013,
        IsCalibrated: false,
        SampleCount: 0);

    public double EstimateSpeedMs(double rmsProxy)
    {
        if (!double.IsFinite(rmsProxy) || rmsProxy <= IdleRmsThreshold)
        {
            return 0.0;
        }

        return Math.Clamp((SlopeMsPerG * rmsProxy) + InterceptMs, 0.0, 32.0);
    }
}

/// <summary>
/// Automatically estimates the linear clock offset (seconds) and drift (ppm) between the
/// unsynchronized rail vibration sensor clock and the authoritative GPS clock by cross-correlating
/// GPS speed profiles against impact-free lateral/longitudinal vibration RMS (X/Y axes).
/// Also self-calibrates an online RMS-to-speed model used for tunnel dead-reckoning.
/// </summary>
public sealed class ClockSyncEstimator
{
    private const double MinLagS = -10.0;
    private const double MaxLagS = 10.0;
    private const double CoarseLagStepS = 0.25;
    private const double FineLagHalfSpanS = 0.75;
    private const double FineLagStepS = 0.02;
    private const double WindowLengthS = 300.0;
    private const double WindowHopS = 120.0;
    private const int MinPairedSamples = 60;
    private const double MinSpeedStdDevMs = 2.5;
    private const double MinCorrelation = 0.82;
    private const double MinDriftSpanS = 900.0;
    private const double MinDriftPairGapS = 600.0;
    private const double MaxPlausibleDriftPpm = 150.0;
    private const double BufferRetentionMinutes = 45.0;

    private readonly List<RailRmsSample> _railSamples = [];
    private readonly List<LagAnchor> _lagAnchors = [];

    private DateTime? _lastAnalyzedWindowEndUtc;
    private double _bidirectionalResidualOffsetS;

    public ClockSyncEstimate CurrentEstimate { get; private set; } = ClockSyncEstimate.Unsynchronized;
    public RmsSpeedCalibration SpeedModel { get; private set; } = RmsSpeedCalibration.Uncalibrated;
    public IReadOnlyList<LagAnchor> Anchors => _lagAnchors;

    /// <summary>
    /// Computes an impact-resilient vibration magnitude proxy from the horizontal axes (X and Y),
    /// which scale linearly with rolling speed while remaining largely unaffected by vertical Z-axis rail impacts.
    /// </summary>
    public static double ComputeVibrationProxy(double rmsX, double rmsY) =>
        0.5 * (Math.Max(0.0, rmsX) + Math.Max(0.0, rmsY));

    /// <summary>
    /// Adds a rail sensor RMS observation (timestamped at window midpoint = sensorTsUtc + 0.5 s for zero-phase alignment).
    /// Handles out-of-order backlog arrivals cleanly.
    /// </summary>
    public void AddRailObservation(DateTime sensorWindowStartUtc, double rmsX, double rmsY)
    {
        DateTime midUtc = DateTime.SpecifyKind(sensorWindowStartUtc, DateTimeKind.Utc).AddSeconds(0.5);
        double proxy = ComputeVibrationProxy(rmsX, rmsY);
        if (!double.IsFinite(proxy))
        {
            return;
        }

        int idx = BinarySearchRail(midUtc);
        if (idx >= 0)
        {
            return;
        }

        _railSamples.Insert(~idx, new RailRmsSample(midUtc, proxy));
        TrimRailBuffer();
    }

    /// <summary>
    /// Evaluates newly available GPS midpoint speed samples against buffered rail RMS samples.
    /// Returns true if the clock estimate updated significantly.
    /// </summary>
    public bool TryUpdate(IReadOnlyList<(DateTime MidUtc, double SpeedMs)> gpsMidpointSpeeds)
    {
        if (gpsMidpointSpeeds.Count < MinPairedSamples || _railSamples.Count < MinPairedSamples)
        {
            return false;
        }

        DateTime gpsStart = gpsMidpointSpeeds[0].MidUtc;
        DateTime gpsEnd = gpsMidpointSpeeds[^1].MidUtc;
        if ((gpsEnd - gpsStart).TotalSeconds < 120.0)
        {
            return false;
        }

        bool anchorAdded = false;

        // First quick lock on shorter window (90..240s) if we have no anchors yet
        if (_lagAnchors.Count == 0)
        {
            DateTime winStart = gpsEnd.AddSeconds(-Math.Min(WindowLengthS, (gpsEnd - gpsStart).TotalSeconds));
            if (TryCorrelateWindow(gpsMidpointSpeeds, winStart, gpsEnd, out LagAnchor firstAnchor))
            {
                _lagAnchors.Add(firstAnchor);
                _lastAnalyzedWindowEndUtc = gpsEnd;
                anchorAdded = true;
            }
        }
        else
        {
            DateTime nextEnd = (_lastAnalyzedWindowEndUtc ?? gpsStart).AddSeconds(WindowHopS);
            while (nextEnd <= gpsEnd)
            {
                DateTime winStart = nextEnd.AddSeconds(-WindowLengthS);
                if (TryCorrelateWindow(gpsMidpointSpeeds, winStart, nextEnd, out LagAnchor anchor))
                {
                    // Avoid duplicate anchors at the same midpoint
                    if (_lagAnchors.Count == 0 ||
                        Math.Abs((anchor.WindowMidUtc - _lagAnchors[^1].WindowMidUtc).TotalSeconds) >= 60.0)
                    {
                        _lagAnchors.Add(anchor);
                        anchorAdded = true;
                    }
                }

                _lastAnalyzedWindowEndUtc = nextEnd;
                nextEnd = nextEnd.AddSeconds(WindowHopS);
            }
        }

        if (!anchorAdded)
        {
            return false;
        }

        ClockSyncEstimate previous = CurrentEstimate;
        RecomputeLinearClockModel();
        RecalibrateSpeedModel(gpsMidpointSpeeds);

        return !previous.IsCalibrated ||
               Math.Abs(CurrentEstimate.OffsetSeconds - previous.OffsetSeconds) >= 0.05 ||
               Math.Abs(CurrentEstimate.DriftPpm - previous.DriftPpm) >= 5.0;
    }

    /// <summary>
    /// Applies a small fine residual clock correction derived from bidirectional defect passes
    /// (e.g., when forward and reverse passes of confirmed defects show a tiny symmetric shift).
    /// </summary>
    public void ApplyBidirectionalResidual(double residualOffsetSeconds)
    {
        if (!double.IsFinite(residualOffsetSeconds) || !CurrentEstimate.IsCalibrated)
        {
            return;
        }

        _bidirectionalResidualOffsetS = Math.Clamp(_bidirectionalResidualOffsetS + residualOffsetSeconds, -0.5, 0.5);
        RecomputeLinearClockModel();
    }

    private bool TryCorrelateWindow(
        IReadOnlyList<(DateTime MidUtc, double SpeedMs)> gpsSpeeds,
        DateTime winStart,
        DateTime winEnd,
        out LagAnchor anchor)
    {
        anchor = default;

        DateTime railSafeStart = _railSamples[0].MidUtc.AddSeconds(-MinLagS + 2.5);
        DateTime railSafeEnd = _railSamples[^1].MidUtc.AddSeconds(-MaxLagS - 2.5);
        DateTime effectiveStart = winStart > railSafeStart ? winStart : railSafeStart;
        DateTime effectiveEnd = winEnd < railSafeEnd ? winEnd : railSafeEnd;

        // Slice GPS samples strictly inside the common interior where all candidate lags [-10s, +10s]
        // have full rail coverage, preventing boundary sample dropouts from biasing lag selection.
        List<(DateTime MidUtc, double SpeedMs)> windowGps = [];
        for (int i = 0; i < gpsSpeeds.Count; i++)
        {
            DateTime t = gpsSpeeds[i].MidUtc;
            if (t >= effectiveStart && t <= effectiveEnd)
            {
                windowGps.Add(gpsSpeeds[i]);
            }
        }

        if (windowGps.Count < MinPairedSamples)
        {
            return false;
        }

        // Verify meaningful speed variation (station accelerations/braking)
        double meanV = 0.0;
        for (int i = 0; i < windowGps.Count; i++)
        {
            meanV += windowGps[i].SpeedMs;
        }

        meanV /= windowGps.Count;
        double varV = 0.0;
        for (int i = 0; i < windowGps.Count; i++)
        {
            double dv = windowGps[i].SpeedMs - meanV;
            varV += dv * dv;
        }

        double stdV = Math.Sqrt(varV / windowGps.Count);
        if (stdV < MinSpeedStdDevMs)
        {
            return false;
        }

        // Pass 1: Coarse lag search across [-10s, +10s] maximizing Hann-windowed cross-covariance.
        // Hann tapering eliminates window-edge phase beating, and maximizing covariance (rather than
        // Pearson r with a lag-dependent denominator) eliminates the half-integer interpolation variance bias.
        int coarseSteps = (int)Math.Round((MaxLagS - MinLagS) / CoarseLagStepS) + 1;
        int coarseBestIdx = -1;
        double coarseBestLag = 0.0;
        double coarseBestCov = double.NegativeInfinity;
        double coarseBestCorr = double.NegativeInfinity;

        for (int k = 0; k < coarseSteps; k++)
        {
            double tau = MinLagS + (k * CoarseLagStepS);
            (double cov, double corr, int pairs) = ComputeAlignmentMetricsAtLag(windowGps, tau);
            if (pairs >= MinPairedSamples && cov > coarseBestCov)
            {
                coarseBestCov = cov;
                coarseBestCorr = corr;
                coarseBestLag = tau;
                coarseBestIdx = k;
            }
        }

        // Reject boundary ramps (a true clock offset inside (-10s, +10s) must form an interior peak)
        if (coarseBestIdx <= 0 || coarseBestIdx >= coarseSteps - 1 || coarseBestCorr < MinCorrelation - 0.05)
        {
            return false;
        }

        // Pass 2: Fine lag search around coarse peak (0.02s step) + parabolic refinement on covariance
        double fineStart = Math.Max(MinLagS, coarseBestLag - FineLagHalfSpanS);
        double fineEnd = Math.Min(MaxLagS, coarseBestLag + FineLagHalfSpanS);
        int fineSteps = (int)Math.Round((fineEnd - fineStart) / FineLagStepS) + 1;
        double[] lags = new double[fineSteps];
        double[] covs = new double[fineSteps];
        double[] corrs = new double[fineSteps];

        int bestIdx = -1;
        double bestCov = double.NegativeInfinity;

        for (int k = 0; k < fineSteps; k++)
        {
            double tau = fineStart + (k * FineLagStepS);
            lags[k] = tau;

            (double cov, double corr, int pairs) = ComputeAlignmentMetricsAtLag(windowGps, tau);
            covs[k] = pairs >= MinPairedSamples ? cov : double.NegativeInfinity;
            corrs[k] = pairs >= MinPairedSamples ? corr : double.NegativeInfinity;

            if (covs[k] > bestCov)
            {
                bestCov = covs[k];
                bestIdx = k;
            }
        }

        if (bestIdx <= 0 || bestIdx >= fineSteps - 1 || corrs[bestIdx] < MinCorrelation || covs[bestIdx] <= 0.0)
        {
            return false;
        }

        double refinedLag = lags[bestIdx];
        if (double.IsFinite(covs[bestIdx - 1]) &&
            double.IsFinite(covs[bestIdx + 1]))
        {
            double yPrev = covs[bestIdx - 1];
            double yPeak = covs[bestIdx];
            double yNext = covs[bestIdx + 1];
            double denom = yPrev - (2.0 * yPeak) + yNext;
            if (Math.Abs(denom) > 1e-12)
            {
                double delta = Math.Clamp(0.5 * (yPrev - yNext) / denom, -0.5, 0.5);
                refinedLag += delta * FineLagStepS;
            }
        }

        if (refinedLag <= MinLagS + 0.25 || refinedLag >= MaxLagS - 0.25)
        {
            return false;
        }

        DateTime midUtc = windowGps[0].MidUtc.AddSeconds((windowGps[^1].MidUtc - windowGps[0].MidUtc).TotalSeconds * 0.5);
        anchor = new LagAnchor(midUtc, refinedLag, corrs[bestIdx], windowGps.Count);
        return true;
    }

    internal (double Covariance, double Correlation, int PairCount) ComputeAlignmentMetricsAtLag(
        IReadOnlyList<(DateTime MidUtc, double SpeedMs)> windowGps,
        double lagSeconds)
    {
        int count = windowGps.Count;
        if (count < MinPairedSamples)
        {
            return (double.NegativeInfinity, double.NegativeInfinity, 0);
        }

        double sumW = 0.0;
        double sumWX = 0.0;
        double sumWY = 0.0;
        double sumWXX = 0.0;
        double sumWYY = 0.0;
        double sumWXY = 0.0;
        int pairCount = 0;

        double invDenom = 1.0 / (count - 1);
        for (int i = 0; i < count; i++)
        {
            DateTime targetSensorTime = windowGps[i].MidUtc.AddSeconds(lagSeconds);
            if (!TryInterpolateSmoothedRailProxy(targetSensorTime, out double rms))
            {
                continue;
            }

            // Hann taper: smoothly goes to 0 at window boundaries, eliminating edge phase-beating bias
            double w = 0.5 * (1.0 - Math.Cos(2.0 * Math.PI * i * invDenom));
            if (w <= 1e-9)
            {
                pairCount++;
                continue;
            }

            double v = windowGps[i].SpeedMs;
            sumW += w;
            sumWX += w * v;
            sumWY += w * rms;
            sumWXX += w * v * v;
            sumWYY += w * rms * rms;
            sumWXY += w * v * rms;
            pairCount++;
        }

        if (pairCount < MinPairedSamples || sumW <= 1e-9)
        {
            return (double.NegativeInfinity, double.NegativeInfinity, pairCount);
        }

        double meanX = sumWX / sumW;
        double meanY = sumWY / sumW;
        double cov = (sumWXY / sumW) - (meanX * meanY);
        double varX = (sumWXX / sumW) - (meanX * meanX);
        double varY = (sumWYY / sumW) - (meanY * meanY);
        double denom = Math.Sqrt(Math.Max(0.0, varX * varY));
        double corr = denom <= 1e-12 ? 0.0 : cov / denom;
        return (cov, corr, pairCount);
    }

    private bool TryInterpolateSmoothedRailProxy(DateTime sensorMidUtc, out double rmsProxy)
    {
        if (!TryInterpolateRailProxy(sensorMidUtc, out double c0))
        {
            rmsProxy = 0.0;
            return false;
        }

        // Zero-phase symmetric 5-point binomial filter [1, 4, 6, 4, 1]/16 suppresses 12% lognormal jitter without phase lag
        if (TryInterpolateRailProxy(sensorMidUtc.AddSeconds(-2.0), out double m2) &&
            TryInterpolateRailProxy(sensorMidUtc.AddSeconds(-1.0), out double m1) &&
            TryInterpolateRailProxy(sensorMidUtc.AddSeconds(1.0), out double p1) &&
            TryInterpolateRailProxy(sensorMidUtc.AddSeconds(2.0), out double p2))
        {
            rmsProxy = (m2 + (4.0 * m1) + (6.0 * c0) + (4.0 * p1) + p2) / 16.0;
            return true;
        }

        if (TryInterpolateRailProxy(sensorMidUtc.AddSeconds(-1.0), out double prev) &&
            TryInterpolateRailProxy(sensorMidUtc.AddSeconds(1.0), out double next))
        {
            rmsProxy = (0.25 * prev) + (0.50 * c0) + (0.25 * next);
            return true;
        }

        rmsProxy = c0;
        return true;
    }

    internal bool TryInterpolateRailProxy(DateTime sensorMidUtc, out double rmsProxy)
    {
        if (_railSamples.Count == 0)
        {
            rmsProxy = 0.0;
            return false;
        }

        int idx = BinarySearchRail(sensorMidUtc);
        if (idx >= 0)
        {
            rmsProxy = _railSamples[idx].RmsProxy;
            return true;
        }

        int right = ~idx;
        if (right <= 0 || right >= _railSamples.Count)
        {
            rmsProxy = 0.0;
            return false;
        }

        RailRmsSample a = _railSamples[right - 1];
        RailRmsSample b = _railSamples[right];
        double gapS = (b.MidUtc - a.MidUtc).TotalSeconds;

        // Allow up to 12 s gap because stationary rail sensor emits once every 10 s.
        // During a stationary gap (> 1.5 s), hold the idle plateau flat until the last 1 second
        // before the next emission so we do not create an artificial early ramp before departure.
        if (gapS <= 0.0 || gapS > 12.5)
        {
            rmsProxy = 0.0;
            return false;
        }

        if (gapS > 1.5)
        {
            double timeBeforeB = (b.MidUtc - sensorMidUtc).TotalSeconds;
            if (timeBeforeB >= 1.0)
            {
                rmsProxy = a.RmsProxy;
                return true;
            }

            double rampFrac = 1.0 - timeBeforeB;
            rmsProxy = a.RmsProxy + (rampFrac * (b.RmsProxy - a.RmsProxy));
            return true;
        }

        double frac = (sensorMidUtc - a.MidUtc).TotalSeconds / gapS;
        rmsProxy = a.RmsProxy + (frac * (b.RmsProxy - a.RmsProxy));
        return true;
    }

    private void RecomputeLinearClockModel()
    {
        if (_lagAnchors.Count == 0)
        {
            CurrentEstimate = ClockSyncEstimate.Unsynchronized;
            return;
        }

        _lagAnchors.Sort((a, b) => a.WindowMidUtc.CompareTo(b.WindowMidUtc));

        // Filter out single-window lag outliers (> 0.55s from overall median) when >= 3 anchors exist
        List<LagAnchor> cleanAnchors = _lagAnchors;
        if (_lagAnchors.Count >= 3)
        {
            double overallMedian = Median(_lagAnchors.Select(a => a.LagSeconds).ToList());
            List<LagAnchor> filtered = _lagAnchors.Where(a => Math.Abs(a.LagSeconds - overallMedian) <= 0.55).ToList();
            int minKeep = _lagAnchors.Count == 3 ? 2 : 3;
            if (filtered.Count >= minKeep)
            {
                cleanAnchors = filtered;
            }
        }

        DateTime refUtc = cleanAnchors[0].WindowMidUtc;
        double spanS = (cleanAnchors[^1].WindowMidUtc - refUtc).TotalSeconds;

        double driftPpm = 0.0;
        double offsetAtRefS;

        if (cleanAnchors.Count >= 3 && spanS >= MinDriftSpanS)
        {
            // Theil-Sen median pairwise slope over pairs separated by >= 10 minutes
            List<double> slopesPpm = [];
            for (int i = 0; i < cleanAnchors.Count; i++)
            {
                for (int j = i + 1; j < cleanAnchors.Count; j++)
                {
                    double dt = (cleanAnchors[j].WindowMidUtc - cleanAnchors[i].WindowMidUtc).TotalSeconds;
                    if (dt >= MinDriftPairGapS)
                    {
                        double slope = (cleanAnchors[j].LagSeconds - cleanAnchors[i].LagSeconds) / dt;
                        slopesPpm.Add(slope * 1_000_000.0);
                    }
                }
            }

            if (slopesPpm.Count > 0)
            {
                driftPpm = Math.Clamp(Median(slopesPpm), -MaxPlausibleDriftPpm, MaxPlausibleDriftPpm);
            }

            double driftRate = driftPpm / 1_000_000.0;
            List<double> intercepts = cleanAnchors
                .Select(a => a.LagSeconds - (driftRate * (a.WindowMidUtc - refUtc).TotalSeconds))
                .ToList();
            offsetAtRefS = Median(intercepts);
        }
        else
        {
            offsetAtRefS = Median(cleanAnchors.Select(a => a.LagSeconds).ToList());
        }

        double avgCorr = cleanAnchors.Average(a => a.Correlation);
        double countFactor = 1.0 - Math.Exp(-0.45 * cleanAnchors.Count);
        double confidence = Math.Clamp(avgCorr * (0.65 + (0.35 * countFactor)), 0.0, 0.99);

        CurrentEstimate = new ClockSyncEstimate(
            OffsetSeconds: offsetAtRefS + _bidirectionalResidualOffsetS,
            DriftPpm: driftPpm,
            ReferenceUtc: refUtc,
            Confidence: Math.Round(confidence, 3),
            SampleCount: cleanAnchors.Count);
    }

    private void RecalibrateSpeedModel(IReadOnlyList<(DateTime MidUtc, double SpeedMs)> gpsSpeeds)
    {
        if (!CurrentEstimate.IsCalibrated)
        {
            return;
        }

        List<(double Rms, double Speed)> movingPairs = [];
        List<double> idleRmsSamples = [];

        for (int i = 0; i < gpsSpeeds.Count; i++)
        {
            DateTime sensorMid = CurrentEstimate.ToSensorUtc(gpsSpeeds[i].MidUtc);
            if (!TryInterpolateRailProxy(sensorMid, out double rms))
            {
                continue;
            }

            double v = gpsSpeeds[i].SpeedMs;
            if (v < 0.4)
            {
                idleRmsSamples.Add(rms);
            }
            else if (v <= 32.0)
            {
                movingPairs.Add((rms, v));
            }
        }

        if (movingPairs.Count < 40)
        {
            return;
        }

        double sumX = 0.0;
        double sumY = 0.0;
        double sumXX = 0.0;
        double sumXY = 0.0;
        for (int i = 0; i < movingPairs.Count; i++)
        {
            double x = movingPairs[i].Rms;
            double y = movingPairs[i].Speed;
            sumX += x;
            sumY += y;
            sumXX += x * x;
            sumXY += x * y;
        }

        double n = movingPairs.Count;
        double denom = (n * sumXX) - (sumX * sumX);
        if (denom <= 1e-12)
        {
            return;
        }

        double slope = ((n * sumXY) - (sumX * sumY)) / denom;
        double intercept = (sumY - (slope * sumX)) / n;

        if (slope is <= 50.0 or >= 2000.0)
        {
            return;
        }

        double idleThreshold = idleRmsSamples.Count >= 5
            ? Median(idleRmsSamples) * 1.35
            : Math.Max(0.008, (-intercept / slope) * 1.25);

        SpeedModel = new RmsSpeedCalibration(
            SlopeMsPerG: slope,
            InterceptMs: intercept,
            IdleRmsThreshold: idleThreshold,
            IsCalibrated: true,
            SampleCount: movingPairs.Count + idleRmsSamples.Count);
    }

    private int BinarySearchRail(DateTime midUtc)
    {
        int lo = 0;
        int hi = _railSamples.Count - 1;
        while (lo <= hi)
        {
            int mid = lo + ((hi - lo) / 2);
            int cmp = _railSamples[mid].MidUtc.CompareTo(midUtc);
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

    private void TrimRailBuffer()
    {
        if (_railSamples.Count < 4000)
        {
            return;
        }

        DateTime cutoff = _railSamples[^1].MidUtc.AddMinutes(-BufferRetentionMinutes);
        int removeCount = 0;
        while (removeCount < _railSamples.Count && _railSamples[removeCount].MidUtc < cutoff)
        {
            removeCount++;
        }

        if (removeCount > 200)
        {
            _railSamples.RemoveRange(0, removeCount);
        }
    }

    private static double Median(List<double> values)
    {
        values.Sort();
        int n = values.Count;
        return n % 2 == 1
            ? values[n / 2]
            : 0.5 * (values[(n / 2) - 1] + values[n / 2]);
    }

    public readonly record struct LagAnchor(
        DateTime WindowMidUtc,
        double LagSeconds,
        double Correlation,
        int SampleCount);

    private readonly record struct RailRmsSample(DateTime MidUtc, double RmsProxy);
}
