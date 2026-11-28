namespace DsRail.Domain.Enums;

public enum PositionSource
{
    Gps = 0,
    Estimate = 1
}

public static class PositionSourceExtensions
{
    public const string GpsApiValue = "gps";
    public const string EstimateApiValue = "estimate";

    public static string ToApiString(this PositionSource source) =>
        source == PositionSource.Gps ? GpsApiValue : EstimateApiValue;

    public static bool TryParseFromApiString(string? value, out PositionSource source)
    {
        if (string.Equals(value, GpsApiValue, StringComparison.OrdinalIgnoreCase))
        {
            source = PositionSource.Gps;
            return true;
        }

        if (string.Equals(value, EstimateApiValue, StringComparison.OrdinalIgnoreCase))
        {
            source = PositionSource.Estimate;
            return true;
        }

        source = default;
        return false;
    }
}
