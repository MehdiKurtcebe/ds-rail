using DsRail.Domain.Enums;
using DsRail.Domain.Geo;

namespace DsRail.Domain.Algorithms;

public sealed record LocalizedImpactRecord(
    long RailRecordId,
    DateTime SensorImpactUtc,
    DateTime ImpactTimeUtc,
    double SensorChainageM,
    double PositionUncertaintyM,
    PositionSource PositionSource,
    TravelDirection Direction,
    double SpeedKmh,
    long SessionId,
    int PeakRawZ,
    double MaxMicroRmsZ,
    double RmsZ,
    double ImpactScore,
    bool IsSaturated,
    bool IsFinalized);

public sealed record ClusteredDefect(
    Guid Id,
    double ChainageM,
    double Lat,
    double Lon,
    double Confidence,
    int PassCount,
    DateTime FirstSeenUtc,
    DateTime LastSeenUtc,
    bool IsConfirmed,
    IReadOnlyList<ClusteredMeasurement> Measurements);

public sealed record ClusteredMeasurement(
    Guid DefectId,
    long RailRecordId,
    DateTime ImpactTimeUtc,
    double EstimatedChainageM,
    double PositionUncertaintyM,
    PositionSource PositionSource,
    TravelDirection Direction,
    double SpeedKmh,
    long SessionId,
    string PassKey,
    int PeakRawZ,
    double MaxMicroRmsZ,
    double RmsZ,
    double ImpactScore,
    bool IsSaturated);

/// <summary>
/// Clusters localized rail impact observations into fixed spatial defects, separates recurring
/// physical rail defects (passCount >= 2) from one-off spurious hits, preserves stable defect UUIDs
/// across retroactive re-localization, and computes direction-balanced weighted centroids and confidence scores.
/// </summary>
public sealed class DefectClusterer
{
    private const double MinClusterRadiusM = 35.0;
    private const double MaxClusterRadiusM = 75.0;
    private const double StableIdMatchRadiusM = 120.0;
    private const double SamePassMaxGapS = 180.0;
    private const int ConfirmedMinPasses = 2;

    private readonly RailLine _line;
    private readonly List<ClusteredDefect> _previousClusters = [];

    public DefectClusterer(RailLine line)
    {
        _line = line ?? throw new ArgumentNullException(nameof(line));
    }

