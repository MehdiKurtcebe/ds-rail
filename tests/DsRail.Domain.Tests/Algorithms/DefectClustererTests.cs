using DsRail.Domain.Algorithms;
using DsRail.Domain.Enums;
using DsRail.Domain.Geo;

namespace DsRail.Domain.Tests.Algorithms;

public sealed class DefectClustererTests
{
    private static readonly Lazy<RailLine> MarmarayLine = new(() =>
        RailLine.LoadFromFile(Path.Combine(AppContext.BaseDirectory, "data", "marmaray.json")));

    [Fact]
    public void Recluster_SeparatesConfirmedDefectsFromSpuriousHitsAndDeduplicatesSamePass()
    {
        DefectClusterer clusterer = new(MarmarayLine.Value);
        DateTime t0 = new(2026, 11, 17, 8, 0, 0, DateTimeKind.Utc);

        List<LocalizedImpactRecord> observations =
        [
            // Real defect near 18,492 m: pass 1 triggers 2 consecutive seconds (must count as 1 pass!)
            MakeImpact(1, t0, 18_490.0, 6.0, TravelDirection.Gebze, sessionId: 10),
            MakeImpact(2, t0.AddSeconds(1), 18_494.0, 6.0, TravelDirection.Gebze, sessionId: 10),
            // Pass 2 (return trip 3 hours later)
            MakeImpact(3, t0.AddHours(3), 18_493.0, 6.0, TravelDirection.Halkali, sessionId: 90),
            // Pass 3 (next trip)
            MakeImpact(4, t0.AddHours(6), 18_491.0, 6.0, TravelDirection.Gebze, sessionId: 170),
            // Single-pass spurious ballast hits at distinct locations
            MakeImpact(5, t0.AddMinutes(20), 12_100.0, 6.0, TravelDirection.Gebze, sessionId: 14),
            MakeImpact(6, t0.AddHours(2), 41_500.0, 6.0, TravelDirection.Halkali, sessionId: 65)
        ];

        IReadOnlyList<ClusteredDefect> clusters = clusterer.Recluster(observations);
        List<ClusteredDefect> confirmed = clusters.Where(c => c.IsConfirmed).ToList();

        Assert.Equal(3, clusters.Count);
        Assert.Single(confirmed);

        ClusteredDefect defect = confirmed[0];
        Assert.Equal(3, defect.PassCount);
        Assert.Equal(4, defect.Measurements.Count);
        Assert.InRange(defect.ChainageM, 18_490.0, 18_494.0);
        Assert.InRange(defect.Confidence, 0.80, 0.99);
        Assert.Equal(t0, defect.FirstSeenUtc);
        Assert.Equal(t0.AddHours(6), defect.LastSeenUtc);

        // Adding pass 4 preserves the exact same defect Guid and raises confidence
        Guid originalId = defect.Id;
        double prevConfidence = defect.Confidence;
        observations.Add(MakeImpact(7, t0.AddHours(9), 18_492.5, 6.0, TravelDirection.Halkali, sessionId: 250));

        ClusteredDefect updated = clusterer.Recluster(observations).Single(c => c.IsConfirmed);
        Assert.Equal(originalId, updated.Id);
        Assert.Equal(4, updated.PassCount);
        Assert.True(updated.Confidence >= prevConfidence);
    }

    [Fact]
    public void Recluster_DirectionBalancedCentroid_CancelsSymmetricClockShiftAndEstimatesResidual()
    {
        DefectClusterer clusterer = new(MarmarayLine.Value);
        DateTime t0 = new(2026, 11, 17, 8, 0, 0, DateTimeKind.Utc);

        // Suppose residual clock error is +0.25 s at 20 m/s -> Gebze shifted +5m, Halkalı shifted -5m
        List<LocalizedImpactRecord> observations =
        [
            MakeImpact(1, t0, 10_005.0, 6.0, TravelDirection.Gebze, sessionId: 10, speedKmh: 72.0),
            MakeImpact(2, t0.AddHours(2), 9_995.0, 6.0, TravelDirection.Halkali, sessionId: 50, speedKmh: 72.0),
            MakeImpact(3, t0.AddMinutes(30), 20_005.0, 6.0, TravelDirection.Gebze, sessionId: 15, speedKmh: 72.0),
            MakeImpact(4, t0.AddHours(2.5), 19_995.0, 6.0, TravelDirection.Halkali, sessionId: 55, speedKmh: 72.0),
        ];

        IReadOnlyList<ClusteredDefect> clusters = clusterer.Recluster(observations);
        Assert.Equal(2, clusters.Count);
        Assert.InRange(clusters[0].ChainageM, 9_999.5, 10_000.5);
        Assert.InRange(clusters[1].ChainageM, 19_999.5, 20_000.5);

        double? residual = DefectClusterer.EstimateBidirectionalClockResidualSeconds(clusters);
        Assert.NotNull(residual);
        Assert.InRange(residual.Value, 0.22, 0.28);
    }

    private static LocalizedImpactRecord MakeImpact(
        long id,
        DateTime utc,
        double chainageM,
        double uncertaintyM,
        TravelDirection direction,
        long sessionId,
        double speedKmh = 72.0) =>
        new(
            RailRecordId: id,
            SensorImpactUtc: utc,
            ImpactTimeUtc: utc,
            SensorChainageM: chainageM,
            PositionUncertaintyM: uncertaintyM,
            PositionSource: PositionSource.Gps,
            Direction: direction,
            SpeedKmh: speedKmh,
            SessionId: sessionId,
            PeakRawZ: 12_000,
            MaxMicroRmsZ: 2.1,
            RmsZ: 0.09,
            ImpactScore: 4.5,
            IsSaturated: false,
            IsFinalized: true);
}
