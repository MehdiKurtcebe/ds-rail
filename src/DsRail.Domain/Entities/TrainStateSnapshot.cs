using DsRail.Domain.Enums;
using DsRail.Domain.ValueObjects;

namespace DsRail.Domain.Entities;

public sealed class TrainStateSnapshot
{
    public const string ActiveKey = "active";

    private TrainStateSnapshot()
    {
    }

    public TrainStateSnapshot(string id, TrainState state, ClockSyncEstimate clockSync, DateTime updatedAtUtc)
    {
        if (string.IsNullOrWhiteSpace(id))
        {
            throw new ArgumentException("Snapshot Id is required.", nameof(id));
        }

        Id = id.Trim();
        Apply(state, clockSync, updatedAtUtc);
    }

    public string Id { get; private set; } = ActiveKey;
    public DateTime TimestampUtc { get; private set; }
    public double ChainageM { get; private set; }
    public double Lat { get; private set; }
    public double Lon { get; private set; }
    public double SpeedKmh { get; private set; }
    public TravelDirection Direction { get; private set; }
    public PositionSource Source { get; private set; }
    public double UncertaintyM { get; private set; }
    public double ClockOffsetSeconds { get; private set; }
    public double ClockDriftPpm { get; private set; }
    public double ClockConfidence { get; private set; }
    public DateTime UpdatedAtUtc { get; private set; }

    public void Apply(TrainState state, ClockSyncEstimate clockSync, DateTime updatedAtUtc)
    {
        ArgumentNullException.ThrowIfNull(state);

        TimestampUtc = DateTime.SpecifyKind(state.TimestampUtc, DateTimeKind.Utc);
        ChainageM = state.ChainageM;
        Lat = state.Lat;
        Lon = state.Lon;
        SpeedKmh = state.SpeedKmh;
        Direction = state.Direction;
        Source = state.Source;
        UncertaintyM = state.UncertaintyM;
        ClockOffsetSeconds = clockSync.OffsetSeconds;
        ClockDriftPpm = clockSync.DriftPpm;
        ClockConfidence = clockSync.Confidence;
        UpdatedAtUtc = DateTime.SpecifyKind(updatedAtUtc, DateTimeKind.Utc);
    }

    public TrainState ToTrainState() => new(
        TimestampUtc,
        ChainageM,
        Lat,
        Lon,
        SpeedKmh,
        Direction,
        Source,
        UncertaintyM);
}