    public IReadOnlyList<ClusteredDefect> Recluster(IReadOnlyList<LocalizedImpactRecord> observations)
    {
        if (observations.Count == 0)
        {
            _previousClusters.Clear();
            return [];
        }

        // Process higher-precision (lower uncertainty) observations first so cluster seeds start accurately
        List<LocalizedImpactRecord> sorted = observations
            .OrderBy(o => o.PositionUncertaintyM)
            .ThenBy(o => o.ImpactTimeUtc)
            .ToList();

        List<WorkingCluster> clusters = [];

        foreach (LocalizedImpactRecord obs in sorted)
        {
            WorkingCluster? bestCluster = null;
            double bestDistance = double.PositiveInfinity;

            foreach (WorkingCluster cluster in clusters)
            {
                double dist = Math.Abs(obs.SensorChainageM - cluster.WeightedChainageM);
                double allowedRadius = Math.Clamp(
                    Math.Max(MinClusterRadiusM, 2.2 * Math.Max(obs.PositionUncertaintyM, cluster.MinUncertaintyM)),
                    MinClusterRadiusM,
                    MaxClusterRadiusM);

                if (dist <= allowedRadius && dist < bestDistance)
                {
                    bestDistance = dist;
                    bestCluster = cluster;
                }
            }

            if (bestCluster is null)
            {
                WorkingCluster created = new();
                created.Add(obs);
                clusters.Add(created);
            }
            else
            {
                bestCluster.Add(obs);
            }
        }

        // Merge any neighboring clusters whose refined centroids moved within MinClusterRadiusM of each other
        MergeCloseClusters(clusters);

        // Assign stable Guids by matching against previously known clusters (keeps GET /api/defects/{id} stable!)
        HashSet<Guid> claimedIds = [];
        List<ClusteredDefect> results = new(clusters.Count);

        foreach (WorkingCluster cluster in clusters.OrderBy(c => c.WeightedChainageM))
        {
            double centroidM = ComputeDirectionBalancedCentroid(cluster.Members);
            Guid stableId = ResolveStableId(centroidM, claimedIds);
            claimedIds.Add(stableId);

            (int passCount, Dictionary<long, string> passKeys) = CountDistinctPasses(cluster.Members);
            bool isConfirmed = passCount >= ConfirmedMinPasses;
            double confidence = ComputeConfidence(cluster.Members, passCount, centroidM);

            GeoPoint geo = _line.PositionAt(centroidM);
            DateTime firstSeen = cluster.Members.Min(m => m.ImpactTimeUtc);
            DateTime lastSeen = cluster.Members.Max(m => m.ImpactTimeUtc);

            List<ClusteredMeasurement> measurements = cluster.Members
                .OrderByDescending(m => m.ImpactTimeUtc)
                .Select(m => new ClusteredMeasurement(
                    DefectId: stableId,
                    RailRecordId: m.RailRecordId,
                    ImpactTimeUtc: m.ImpactTimeUtc,
                    EstimatedChainageM: Math.Round(m.SensorChainageM, 2),
                    PositionUncertaintyM: Math.Round(m.PositionUncertaintyM, 2),
                    PositionSource: m.PositionSource,
                    Direction: m.Direction,
                    SpeedKmh: Math.Round(m.SpeedKmh, 2),
                    SessionId: m.SessionId,
                    PassKey: passKeys[m.RailRecordId],
                    PeakRawZ: m.PeakRawZ,
                    MaxMicroRmsZ: m.MaxMicroRmsZ,
                    RmsZ: m.RmsZ,
                    ImpactScore: m.ImpactScore,
                    IsSaturated: m.IsSaturated))
                .ToList();

            results.Add(new ClusteredDefect(
                Id: stableId,
                ChainageM: Math.Round(centroidM, 2),
                Lat: Math.Round(geo.Lat, 7),
                Lon: Math.Round(geo.Lon, 7),
                Confidence: confidence,
                PassCount: passCount,
                FirstSeenUtc: firstSeen,
                LastSeenUtc: lastSeen,
                IsConfirmed: isConfirmed,
                Measurements: measurements));
        }

        _previousClusters.Clear();
        _previousClusters.AddRange(results);
        return results;
    }

    /// <summary>
    /// Computes an optional fine residual clock correction (seconds) from confirmed defects observed
    /// in both travel directions under GPS coverage: delta_t = (s_gebze - s_halkali) / (v_gebze + v_halkali).
    /// Returns null if fewer than 2 clean bidirectional GPS defects exist.
    /// </summary>
    public static double? EstimateBidirectionalClockResidualSeconds(IReadOnlyList<ClusteredDefect> clusters)
    {
        List<double> residuals = [];

        foreach (ClusteredDefect defect in clusters)
        {
            if (!defect.IsConfirmed)
            {
                continue;
            }

            List<ClusteredMeasurement> gebzeGps = defect.Measurements
                .Where(m => m.PositionSource == PositionSource.Gps && m.Direction == TravelDirection.Gebze && m.SpeedKmh >= 18.0)
                .ToList();
            List<ClusteredMeasurement> halkaliGps = defect.Measurements
                .Where(m => m.PositionSource == PositionSource.Gps && m.Direction == TravelDirection.Halkali && m.SpeedKmh >= 18.0)
                .ToList();

            if (gebzeGps.Count == 0 || halkaliGps.Count == 0)
            {
                continue;
            }

            double sPlus = gebzeGps.Average(m => m.EstimatedChainageM);
            double sMinus = halkaliGps.Average(m => m.EstimatedChainageM);
            double vPlus = gebzeGps.Average(m => m.SpeedKmh / 3.6);
            double vMinus = halkaliGps.Average(m => m.SpeedKmh / 3.6);

            // If sensor clock estimate is too low by delta_t (true_offset = est_offset + delta_t),
            // t_gps_est is too high by delta_t -> Gebze shifts +vPlus*delta_t, Halkali shifts -vMinus*delta_t.
            double deltaT = (sPlus - sMinus) / (vPlus + vMinus);
            if (Math.Abs(deltaT) <= 0.6)
            {
                residuals.Add(deltaT);
            }
        }

        if (residuals.Count < 2)
        {
            return null;
        }

        residuals.Sort();
        int n = residuals.Count;
        return n % 2 == 1
            ? residuals[n / 2]
            : 0.5 * (residuals[(n / 2) - 1] + residuals[n / 2]);
    }

