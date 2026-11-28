namespace DsRail.Domain.Entities;

public sealed class RailDefect
{
    private readonly List<DefectMeasurement> _measurements = [];

    private RailDefect()
    {
    }

    public RailDefect(
        Guid id,
        double chainageM,
        double lat,
        double lon,
        double confidence,
        int passCount,
        DateTime firstSeenUtc,
        DateTime lastSeenUtc,
        bool isConfirmed,
        DateTime updatedAtUtc)
    {
        if (id == Guid.Empty)
        {
            throw new ArgumentException("Defect Id must not be empty.", nameof(id));
        }

        Id = id;
        UpdateSummary(chainageM, lat, lon, confidence, passCount, firstSeenUtc, lastSeenUtc, isConfirmed, updatedAtUtc);
    }

    public Guid Id { get; private set; }
    public double ChainageM { get; private set; }
    public double Lat { get; private set; }
    public double Lon { get; private set; }
    public double Confidence { get; private set; }
    public int PassCount { get; private set; }
    public DateTime FirstSeenUtc { get; private set; }
    public DateTime LastSeenUtc { get; private set; }
    public bool IsConfirmed { get; private set; }
    public DateTime UpdatedAtUtc { get; private set; }

    public IReadOnlyCollection<DefectMeasurement> Measurements => _measurements;

    public void UpdateSummary(
        double chainageM,
        double lat,
        double lon,
        double confidence,
        int passCount,
        DateTime firstSeenUtc,
        DateTime lastSeenUtc,
        bool isConfirmed,
        DateTime updatedAtUtc)
    {
        if (!double.IsFinite(chainageM) || chainageM < 0.0)
        {
            throw new ArgumentOutOfRangeException(nameof(chainageM), "ChainageM must be non-negative.");
        }

        if (passCount < 1)
        {
            throw new ArgumentOutOfRangeException(nameof(passCount), "PassCount must be at least 1.");
        }

        DateTime first = DateTime.SpecifyKind(firstSeenUtc, DateTimeKind.Utc);
        DateTime last = DateTime.SpecifyKind(lastSeenUtc, DateTimeKind.Utc);
        if (last < first)
        {
            last = first;
        }

        ChainageM = chainageM;
        Lat = lat;
        Lon = lon;
        Confidence = Math.Clamp(confidence, 0.0, 1.0);
        PassCount = passCount;
        FirstSeenUtc = first;
        LastSeenUtc = last;
        IsConfirmed = isConfirmed;
        UpdatedAtUtc = DateTime.SpecifyKind(updatedAtUtc, DateTimeKind.Utc);
    }

    public void AddMeasurement(DefectMeasurement measurement)
    {
        ArgumentNullException.ThrowIfNull(measurement);
        _measurements.Add(measurement);
    }
}
