namespace DsRail.Domain.ValueObjects;

/// <summary>
/// Linear clock alignment model mapping unsynchronized rail sensor timestamps to authoritative GPS UTC time:
/// t_sensor - t_ref = (t_gps - t_ref) * (1 + driftPpm * 1e-6) + offsetSeconds.
/// </summary>
public readonly record struct ClockSyncEstimate(
    double OffsetSeconds,
    double DriftPpm,
    DateTime ReferenceUtc,
    double Confidence,
    int SampleCount)
{
    public static ClockSyncEstimate Unsynchronized { get; } = new(
        OffsetSeconds: 0.0,
        DriftPpm: 0.0,
        ReferenceUtc: DateTime.UnixEpoch,
        Confidence: 0.0,
        SampleCount: 0);

    public bool IsCalibrated => SampleCount > 0 && Confidence > 0.0;

    public double EffectiveOffsetSecondsAt(DateTime gpsUtc)
    {
        if (!IsCalibrated)
        {
            return 0.0;
        }

        double elapsedS = (DateTime.SpecifyKind(gpsUtc, DateTimeKind.Utc) - DateTime.SpecifyKind(ReferenceUtc, DateTimeKind.Utc)).TotalSeconds;
        return OffsetSeconds + (elapsedS * (DriftPpm / 1_000_000.0));
    }

    public DateTime ToGpsUtc(DateTime sensorUtc)
    {
        DateTime utcSensor = EnsureUtc(sensorUtc);
        if (!IsCalibrated)
        {
            return utcSensor;
        }

        DateTime utcRef = EnsureUtc(ReferenceUtc);
        double driftFactor = 1.0 + (DriftPpm / 1_000_000.0);
        double sensorDeltaS = (utcSensor - utcRef).TotalSeconds;
        double gpsDeltaS = (sensorDeltaS - OffsetSeconds) / driftFactor;
        return utcRef.AddSeconds(gpsDeltaS);
    }

    public DateTime ToSensorUtc(DateTime gpsUtc)
    {
        DateTime utcGps = EnsureUtc(gpsUtc);
        if (!IsCalibrated)
        {
            return utcGps;
        }

        DateTime utcRef = EnsureUtc(ReferenceUtc);
        double driftFactor = 1.0 + (DriftPpm / 1_000_000.0);
        double gpsDeltaS = (utcGps - utcRef).TotalSeconds;
        double sensorDeltaS = (gpsDeltaS * driftFactor) + OffsetSeconds;
        return utcRef.AddSeconds(sensorDeltaS);
    }

    private static DateTime EnsureUtc(DateTime dt) =>
        dt.Kind == DateTimeKind.Utc ? dt : DateTime.SpecifyKind(dt, DateTimeKind.Utc);
}
