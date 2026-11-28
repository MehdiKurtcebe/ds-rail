namespace DsRail.Domain.Geo;

public readonly record struct TrackProjection(
    double ChainageM,
    GeoPoint SnappedPoint,
    double PerpendicularDistanceM,
    int SegmentIndex);
