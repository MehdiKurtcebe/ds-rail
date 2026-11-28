using DsRail.Domain.Algorithms;
using DsRail.Domain.Enums;
using DsRail.Domain.Geo;
using DsRail.Domain.ValueObjects;

namespace DsRail.Domain.Tests.Algorithms;

public sealed class TrainTrackerTests
{
    private const string GebzeRoute = "Marmaray: Halkalı - Gebze";

    [Fact]
    public void BosphorusTunnelTransit_WithRedSignalHold_ReanchorsAtUndergroundStationsAndRecoversOnExit()
    {
        RailLine line = RailLine.LoadFromFile(Path.Combine(AppContext.BaseDirectory, "data", "marmaray.json"));
        TrainTracker tracker = new(line);
        Random rng = new(77);
        DateTime startUtc = new(2026, 11, 17, 9, 0, 0, DateTimeKind.Utc);
        const double trueClockOffsetS = -2.20;

        // Drive from Zeytinburnu (17.91 km) -> Kazlıçeşme (19.24 km) -> [12.4 km Tunnel: Yenikapı, Sirkeci, Üsküdar] -> Ayrılık Çeşmesi (32.34 km)
        int startIdx = line.Stations.Single(s => s.Name == "Zeytinburnu-Fişekhane").Index;
        int endIdx = line.Stations.Single(s => s.Name == "Ayrılık Çeşmesi").Index;

        double chainage = line.Stations[startIdx].ChainageM;
        double speed = 0.0;
        long sessionId = 100;
        long sequence = 0;
        int simSec = 0;

        double maxStationDepartureErrorM = 0.0;
        bool sawEstimateInTunnel = false;
        bool sawZeroSpeedDuringSignalHold = false;
        bool sawGpsRecoveryAfterTunnel = false;

        for (int stIdx = startIdx; stIdx < endIdx; stIdx++)
        {
            Station from = line.Stations[stIdx];
            Station to = line.Stations[stIdx + 1];

            // Dwell 20 s at station
            for (int d = 0; d < 20; d++, simSec++)
            {
                FeedSecond(line, tracker, rng, startUtc, simSec, chainage, 0.0, sessionId, ref sequence, trueClockOffsetS);
            }

            // Depart station -> increments session_id!
            sessionId++;
            sequence = 0;
            bool injectSignalHold = from.Name == "Yenikapı";
            bool signalHoldDone = false;
            double holdTargetM = from.ChainageM + ((to.ChainageM - from.ChainageM) * 0.5);

            // Emit departure second and check station re-anchoring error inside tunnel
            FeedSecond(line, tracker, rng, startUtc, simSec, chainage, 0.85, sessionId, ref sequence, trueClockOffsetS);
            simSec++;

            if (line.InTunnel(from.ChainageM) && tracker.CurrentState is not null)
            {
                sawEstimateInTunnel = sawEstimateInTunnel || tracker.CurrentState.Source == PositionSource.Estimate;
                double depErr = Math.Abs(tracker.CurrentState.ChainageM - from.ChainageM);
                maxStationDepartureErrorM = Math.Max(maxStationDepartureErrorM, depErr);
                Assert.True(tracker.CurrentState.UncertaintyM <= 15.0, $"Expected uncertainty reset on station departure at {from.Name}, got {tracker.CurrentState.UncertaintyM}");
            }

            // Drive segment to next station
            while (chainage < to.ChainageM - 0.5)
            {
                double target = injectSignalHold && !signalHoldDone ? holdTargetM : to.ChainageM;
                double remaining = target - chainage;
                double cruise = line.InTunnel(chainage) ? 21.0 : 24.0;

                if (remaining <= (speed * speed / (2.0 * 0.75)) + speed)
                {
                    speed = Math.Max(0.0, speed - 0.75);
                }
                else if (speed < cruise)
                {
                    speed = Math.Min(cruise, speed + 0.85);
                }

                double ds = Math.Min(speed, remaining);
                chainage += ds;
                FeedSecond(line, tracker, rng, startUtc, simSec, chainage, speed, sessionId, ref sequence, trueClockOffsetS);
                simSec++;

                if (injectSignalHold && !signalHoldDone && Math.Abs(chainage - holdTargetM) < 1.0 && speed < 0.5)
                {
                    // Red signal hold for 40 seconds (session_id does NOT increment!)
                    for (int h = 0; h < 40; h++, simSec++)
                    {
                        FeedSecond(line, tracker, rng, startUtc, simSec, chainage, 0.0, sessionId, ref sequence, trueClockOffsetS);
                        if (h == 20 && tracker.CurrentState is { Source: PositionSource.Estimate, SpeedKmh: 0.0 })
                        {
                            sawZeroSpeedDuringSignalHold = true;
                            // Must NOT have prematurely jumped to Sirkeci
                            Assert.True(tracker.CurrentState.ChainageM < to.ChainageM - 400.0);
                        }
                    }

                    signalHoldDone = true;
                }
            }

            chainage = to.ChainageM;
            speed = 0.0;
        }

        // Continue 10 seconds at Ayrılık Çeşmesi (outside tunnel) to confirm GPS recovery
        for (int i = 0; i < 10; i++, simSec++)
        {
            FeedSecond(line, tracker, rng, startUtc, simSec, chainage, 0.0, sessionId, ref sequence, trueClockOffsetS);
            if (tracker.CurrentState is { Source: PositionSource.Gps })
            {
                sawGpsRecoveryAfterTunnel = true;
            }
        }

        Assert.True(sawEstimateInTunnel);
        Assert.True(sawZeroSpeedDuringSignalHold);
        Assert.True(sawGpsRecoveryAfterTunnel);
        Assert.True(maxStationDepartureErrorM < 5.0, $"Expected station departure anchor error < 5m, got {maxStationDepartureErrorM:F2}m");
        Assert.NotNull(tracker.CurrentState);
        Assert.Equal(PositionSource.Gps, tracker.CurrentState.Source);
        Assert.InRange(tracker.CurrentState.ChainageM, line.Stations[endIdx].ChainageM - 15.0, line.Stations[endIdx].ChainageM + 15.0);
    }

