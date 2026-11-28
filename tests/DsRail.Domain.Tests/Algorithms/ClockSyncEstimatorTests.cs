using DsRail.Domain.Algorithms;
using DsRail.Domain.Geo;
using DsRail.Domain.ValueObjects;

namespace DsRail.Domain.Tests.Algorithms;

public sealed class ClockSyncEstimatorTests
{
    private const string GebzeRoute = "Marmaray: Halkalı - Gebze";

    [Theory]
    [InlineData(3.20)]
    [InlineData(-2.75)]
    public void TryUpdate_EstimatesInitialClockOffsetAndCalibratesSpeedModel(double trueOffsetS)
    {
        RailLine line = RailLine.LoadFromFile(Path.Combine(AppContext.BaseDirectory, "data", "marmaray.json"));
        GpsFixProcessor gps = new(line);
        ClockSyncEstimator clock = new();
        Random rng = new(123);
        DateTime startUtc = new(2026, 11, 17, 8, 0, 0, DateTimeKind.Utc);

        // Simulate 6 minutes of realistic stop-start station driving with GPS noise (sigma=4m) and RMS jitter (sigma=0.12)
        double chainage = 34_000.0; // Open-air Anatolian section (no tunnels)
        for (int sec = 0; sec < 360; sec++)
        {
            double speedStart = SyntheticStationSpeedProfile(sec);
            double speedEnd = SyntheticStationSpeedProfile(sec + 1);
            double windowAvgSpeed = 0.5 * (speedStart + speedEnd);
            DateTime gpsUtc = startUtc.AddSeconds(sec);

            GeoPoint pos = line.PositionAt(chainage);
            GeoPoint noisyGps = RailLine.OffsetMeters(pos, NextGaussian(rng, 4.0), NextGaussian(rng, 4.0));
            gps.Process(new GpsObservation(gpsUtc, noisyGps.Lat, noisyGps.Lon, GebzeRoute));

            double baseRms = 0.012 + (0.0035 * windowAvgSpeed);
            double rmsX = baseRms * 0.6 * Math.Exp(NextGaussian(rng, 0.12));
            double rmsY = baseRms * 0.8 * Math.Exp(NextGaussian(rng, 0.12));

            if (windowAvgSpeed > 0.3 || sec % 10 == 0)
            {
                clock.AddRailObservation(startUtc.AddSeconds(sec + trueOffsetS), rmsX, rmsY);
            }

            chainage += windowAvgSpeed;
        }

        IReadOnlyList<(DateTime MidUtc, double SpeedMs)> gpsSpeeds = gps.BuildMidpointSpeedSeries();
        bool updated = clock.TryUpdate(gpsSpeeds);

        Assert.True(updated);
        Assert.True(clock.CurrentEstimate.IsCalibrated);
        string anchorsInfo = string.Join("; ", clock.Anchors.Select(a => $"{a.WindowMidUtc:HH:mm:ss}:lag={a.LagSeconds:F3},r={a.Correlation:F4},n={a.SampleCount}"));
        Assert.True(
            Math.Abs(clock.CurrentEstimate.OffsetSeconds - trueOffsetS) <= 0.20,
            $"Expected offset {trueOffsetS:F3}s, got {clock.CurrentEstimate.OffsetSeconds:F3}s (anchors=[{anchorsInfo}])");

        // Self-calibrated RMS-to-speed model should accurately predict 0 m/s and 20 m/s
        Assert.True(clock.SpeedModel.IsCalibrated);
        Assert.Equal(0.0, clock.SpeedModel.EstimateSpeedMs(0.012 * 0.7), precision: 2);
        double predictedAt20 = clock.SpeedModel.EstimateSpeedMs((0.012 + (0.0035 * 20.0)) * 0.7);
        Assert.InRange(predictedAt20, 18.0, 22.0);
    }