    private Guid ResolveStableId(double centroidM, HashSet<Guid> claimedIds)
    {
        Guid? bestId = null;
        double bestDist = StableIdMatchRadiusM;

        foreach (ClusteredDefect prev in _previousClusters)
        {
            if (claimedIds.Contains(prev.Id))
            {
                continue;
            }

            double dist = Math.Abs(prev.ChainageM - centroidM);
            if (dist <= bestDist)
            {
                bestDist = dist;
                bestId = prev.Id;
            }
        }

        return bestId ?? Guid.NewGuid();
    }

    private static void MergeCloseClusters(List<WorkingCluster> clusters)
    {
        bool merged = true;
        while (merged)
        {
            merged = false;
            for (int i = 0; i < clusters.Count && !merged; i++)
            {
                for (int j = i + 1; j < clusters.Count; j++)
                {
                    if (Math.Abs(clusters[i].WeightedChainageM - clusters[j].WeightedChainageM) <= MinClusterRadiusM)
                    {
                        foreach (LocalizedImpactRecord m in clusters[j].Members)
                        {
                            clusters[i].Add(m);
                        }

                        clusters.RemoveAt(j);
                        merged = true;
                        break;
                    }
                }
            }
        }
    }

    private static double ComputeDirectionBalancedCentroid(List<LocalizedImpactRecord> members)
    {
        List<LocalizedImpactRecord> gebze = members.Where(m => m.Direction == TravelDirection.Gebze).ToList();
        List<LocalizedImpactRecord> halkali = members.Where(m => m.Direction == TravelDirection.Halkali).ToList();

        if (gebze.Count > 0 && halkali.Count > 0)
        {
            (double meanG, double weightG) = ComputeTrimmedWeightedMean(gebze);
            (double meanH, double weightH) = ComputeTrimmedWeightedMean(halkali);

            // Cap directional weight ratio at 2:1 so opposing passes symmetrically cancel any small residual clock error
            double effWeightG = Math.Min(weightG, weightH * 2.0);
            double effWeightH = Math.Min(weightH, weightG * 2.0);
            return ((effWeightG * meanG) + (effWeightH * meanH)) / (effWeightG + effWeightH);
        }

        (double mean, _) = ComputeTrimmedWeightedMean(members);
        return mean;
    }

    private static (double Mean, double TotalWeight) ComputeTrimmedWeightedMean(List<LocalizedImpactRecord> items)
    {
        if (items.Count == 1)
        {
            double w = 1.0 / Math.Pow(Math.Max(items[0].PositionUncertaintyM, 3.0), 2);
            return (items[0].SensorChainageM, w);
        }

        List<double> sortedChainages = items.Select(i => i.SensorChainageM).OrderBy(x => x).ToList();
        double median = sortedChainages[sortedChainages.Count / 2];

        double sumW = 0.0;
        double sumWS = 0.0;
        foreach (LocalizedImpactRecord item in items)
        {
            double sigma = Math.Max(item.PositionUncertaintyM, 3.0);
            double w = 1.0 / (sigma * sigma);

            // Soft Huber down-weighting for any single noisy observation > 25m from median when >= 4 samples
            double dev = Math.Abs(item.SensorChainageM - median);
            if (items.Count >= 4 && dev > 25.0)
            {
                w *= 25.0 / dev;
            }

            sumW += w;
            sumWS += w * item.SensorChainageM;
        }

        return (sumWS / sumW, sumW);
    }

