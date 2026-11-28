using DsRail.Domain.Algorithms;
using DsRail.Domain.Enums;
using DsRail.Domain.Geo;

namespace DsRail.Domain.Tests.Algorithms;

public sealed class TelemetryProcessingEngineTests
{
    [Fact]
    public void EndToEndMultiPassMarmaraySimulation_DetectsOpenAirAndBosphorusTunnelDefectsWithZeroFalsePositives()
    {
        RailLine line = RailLine.LoadFromFile(Path.Combine(AppContext.BaseDirectory, "data", "marmaray.json"));
        TelemetryProcessingEngine engine = new(line);
        Random rng = new(202611);
        DateTime startUtc = new(2026, 11, 17, 8, 0, 0, DateTimeKind.Utc);

        // Hidden sensor clock offset (-2.65 s) + drift (+40 ppm)
        const double trueClockOffsetS = -2.65;
        const double trueClockDriftPpm = 40.0;

        // 4 real defects: 2 in open air + 2 INSIDE the 12.4 km GPS-denied Bosphorus tunnel!
        (double ChainageM, double Severity, bool InTunnel)[] trueDefects =
        [
            (18_450.0, 0.30, false), // Between Zeytinburnu & Kazlıçeşme (open air)
            (23_800.0, 0.55, true),  // Inside 12.4 km tunnel (Yenikapı <-> Sirkeci)
            (26_900.0, 0.70, true),  // Inside 12.4 km tunnel (Sirkeci <-> Üsküdar)
            (34_400.0, 0.85, false)  // Between Söğütlüçeşme & Feneryolu (open air)
        ];

        // 6 single-occurrence spurious hits at unrelated chainages
        HashSet<int> spuriousSeconds = [180, 740, 1520, 2190, 2910, 3550];

        int westIdx = line.Stations.Single(s => s.Name == "Yeni Mahalle").Index;
        int eastIdx = line.Stations.Single(s => s.Name == "Feneryolu").Index;

        double simT = 0.0;
        long sessionId = 1000;
        long railRecordId = 0;

        // Run 2 full round-trips (4 passes across all 4 defects: Gebze, Halkalı, Gebze, Halkalı)
        for (int pass = 0; pass < 4; pass++)
        {
            TravelDirection dir = pass % 2 == 0 ? TravelDirection.Gebze : TravelDirection.Halkali;
            int fromSt = dir == TravelDirection.Gebze ? westIdx : eastIdx;
            int toSt = dir == TravelDirection.Gebze ? eastIdx : westIdx;
            int step = dir.Sign();
            string routeName = dir == TravelDirection.Gebze
                ? "Marmaray: Halkalı - Gebze"
                : "Marmaray: Gebze - Halkalı";

            double antennaS = line.Stations[fromSt].ChainageM;
            double speed = 0.0;
            long sequence = 0;

            for (int st = fromSt; st != toSt; st += step)
            {
                Station targetStation = line.Stations[st + step];

                // Dwell 20 seconds at station
                for (int d = 0; d < 20; d++)
                {
                    EmitSecond(
                        line, engine, rng, startUtc, simT, antennaS, antennaS, 0.0,
                        routeName, sessionId, ref sequence, ref railRecordId,
                        trueDefects, spuriousSeconds, trueClockOffsetS, trueClockDriftPpm);
                    simT += 1.0;
                }

                // Depart station -> session_id increments
                sessionId++;
                sequence = 0;

                // Inject a mid-tunnel red-signal hold on pass 1 between Yenikapı & Sirkeci
                bool doHold = pass == 1 && line.Stations[st].Name == "Sirkeci";
                bool holdDone = false;
                double holdPoint = 0.5 * (line.Stations[st].ChainageM + targetStation.ChainageM);

                while (Math.Abs(targetStation.ChainageM - antennaS) > 0.5)
                {
                    double target = doHold && !holdDone ? holdPoint : targetStation.ChainageM;
                    double remaining = (target - antennaS) * step;
                    double cruise = line.InTunnel(antennaS) ? 20.5 : 23.5;

                    double beforeS = antennaS;
                    // Integrate in 10 sub-steps per second for smooth motion
                    double maxSpeedInWindow = speed;
                    for (int sub = 0; sub < 10; sub++)
                    {
                        const double dt = 0.1;
                        double rem = (target - antennaS) * step;
                        if (rem <= (speed * speed / (2.0 * 0.75)) + (speed * dt))
                        {
                            speed = Math.Max(0.0, speed - (0.75 * dt));
                        }
                        else if (speed < cruise)
                        {
                            speed = Math.Min(cruise, speed + (0.85 * dt));
                        }

                        double ds = Math.Min(speed * dt, Math.Max(rem, 0.0));
                        antennaS += step * ds;
                        maxSpeedInWindow = Math.Max(maxSpeedInWindow, speed);
                    }

                    EmitSecond(
                        line, engine, rng, startUtc, simT, beforeS, antennaS, maxSpeedInWindow,
                        routeName, sessionId, ref sequence, ref railRecordId,
                        trueDefects, spuriousSeconds, trueClockOffsetS, trueClockDriftPpm);
                    simT += 1.0;

                    if (doHold && !holdDone && Math.Abs(antennaS - holdPoint) < 1.5 && speed < 0.8)
                    {
                        speed = 0.0;
                        for (int h = 0; h < 35; h++)
                        {
                            EmitSecond(
                                line, engine, rng, startUtc, simT, antennaS, antennaS, 0.0,
                                routeName, sessionId, ref sequence, ref railRecordId,
                                trueDefects, spuriousSeconds, trueClockOffsetS, trueClockDriftPpm);
                            simT += 1.0;
                        }

                        holdDone = true;
                    }
                }

                antennaS = targetStation.ChainageM;
                speed = 0.0;
            }
        }

        engine.ForceRecluster();

        // 1. Clock sync must have converged accurately
        Assert.True(engine.CurrentClockSync.IsCalibrated);
        double estStartOffset = engine.CurrentClockSync.EffectiveOffsetSecondsAt(startUtc);
        string defectDump = string.Join("; ", engine.ConfirmedDefects.Select(d => $"{d.ChainageM:F1}m(p={d.PassCount},c={d.Confidence:F2})"));
        Assert.True(
            Math.Abs(estStartOffset - trueClockOffsetS) <= 0.25,
            $"Expected start offset {trueClockOffsetS:F3}s, got {estStartOffset:F3}s (rawOffset={engine.CurrentClockSync.OffsetSeconds:F3}s, drift={engine.CurrentClockSync.DriftPpm:F1}ppm, ref={engine.CurrentClockSync.ReferenceUtc:HH:mm:ss}, samples={engine.CurrentClockSync.SampleCount}, defects=[{defectDump}])");

        // 2. All 4 real defects confirmed (2 open-air + 2 inside 12.4 km tunnel) with ZERO spurious false positives!
        IReadOnlyList<ClusteredDefect> confirmed = engine.ConfirmedDefects;
        string summary = string.Join("; ", confirmed.Select(d => $"{d.ChainageM:F1}m(p={d.PassCount},c={d.Confidence:F2})"));
        Assert.True(confirmed.Count == trueDefects.Length, $"Expected {trueDefects.Length} confirmed defects, got {confirmed.Count}: [{summary}]");

        // 3. Verify metre-level localization accuracy for BOTH open-air AND 12.4 km tunnel defects
        foreach ((double trueM, _, bool inTunnel) in trueDefects)
        {
            ClusteredDefect matched = confirmed.OrderBy(d => Math.Abs(d.ChainageM - trueM)).First();
            double errorM = Math.Abs(matched.ChainageM - trueM);
            double maxAllowedM = inTunnel ? 22.0 : 6.0;

            Assert.True(
                errorM <= maxAllowedM,
                $"Defect at {trueM:F1}m (inTunnel={inTunnel}) localized at {matched.ChainageM:F1}m (error={errorM:F2}m > {maxAllowedM}m)");
            Assert.True(matched.PassCount >= 3, $"Expected >= 3 passes for defect at {trueM:F1}m, got {matched.PassCount}");
            Assert.InRange(matched.Confidence, 0.72, 0.99);
        }
    }

