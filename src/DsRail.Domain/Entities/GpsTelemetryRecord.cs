namespace DsRail.Domain.Entities;

public sealed class GpsTelemetryRecord
{
    private GpsTelemetryRecord()
    {
    }

    public GpsTelemetryRecord(
        string routerId,
        long msgId,
        DateTime recordedAtUtc,
        DateTime receivedAtUtc,
        double lat,
        double lon,
        string route,
        double? projectedChainageM = null,
        bool isOutlier = false)
    {
        if (string.IsNullOrWhiteSpace(routerId))
        {
            throw new ArgumentException("RouterId is required.", nameof(routerId));
        }

        if (msgId <= 0)
        {
            throw new ArgumentOutOfRangeException(nameof(msgId), "MsgId must be positive.");
        }

        if (!double.IsFinite(lat) || lat is < -90.0 or > 90.0)
        {
            throw new ArgumentOutOfRangeException(nameof(lat), "Latitude must be between -90 and 90.");
        }

        if (!double.IsFinite(lon) || lon is < -180.0 or > 180.0)
        {
            throw new ArgumentOutOfRangeException(nameof(lon), "Longitude must be between -180 and 180.");
        }

        RouterId = routerId.Trim();
        MsgId = msgId;
        RecordedAtUtc = DateTime.SpecifyKind(recordedAtUtc, DateTimeKind.Utc);
        ReceivedAtUtc = DateTime.SpecifyKind(receivedAtUtc, DateTimeKind.Utc);
        Lat = lat;
        Lon = lon;
        Route = route?.Trim() ?? string.Empty;
        ProjectedChainageM = projectedChainageM;
        IsOutlier = isOutlier;
    }

    public long Id { get; private set; }
    public string RouterId { get; private set; } = string.Empty;
    public long MsgId { get; private set; }
    public DateTime RecordedAtUtc { get; private set; }
    public DateTime ReceivedAtUtc { get; private set; }
    public double Lat { get; private set; }
    public double Lon { get; private set; }
    public string Route { get; private set; } = string.Empty;
    public double? ProjectedChainageM { get; private set; }
    public bool IsOutlier { get; private set; }

    public void SetProjection(double chainageM, bool isOutlier)
    {
        ProjectedChainageM = chainageM;
        IsOutlier = isOutlier;
    }
}
