using DsRail.Domain.Enums;

namespace DsRail.Domain.Entities;

public sealed class DefectMeasurement
{
    private DefectMeasurement()
    {
    }

    public DefectMeasurement(
        Guid id,
        Guid defectId,
        long railRecordId,
        DateTime impactTimeUtc,
        double estimatedChainageM,
        double positionUncertaintyM,
        PositionSource positionSource,
        TravelDirection direction,
        double speedKmh,
        long sessionId,
        string passKey,
        int peakRawZ,
        double maxMicroRmsZ,
        double rmsZ,
        double impactScore,
        bool isSaturated)
    {
        if (id == Guid.Empty)
        {
            throw new ArgumentException("Measurement Id must not be empty.", nameof(id));
        }

        if (defectId == Guid.Empty)
        {
            throw new ArgumentException("DefectId must not be empty.", nameof(defectId));
        }

        if (string.IsNullOrWhiteSpace(passKey))
        {
            throw new ArgumentException("PassKey is required.", nameof(passKey));
        }

        Id = id;
        DefectId = defectId;
        RailRecordId = railRecordId;
        ImpactTimeUtc = DateTime.SpecifyKind(impactTimeUtc, DateTimeKind.Utc);
        EstimatedChainageM = Math.Max(0.0, estimatedChainageM);
        PositionUncertaintyM = Math.Max(0.0, positionUncertaintyM);
        PositionSource = positionSource;
        Direction = direction;
        SpeedKmh = Math.Max(0.0, speedKmh);
        SessionId = sessionId;
        PassKey = passKey.Trim();
        PeakRawZ = peakRawZ;
        MaxMicroRmsZ = maxMicroRmsZ;
        RmsZ = rmsZ;
        ImpactScore = impactScore;
        IsSaturated = isSaturated;
    }

    public Guid Id { get; private set; }
    public Guid DefectId { get; private set; }
    public long RailRecordId { get; private set; }
    public DateTime ImpactTimeUtc { get; private set; }
    public double EstimatedChainageM { get; private set; }
    public double PositionUncertaintyM { get; private set; }
    public PositionSource PositionSource { get; private set; }
    public TravelDirection Direction { get; private set; }
    public double SpeedKmh { get; private set; }
    public long SessionId { get; private set; }
    public string PassKey { get; private set; } = string.Empty;
    public int PeakRawZ { get; private set; }
    public double MaxMicroRmsZ { get; private set; }
    public double RmsZ { get; private set; }
    public double ImpactScore { get; private set; }
    public bool IsSaturated { get; private set; }

    public RailDefect? Defect { get; private set; }

    public void Relocalize(
        Guid defectId,
        DateTime impactTimeUtc,
        double estimatedChainageM,
        double positionUncertaintyM,
        PositionSource positionSource,
        double speedKmh)
    {
        if (defectId == Guid.Empty)
        {
            throw new ArgumentException("DefectId must not be empty.", nameof(defectId));
        }

        DefectId = defectId;
        ImpactTimeUtc = DateTime.SpecifyKind(impactTimeUtc, DateTimeKind.Utc);
        EstimatedChainageM = Math.Max(0.0, estimatedChainageM);
        PositionUncertaintyM = Math.Max(0.0, positionUncertaintyM);
        PositionSource = positionSource;
        SpeedKmh = Math.Max(0.0, speedKmh);
    }
}
