namespace DsRail.Domain.Geo;

public sealed record Station(
    int Index,
    string Name,
    double ChainageM,
    GeoPoint Location,
    double OffsetFromTrackM = 0.0);