    [Fact]
    public void GpsOutageWhileDwellingAtStation_DepartureKeepsAnchorAtCurrentStation()
    {
        RailLine line = RailLine.LoadFromFile(Path.Combine(AppContext.BaseDirectory, "data", "marmaray.json"));
        TrainTracker tracker = new(line);
        DateTime t0 = new(2026, 11, 17, 10, 0, 0, DateTimeKind.Utc);
        Station kazlicesme = line.Stations.Single(s => s.Name == "Kazlıçeşme");

        // Train arrives & dwells at Kazlıçeşme with GPS active
        for (int sec = 0; sec < 5; sec++)
        {
            GeoPoint p = line.PositionAt(kazlicesme.ChainageM);
            tracker.ProcessGps(new GpsObservation(t0.AddSeconds(sec), p.Lat, p.Lon, GebzeRoute));
            tracker.ProcessRail(new RailMotionObservation(t0.AddSeconds(sec), SessionId: 50, Sequence: sec, 0.007, 0.009, 0.012));
        }

        // GPS cuts out for 15 seconds while STILL dwelling at Kazlıçeşme
        tracker.ProcessRail(new RailMotionObservation(t0.AddSeconds(15), SessionId: 50, Sequence: 6, 0.007, 0.009, 0.012));

        // Now train departs Kazlıçeşme (session_id increments to 51) while GPS is still out
        TrainState? state = tracker.ProcessRail(new RailMotionObservation(t0.AddSeconds(20), SessionId: 51, Sequence: 0, 0.014, 0.018, 0.022));

        Assert.NotNull(state);
        Assert.Equal(PositionSource.Estimate, state.Source);
        // Must stay anchored at Kazlıçeşme (~19,241 m), NOT jump ahead to Yenikapı (~22,719 m)!
        Assert.InRange(state.ChainageM, kazlicesme.ChainageM - 10.0, kazlicesme.ChainageM + 10.0);
    }

    private static void FeedSecond(
        RailLine line,
        TrainTracker tracker,
        Random rng,
        DateTime startUtc,
        int simSec,
        double chainageM,
        double speedMs,
        long sessionId,
        ref long sequence,
        double clockOffsetS)
    {
        DateTime gpsUtc = startUtc.AddSeconds(simSec);

        if (!line.InTunnel(chainageM))
        {
            GeoPoint pos = line.PositionAt(chainageM);
            GeoPoint noisy = RailLine.OffsetMeters(pos, NextGaussian(rng, 3.0), NextGaussian(rng, 3.0));
            tracker.ProcessGps(new GpsObservation(gpsUtc, noisy.Lat, noisy.Lon, GebzeRoute));
        }

        bool moving = speedMs > 0.3;
        if (moving || simSec % 10 == 0 || sequence == 0)
        {
            double baseRms = 0.012 + (0.0035 * speedMs);
            double rmsX = baseRms * 0.6 * Math.Exp(NextGaussian(rng, 0.08));
            double rmsY = baseRms * 0.8 * Math.Exp(NextGaussian(rng, 0.08));
            double rmsZ = baseRms * Math.Exp(NextGaussian(rng, 0.08));
            tracker.ProcessRail(new RailMotionObservation(
                gpsUtc.AddSeconds(clockOffsetS),
                sessionId,
                sequence++,
                rmsX,
                rmsY,
                rmsZ));
        }
    }

    private static double NextGaussian(Random rng, double sigma)
    {
        double u1 = Math.Max(1e-12, rng.NextDouble());
        double u2 = rng.NextDouble();
        return sigma * Math.Sqrt(-2.0 * Math.Log(u1)) * Math.Cos(2.0 * Math.PI * u2);
    }
}