    [Fact]
    public void TryUpdate_OverExtendedRun_EstimatesBothClockOffsetAndLinearDriftPpm()
    {
        RailLine line = RailLine.LoadFromFile(Path.Combine(AppContext.BaseDirectory, "data", "marmaray.json"));
        GpsFixProcessor gps = new(line);
        ClockSyncEstimator clock = new();
        Random rng = new(999);
        DateTime startUtc = new(2026, 11, 17, 8, 0, 0, DateTimeKind.Utc);

        const double trueOffsetS = -2.40;
        const double trueDriftPpm = 55.0; // +0.055 ms per second -> +0.132 s over 40 minutes

        double chainage = 34_000.0; // Continuous open-air Anatolian section (~41.6 km to Gebze, zero tunnels)
        for (int sec = 0; sec < 2400; sec++)
        {
            double speedStart = SyntheticStationSpeedProfile(sec);
            double speedEnd = SyntheticStationSpeedProfile(sec + 1);
            double windowAvgSpeed = 0.5 * (speedStart + speedEnd);
            DateTime gpsUtc = startUtc.AddSeconds(sec);

            GeoPoint pos = line.PositionAt(chainage);
            GeoPoint noisyGps = RailLine.OffsetMeters(pos, NextGaussian(rng, 3.5), NextGaussian(rng, 3.5));
            gps.Process(new GpsObservation(gpsUtc, noisyGps.Lat, noisyGps.Lon, GebzeRoute));

            double baseRms = 0.012 + (0.0035 * windowAvgSpeed);
            double rmsX = baseRms * 0.6 * Math.Exp(NextGaussian(rng, 0.10));
            double rmsY = baseRms * 0.8 * Math.Exp(NextGaussian(rng, 0.10));

            double sensorTimeS = sec + trueOffsetS + (sec * trueDriftPpm / 1_000_000.0);
            if (windowAvgSpeed > 0.3 || sec % 10 == 0)
            {
                clock.AddRailObservation(startUtc.AddSeconds(sensorTimeS), rmsX, rmsY);
            }

            chainage += windowAvgSpeed;

            // Update periodically as data streams in (just like live runtime)
            if (sec > 120 && sec % 60 == 0)
            {
                clock.TryUpdate(gps.BuildMidpointSpeedSeries(gpsUtc.AddMinutes(-35)));
            }
        }

        ClockSyncEstimate est = clock.CurrentEstimate;
        Assert.True(est.IsCalibrated);
        Assert.True(est.SampleCount >= 6);

        // Verify drift sign & accuracy and end-of-run effective offset accuracy
        string anchorsInfo = string.Join("; ", clock.Anchors.Select(a => $"{a.WindowMidUtc:HH:mm:ss}:lag={a.LagSeconds:F3},r={a.Correlation:F4}"));
        Assert.True(
            est.DriftPpm >= trueDriftPpm - 25.0 && est.DriftPpm <= trueDriftPpm + 25.0,
            $"Expected drift {trueDriftPpm:F1}±25 ppm, got {est.DriftPpm:F2} ppm, offset={est.OffsetSeconds:F3}s, anchors=[{anchorsInfo}]");

        DateTime endGpsUtc = startUtc.AddSeconds(2300);
        double trueEndOffsetS = trueOffsetS + (2300.0 * trueDriftPpm / 1_000_000.0);
        double estimatedEndOffsetS = est.EffectiveOffsetSecondsAt(endGpsUtc);
        Assert.InRange(Math.Abs(estimatedEndOffsetS - trueEndOffsetS), 0.0, 0.15);
    }

    private static double SyntheticStationSpeedProfile(int sec)
    {
        // Repeating 140-second station cycle: 25s dwell, 25s accel to 22 m/s, 65s cruise, 25s brake
        int phase = sec % 140;
        if (phase < 25)
        {
            return 0.0;
        }

        if (phase < 50)
        {
            return 22.0 * (phase - 25) / 25.0;
        }

        if (phase < 115)
        {
            return 22.0;
        }

        return 22.0 * (140 - phase) / 25.0;
    }

    private static double NextGaussian(Random rng, double sigma)
    {
        double u1 = Math.Max(1e-12, rng.NextDouble());
        double u2 = rng.NextDouble();
        return sigma * Math.Sqrt(-2.0 * Math.Log(u1)) * Math.Cos(2.0 * Math.PI * u2);
    }
}