    private static void EmitSecond(
        RailLine line,
        TelemetryProcessingEngine engine,
        Random rng,
        DateTime startUtc,
        double simT,
        double antennaBefore,
        double antennaAfter,
        double windowSpeedMs,
        string routeName,
        long sessionId,
        ref long sequence,
        ref long railRecordId,
        (double ChainageM, double Severity, bool InTunnel)[] defects,
        HashSet<int> spuriousSeconds,
        double clockOffsetS,
        double clockDriftPpm)
    {
        DateTime gpsUtc = startUtc.AddSeconds(simT + 1.0);

        // GPS emitted at window end (t + 1) when outside tunnels, with 4m noise + 2% 45m multipath outliers
        if (!line.InTunnel(antennaAfter))
        {
            GeoPoint actual = line.PositionAt(antennaAfter);
            double sigma = rng.NextDouble() < 0.02 ? 45.0 : 4.0;
            GeoPoint fix = RailLine.OffsetMeters(actual, NextGaussian(rng, sigma), NextGaussian(rng, sigma));
            engine.ProcessGps(new GpsObservation(gpsUtc, fix.Lat, fix.Lon, routeName));
        }

        // Physical rail sensor sits 47.5 m toward Halkalı in BOTH directions!
        double s0 = antennaBefore - DomainConstants.SensorOffsetFromAntennaM;
        double s1 = antennaAfter - DomainConstants.SensorOffsetFromAntennaM;
        double lo = Math.Min(s0, s1);
        double hi = Math.Max(s0, s1);

        double strongestAmp = 0.0;
        int strongestOffsetMs = rng.Next(1000);

        if (s0 != s1)
        {
            foreach ((double defectM, double severity, _) in defects)
            {
                if (defectM > lo && defectM <= hi)
                {
                    double frac = (defectM - s0) / (s1 - s0);
                    double amp = 30_000.0 * severity * Math.Pow(Math.Max(windowSpeedMs, 0.5) / 27.8, 0.7) * Math.Exp(NextGaussian(rng, 0.20));
                    if (amp > strongestAmp)
                    {
                        strongestAmp = amp;
                        strongestOffsetMs = Math.Clamp((int)Math.Floor(frac * 1000.0), 0, 999);
                    }
                }
            }
        }

        if (strongestAmp == 0.0 && windowSpeedMs > 3.0 && spuriousSeconds.Contains((int)simT))
        {
            strongestAmp = 4000.0 + (rng.NextDouble() * 6000.0);
            strongestOffsetMs = rng.Next(1000);
        }

        bool moving = windowSpeedMs > 0.3;
        bool emitRail = moving || strongestAmp > 0.0 || ((int)simT % 10 == 0) || sequence == 0;
        if (!emitRail)
        {
            return;
        }

        double baseRms = 0.012 + (0.0035 * windowSpeedMs);
        double rx = baseRms * 0.6 * Math.Exp(NextGaussian(rng, 0.11));
        double ry = baseRms * 0.8 * Math.Exp(NextGaussian(rng, 0.11));
        double rz = baseRms * Math.Exp(NextGaussian(rng, 0.11));

        double mx = rx * 1.3;
        double my = ry * 1.3;
        double mz = rz * 1.3;
        int px = (int)(rx * DomainConstants.CountsPerG * (2.8 + (rng.NextDouble() * 1.6)));
        int py = (int)(ry * DomainConstants.CountsPerG * (2.8 + (rng.NextDouble() * 1.6)));
        int pz = (int)(rz * DomainConstants.CountsPerG * (2.8 + (rng.NextDouble() * 1.6)));
        int ox = rng.Next(1000);
        int oy = rng.Next(1000);
        int oz = rng.Next(1000);
        int flags = 0;

        if (strongestAmp > 0.0)
        {
            pz += (int)strongestAmp;
            px += (int)(strongestAmp * 0.25);
            py += (int)(strongestAmp * 0.35);
            oz = strongestOffsetMs;
            ox = Math.Clamp(strongestOffsetMs + rng.Next(-4, 5), 0, 999);
            oy = Math.Clamp(strongestOffsetMs + rng.Next(-3, 4), 0, 999);
            mz += (strongestAmp / DomainConstants.CountsPerG) * 0.35;
            mx += (strongestAmp / DomainConstants.CountsPerG) * 0.08;
            my += (strongestAmp / DomainConstants.CountsPerG) * 0.12;
            rz += (strongestAmp / DomainConstants.CountsPerG) * 0.03;

            if (pz > short.MaxValue || px > short.MaxValue || py > short.MaxValue)
            {
                flags |= DomainConstants.SaturationFlagMask;
            }
        }

        double sensorTimeS = simT + clockOffsetS + (simT * clockDriftPpm / 1_000_000.0);
        engine.ProcessRail(new RailSignalInput(
            RailRecordId: ++railRecordId,
            SensorTsUtc: startUtc.AddSeconds(sensorTimeS),
            SessionId: sessionId,
            Sequence: sequence++,
            RmsX: rx, RmsY: ry, RmsZ: rz,
            MaxMicroRmsX: mx, MaxMicroRmsY: my, MaxMicroRmsZ: mz,
            PeakRawX: Math.Min(px, short.MaxValue),
            PeakRawY: Math.Min(py, short.MaxValue),
            PeakRawZ: Math.Min(pz, short.MaxValue),
            PeakOffsetX: ox, PeakOffsetY: oy, PeakOffsetZ: oz,
            Flags: flags));
    }

    private static double NextGaussian(Random rng, double sigma)
    {
        double u1 = Math.Max(1e-12, rng.NextDouble());
        double u2 = rng.NextDouble();
        return sigma * Math.Sqrt(-2.0 * Math.Log(u1)) * Math.Cos(2.0 * Math.PI * u2);
    }
}