    private static (int PassCount, Dictionary<long, string> PassKeys) CountDistinctPasses(List<LocalizedImpactRecord> members)
    {
        List<LocalizedImpactRecord> ordered = members.OrderBy(m => m.ImpactTimeUtc).ToList();
        Dictionary<long, string> passKeys = new(ordered.Count);

        int passIndex = 0;
        LocalizedImpactRecord? prev = null;

        foreach (LocalizedImpactRecord item in ordered)
        {
            bool isSamePass = prev is not null &&
                              item.Direction == prev.Direction &&
                              (item.SessionId == prev.SessionId ||
                               Math.Abs((item.ImpactTimeUtc - prev.ImpactTimeUtc).TotalSeconds) <= SamePassMaxGapS);

            if (!isSamePass)
            {
                passIndex++;
            }

            passKeys[item.RailRecordId] = $"P{passIndex}-{item.Direction.ToApiString()}-S{item.SessionId}";
            prev = item;
        }

        return (passIndex, passKeys);
    }

    private static double ComputeConfidence(List<LocalizedImpactRecord> members, int passCount, double centroidM)
    {
        if (passCount <= 1)
        {
            // Unconfirmed single-hit candidate (kept low and excluded from GET /api/defects)
            double singleScore = 0.15 + Math.Min(0.15, members[0].ImpactScore * 0.03);
            return Math.Round(singleScore, 3);
        }

        // Smooth saturation curve with distinct pass count:
        // 2 passes ~ 0.72, 3 passes ~ 0.81, 4 passes ~ 0.86, 6+ passes ~ 0.91+
        double passBase = 0.58 + (0.34 * (1.0 - Math.Exp(-0.55 * (passCount - 1))));

        // Bidirectional observation bonus
        bool hasGebze = members.Any(m => m.Direction == TravelDirection.Gebze);
        bool hasHalkali = members.Any(m => m.Direction == TravelDirection.Halkali);
        double bidirectionalBonus = (hasGebze && hasHalkali) ? 0.06 : 0.0;

        // Spatial consistency factor
        double meanSqDev = members.Average(m => Math.Pow(m.SensorChainageM - centroidM, 2));
        double stdM = Math.Sqrt(meanSqDev);
        double spatialAdj = stdM <= 8.0
            ? 0.03
            : stdM <= 15.0
                ? 0.0
                : -Math.Min(0.12, (stdM - 15.0) * 0.004);

        // Signal clarity bonus
        double avgScore = members.Average(m => m.ImpactScore);
        double signalBonus = (avgScore >= 2.0 || members.Any(m => m.IsSaturated)) ? 0.02 : 0.0;

        double confidence = Math.Clamp(passBase + bidirectionalBonus + spatialAdj + signalBonus, 0.35, 0.99);
        return Math.Round(confidence, 3);
    }

    private sealed class WorkingCluster
    {
        private double _sumW;
        private double _sumWS;

        public List<LocalizedImpactRecord> Members { get; } = [];
        public double WeightedChainageM => _sumW > 0.0 ? _sumWS / _sumW : 0.0;
        public double MinUncertaintyM { get; private set; } = double.PositiveInfinity;

        public void Add(LocalizedImpactRecord obs)
        {
            Members.Add(obs);
            double sigma = Math.Max(obs.PositionUncertaintyM, 3.0);
            double w = 1.0 / (sigma * sigma);
            _sumW += w;
            _sumWS += w * obs.SensorChainageM;
            MinUncertaintyM = Math.Min(MinUncertaintyM, obs.PositionUncertaintyM);
        }
    }
}
