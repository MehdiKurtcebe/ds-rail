using DsRail.Domain.Algorithms;
using DsRail.Domain.Enums;
using DsRail.Domain.Geo;

namespace DsRail.Domain.Tests.Algorithms;

public sealed class GpsFixProcessorTests
{
    private const string GebzeRoute = "Marmaray: Halkalı - Gebze";

    private static RailLine CreateStraightLine(double lengthM = 10_000.0)
    {
        GeoPoint start = new(41.000000, 28.900000);
        GeoPoint end = RailLine.OffsetMeters(start, northM: 0.0, eastM: lengthM);
        return RailLine.Create(
            trackPoints: [start, end],
            stations:
            [
                new Station(0, "Start", 0.0, start),
                new Station(1, "Mid", lengthM * 0.5, RailLine.OffsetMeters(start, 0.0, lengthM * 0.5)),
                new Station(2, "End", lengthM, end)
            ]);
    }

    [Fact]
    public void Process_NoisyGpsStream_TracksChainageAndSpeedAccurately()
    {
        RailLine line = CreateStraightLine();
        GpsFixProcessor processor = new(line);
        Random rng = new(42);
        DateTime t0 = new(2026, 11, 17, 9, 0, 0, DateTimeKind.Utc);
        const double trueSpeedMs = 20.0;

        GpsFixResult last = default;
        for (int sec = 0; sec < 60; sec++)
        {
            double trueChainage = 500.0 + (trueSpeedMs * sec);
            GeoPoint truePos = line.PositionAt(trueChainage);
            GeoPoint noisy = RailLine.OffsetMeters(truePos, NextGaussian(rng, 4.0), NextGaussian(rng, 4.0));
            last = processor.Process(new GpsObservation(t0.AddSeconds(sec), noisy.Lat, noisy.Lon, GebzeRoute));
            Assert.False(last.IsOutlier);
        }

        double expectedEnd = 500.0 + (trueSpeedMs * 59);
        Assert.InRange(Math.Abs(last.FilteredChainageM - expectedEnd), 0.0, 8.0);
        Assert.InRange(last.SpeedMs, 17.5, 22.5);
        Assert.Equal(TravelDirection.Gebze, last.Direction);
        Assert.InRange(last.UncertaintyM, 4.0, 9.0);
    }

    [Fact]
    public void Process_RejectsPerpendicularAndAlongTrackOutliers()
    {
        RailLine line = CreateStraightLine();
        GpsFixProcessor processor = new(line);
        DateTime t0 = new(2026, 11, 17, 9, 0, 0, DateTimeKind.Utc);

        for (int sec = 0; sec < 10; sec++)
        {
            GeoPoint p = line.PositionAt(1000.0 + (20.0 * sec));
            GpsFixResult r = processor.Process(new GpsObservation(t0.AddSeconds(sec), p.Lat, p.Lon, GebzeRoute));
            Assert.False(r.IsOutlier);
        }

        // Perpendicular 55m multipath outlier
        GeoPoint perpOutlier = RailLine.OffsetMeters(line.PositionAt(1200.0), northM: 55.0, eastM: 0.0);
        GpsFixResult perpResult = processor.Process(new GpsObservation(t0.AddSeconds(10), perpOutlier.Lat, perpOutlier.Lon, GebzeRoute));
        Assert.True(perpResult.IsOutlier);

        // Along-track 180m jump in 1 second (impossible speed)
        GeoPoint jumpOutlier = line.PositionAt(1380.0);
        GpsFixResult jumpResult = processor.Process(new GpsObservation(t0.AddSeconds(11), jumpOutlier.Lat, jumpOutlier.Lon, GebzeRoute));
        Assert.True(jumpResult.IsOutlier);

        // Next valid fix continues cleanly
        GeoPoint nextValid = line.PositionAt(1240.0);
        GpsFixResult validResult = processor.Process(new GpsObservation(t0.AddSeconds(12), nextValid.Lat, nextValid.Lon, GebzeRoute));
        Assert.False(validResult.IsOutlier);
        Assert.InRange(validResult.FilteredChainageM, 1230.0, 1250.0);
    }

