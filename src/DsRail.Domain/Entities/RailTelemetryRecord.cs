namespace DsRail.Domain.Entities;

public sealed class RailTelemetryRecord
{
    private RailTelemetryRecord()
    {
    }

    public RailTelemetryRecord(
        string routerId,
        string unitId,
        long msgId,
        int canId,
        DateTime sensorTsUtc,
        DateTime receivedAtUtc,
        string recordType,
        long sessionId,
        long sequence,
        long firstSampleIndex,
        double rmsX,
        double rmsY,
        double rmsZ,
        double maxMicroRmsX,
        double maxMicroRmsY,
        double maxMicroRmsZ,
        int peakRawX,
        int peakRawY,
        int peakRawZ,
        int peakOffsetX,
        int peakOffsetY,
        int peakOffsetZ,
        int sampleCount,
        int flags)
    {
        if (string.IsNullOrWhiteSpace(routerId))
        {
            throw new ArgumentException("RouterId is required.", nameof(routerId));
        }

        if (string.IsNullOrWhiteSpace(unitId))
        {
            throw new ArgumentException("UnitId is required.", nameof(unitId));
        }

        if (msgId <= 0)
        {
            throw new ArgumentOutOfRangeException(nameof(msgId), "MsgId must be positive.");
        }

        if (sampleCount <= 0)
        {
            throw new ArgumentOutOfRangeException(nameof(sampleCount), "SampleCount must be positive.");
        }

        RouterId = routerId.Trim();
        UnitId = unitId.Trim();
        MsgId = msgId;
        CanId = canId;
        SensorTsUtc = DateTime.SpecifyKind(sensorTsUtc, DateTimeKind.Utc);
        ReceivedAtUtc = DateTime.SpecifyKind(receivedAtUtc, DateTimeKind.Utc);
        RecordType = string.IsNullOrWhiteSpace(recordType) ? "rail" : recordType.Trim();
        SessionId = sessionId;
        Sequence = sequence;
        FirstSampleIndex = firstSampleIndex;
        RmsX = rmsX;
        RmsY = rmsY;
        RmsZ = rmsZ;
        MaxMicroRmsX = maxMicroRmsX;
        MaxMicroRmsY = maxMicroRmsY;
        MaxMicroRmsZ = maxMicroRmsZ;
        PeakRawX = peakRawX;
        PeakRawY = peakRawY;
        PeakRawZ = peakRawZ;
        PeakOffsetX = Math.Clamp(peakOffsetX, 0, DomainConstants.SampleRateHz - 1);
        PeakOffsetY = Math.Clamp(peakOffsetY, 0, DomainConstants.SampleRateHz - 1);
        PeakOffsetZ = Math.Clamp(peakOffsetZ, 0, DomainConstants.SampleRateHz - 1);
        SampleCount = sampleCount;
        Flags = flags;
    }

    public long Id { get; private set; }
    public string RouterId { get; private set; } = string.Empty;
    public string UnitId { get; private set; } = string.Empty;
    public long MsgId { get; private set; }
    public int CanId { get; private set; }
    public DateTime SensorTsUtc { get; private set; }
    public DateTime ReceivedAtUtc { get; private set; }
    public string RecordType { get; private set; } = "rail";
    public long SessionId { get; private set; }
    public long Sequence { get; private set; }
    public long FirstSampleIndex { get; private set; }
    public double RmsX { get; private set; }
    public double RmsY { get; private set; }
    public double RmsZ { get; private set; }
    public double MaxMicroRmsX { get; private set; }
    public double MaxMicroRmsY { get; private set; }
    public double MaxMicroRmsZ { get; private set; }
    public int PeakRawX { get; private set; }
    public int PeakRawY { get; private set; }
    public int PeakRawZ { get; private set; }
    public int PeakOffsetX { get; private set; }
    public int PeakOffsetY { get; private set; }
    public int PeakOffsetZ { get; private set; }
    public int SampleCount { get; private set; }
    public int Flags { get; private set; }
    public bool IsImpactCandidate { get; private set; }
    public bool IsProcessed { get; private set; }

    public bool IsSaturated => (Flags & DomainConstants.SaturationFlagMask) != 0;

    public DateTime ImpactTimeSensorUtc => SensorTsUtc.AddMilliseconds(PeakOffsetZ);

    public void MarkClassification(bool isImpactCandidate, bool isProcessed)
    {
        IsImpactCandidate = isImpactCandidate;
        IsProcessed = isProcessed;
    }
}
