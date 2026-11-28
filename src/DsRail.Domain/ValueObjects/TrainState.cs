using DsRail.Domain.Enums;

namespace DsRail.Domain.ValueObjects;

public sealed record TrainState(
    DateTime TimestampUtc,
    double ChainageM,
    double Lat,
    double Lon,
    double SpeedKmh,
    TravelDirection Direction,
    PositionSource Source,
    double UncertaintyM);