    [Fact]
    public void Process_OutOfOrderBacklog_BackfillsTimelineWithoutRegressingLiveState()
    {
        RailLine line = CreateStraightLine();
        GpsFixProcessor processor = new(line);
        DateTime t0 = new(2026, 11, 17, 9, 0, 0, DateTimeKind.Utc);

        // Arrive t=0..2, then cellular outage skips t=3..6, live arrives at t=7..9
        foreach (int sec in new[] { 0, 1, 2, 7, 8, 9 })
        {
            GeoPoint p = line.PositionAt(1000.0 + (20.0 * sec));
            GpsFixResult r = processor.Process(new GpsObservation(t0.AddSeconds(sec), p.Lat, p.Lon, GebzeRoute));
            Assert.False(r.IsOutlier);
            Assert.True(r.IsNewerThanLatest);
        }

        // Gap at t=4.5 cannot be interpolated with maxGap=3s yet
        Assert.False(processor.TryInterpolatePosition(t0.AddSeconds(4.5), maxGapSeconds: 3.0, out _, out _, out _, out _));

        // Shuffled backlog arrives for t=5, t=3, t=6, t=4
        foreach (int sec in new[] { 5, 3, 6, 4 })
        {
            GeoPoint p = line.PositionAt(1000.0 + (20.0 * sec));
            GpsFixResult r = processor.Process(new GpsObservation(t0.AddSeconds(sec), p.Lat, p.Lon, GebzeRoute));
            Assert.False(r.IsOutlier);
            Assert.False(r.IsNewerThanLatest);
        }

        // Latest live timestamp stayed at t=9
        Assert.Equal(t0.AddSeconds(9), processor.LatestAcceptedUtc);

        // Now t=4.5 interpolates accurately to 1090 m
        bool ok = processor.TryInterpolatePosition(t0.AddSeconds(4.5), maxGapSeconds: 3.0, out double s, out double v, out _, out _);
        Assert.True(ok);
        Assert.InRange(s, 1089.0, 1091.0);
        Assert.InRange(v, 19.0, 21.0);
    }

    [Fact]
    public void Process_ConsensusRecovery_PreventsPermanentLockoutAfterJump()
    {
        RailLine line = CreateStraightLine();
        GpsFixProcessor processor = new(line);
        DateTime t0 = new(2026, 11, 17, 9, 0, 0, DateTimeKind.Utc);

        GeoPoint p0 = line.PositionAt(1000.0);
        processor.Process(new GpsObservation(t0, p0.Lat, p0.Lon, GebzeRoute));

        // Three mutually consistent fixes at a new location 400m ahead within 3 seconds
        GpsFixResult r1 = processor.Process(new GpsObservation(t0.AddSeconds(1), line.PositionAt(1400.0).Lat, line.PositionAt(1400.0).Lon, GebzeRoute));
        GpsFixResult r2 = processor.Process(new GpsObservation(t0.AddSeconds(2), line.PositionAt(1420.0).Lat, line.PositionAt(1420.0).Lon, GebzeRoute));
        GpsFixResult r3 = processor.Process(new GpsObservation(t0.AddSeconds(3), line.PositionAt(1440.0).Lat, line.PositionAt(1440.0).Lon, GebzeRoute));

        Assert.True(r1.IsOutlier);
        Assert.True(r2.IsOutlier);
        Assert.False(r3.IsOutlier);
        Assert.InRange(r3.FilteredChainageM, 1430.0, 1450.0);
    }

    private static double NextGaussian(Random rng, double sigma)
    {
        double u1 = Math.Max(1e-12, rng.NextDouble());
        double u2 = rng.NextDouble();
        return sigma * Math.Sqrt(-2.0 * Math.Log(u1)) * Math.Cos(2.0 * Math.PI * u2);
    }
}
