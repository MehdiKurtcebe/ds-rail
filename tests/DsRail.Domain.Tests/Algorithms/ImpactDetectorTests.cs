using DsRail.Domain.Algorithms;

namespace DsRail.Domain.Tests.Algorithms;

public sealed class ImpactDetectorTests
{
    private readonly ImpactDetector _detector = new();

    [Fact]
    public void Evaluate_PureBackgroundVibrationAcrossAllSpeeds_ProducesZeroFalsePositives()
    {
        Random rng = new(2026);
        DateTime t0 = new(2026, 11, 17, 9, 0, 0, DateTimeKind.Utc);
        int falsePositives = 0;

        for (int i = 0; i < 1000; i++)
        {
            double speedMs = rng.NextDouble() * 28.0;
            double baseRms = 0.012 + (0.0035 * speedMs);
            double rx = baseRms * 0.6 * Math.Exp(NextGaussian(rng, 0.12));
            double ry = baseRms * 0.8 * Math.Exp(NextGaussian(rng, 0.12));
            double rz = baseRms * Math.Exp(NextGaussian(rng, 0.12));

            int px = (int)(rx * DomainConstants.CountsPerG * (2.8 + (rng.NextDouble() * 1.7)));
            int py = (int)(ry * DomainConstants.CountsPerG * (2.8 + (rng.NextDouble() * 1.7)));
            int pz = (int)(rz * DomainConstants.CountsPerG * (2.8 + (rng.NextDouble() * 1.7)));

            RailSignalInput input = new(
                RailRecordId: i + 1,
                SensorTsUtc: t0.AddSeconds(i),
                SessionId: 1,
                Sequence: i,
                RmsX: rx, RmsY: ry, RmsZ: rz,
                MaxMicroRmsX: rx * 1.3, MaxMicroRmsY: ry * 1.3, MaxMicroRmsZ: rz * 1.3,
                PeakRawX: px, PeakRawY: py, PeakRawZ: pz,
                PeakOffsetX: rng.Next(1000), PeakOffsetY: rng.Next(1000), PeakOffsetZ: rng.Next(1000),
                Flags: 0);

            if (_detector.Evaluate(input).IsImpactCandidate)
            {
                falsePositives++;
            }
        }

        Assert.Equal(0, falsePositives);
    }

    [Fact]
    public void Evaluate_MildAndSevereImpacts_DetectsBothAndScoresSeverityMonotonically()
    {
        DateTime t0 = new(2026, 11, 17, 9, 0, 0, DateTimeKind.Utc);

        // High-speed normal background (26 m/s) -> must NOT trigger
        RailSignalInput highSpeedBg = CreateSyntheticWindow(t0, speedMs: 26.0, impactAmplitudeCounts: 0.0, offsetMs: 500);
        Assert.False(_detector.Evaluate(highSpeedBg).IsImpactCandidate);

        // Mild low-speed impact (10 m/s, amplitude = 1100 counts) -> MUST trigger
        RailSignalInput mildImpact = CreateSyntheticWindow(t0.AddSeconds(1), speedMs: 10.0, impactAmplitudeCounts: 1100.0, offsetMs: 420);
        ImpactDetectionResult mildResult = _detector.Evaluate(mildImpact);
        Assert.True(mildResult.IsImpactCandidate);
        Assert.True(mildResult.HasCrossAxisCoincidence);
        Assert.False(mildResult.IsSaturated);

        // Severe saturated high-speed impact -> MUST trigger with much higher score
        RailSignalInput severeImpact = CreateSyntheticWindow(t0.AddSeconds(2), speedMs: 25.0, impactAmplitudeCounts: 35_000.0, offsetMs: 731);
        ImpactDetectionResult severeResult = _detector.Evaluate(severeImpact);
        Assert.True(severeResult.IsImpactCandidate);
        Assert.True(severeResult.IsSaturated);
        Assert.True(severeResult.ImpactScore > mildResult.ImpactScore);
    }

    private static RailSignalInput CreateSyntheticWindow(DateTime ts, double speedMs, double impactAmplitudeCounts, int offsetMs)
    {
        double baseRms = 0.012 + (0.0035 * speedMs);
        double rx = baseRms * 0.6;
        double ry = baseRms * 0.8;
        double rz = baseRms;
        double mx = rx * 1.3;
        double my = ry * 1.3;
        double mz = rz * 1.3;
        int px = (int)(rx * DomainConstants.CountsPerG * 3.5);
        int py = (int)(ry * DomainConstants.CountsPerG * 3.5);
        int pz = (int)(rz * DomainConstants.CountsPerG * 3.5);
        int ox = 111;
        int oy = 620;
        int oz = offsetMs;
        int flags = 0;

        if (impactAmplitudeCounts > 0.0)
        {
            pz += (int)impactAmplitudeCounts;
            px += (int)(impactAmplitudeCounts * 0.25);
            py += (int)(impactAmplitudeCounts * 0.35);
            ox = Math.Clamp(offsetMs - 2, 0, 999);
            oy = Math.Clamp(offsetMs + 2, 0, 999);
            mz += (impactAmplitudeCounts / DomainConstants.CountsPerG) * 0.35;
            mx += (impactAmplitudeCounts / DomainConstants.CountsPerG) * 0.08;
            my += (impactAmplitudeCounts / DomainConstants.CountsPerG) * 0.12;
            rz += (impactAmplitudeCounts / DomainConstants.CountsPerG) * 0.03;
            if (pz > short.MaxValue)
            {
                flags |= DomainConstants.SaturationFlagMask;
            }
        }

        return new RailSignalInput(
            RailRecordId: 1,
            SensorTsUtc: ts,
            SessionId: 10,
            Sequence: 5,
            RmsX: rx, RmsY: ry, RmsZ: rz,
            MaxMicroRmsX: mx, MaxMicroRmsY: my, MaxMicroRmsZ: mz,
            PeakRawX: Math.Min(px, short.MaxValue),
            PeakRawY: Math.Min(py, short.MaxValue),
            PeakRawZ: Math.Min(pz, short.MaxValue),
            PeakOffsetX: ox, PeakOffsetY: oy, PeakOffsetZ: oz,
            Flags: flags);
    }

    private static double NextGaussian(Random rng, double sigma)
    {
        double u1 = Math.Max(1e-12, rng.NextDouble());
        double u2 = rng.NextDouble();
        return sigma * Math.Sqrt(-2.0 * Math.Log(u1)) * Math.Cos(2.0 * Math.PI * u2);
    }
}
