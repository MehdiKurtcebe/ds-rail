namespace DsRail.Domain.Geo;

public readonly record struct GeoPoint(double Lat, double Lon)
{
    public bool IsValid =>
        double.IsFinite(Lat) &&
        double.IsFinite(Lon) &&
        Lat is >= -90.0 and <= 90.0 &&
        Lon is >= -180.0 and <= 180.0;
}
