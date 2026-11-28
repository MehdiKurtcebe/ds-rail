namespace DsRail.Domain.Enums;

public enum TravelDirection
{
    Halkali = -1,
    Gebze = 1
}

public static class TravelDirectionExtensions
{
    public const string GebzeApiValue = "Gebze";
    public const string HalkaliApiValue = "Halkalı";

    public static string ToApiString(this TravelDirection direction) =>
        direction == TravelDirection.Gebze ? GebzeApiValue : HalkaliApiValue;

    public static int Sign(this TravelDirection direction) =>
        direction == TravelDirection.Gebze ? 1 : -1;

    public static TravelDirection Opposite(this TravelDirection direction) =>
        direction == TravelDirection.Gebze ? TravelDirection.Halkali : TravelDirection.Gebze;

    public static bool TryParseFromRoute(string? route, out TravelDirection direction)
    {
        if (string.IsNullOrWhiteSpace(route))
        {
            direction = default;
            return false;
        }

        if (route.Contains("Halkalı - Gebze", StringComparison.OrdinalIgnoreCase) ||
            route.Contains("Halkali - Gebze", StringComparison.OrdinalIgnoreCase))
        {
            direction = TravelDirection.Gebze;
            return true;
        }

        if (route.Contains("Gebze - Halkalı", StringComparison.OrdinalIgnoreCase) ||
            route.Contains("Gebze - Halkali", StringComparison.OrdinalIgnoreCase))
        {
            direction = TravelDirection.Halkali;
            return true;
        }

        direction = default;
        return false;
    }

    public static bool TryParseFromApiString(string? value, out TravelDirection direction)
    {
        if (string.Equals(value, GebzeApiValue, StringComparison.OrdinalIgnoreCase))
        {
            direction = TravelDirection.Gebze;
            return true;
        }

        if (string.Equals(value, HalkaliApiValue, StringComparison.OrdinalIgnoreCase) ||
            string.Equals(value, "Halkali", StringComparison.OrdinalIgnoreCase))
        {
            direction = TravelDirection.Halkali;
            return true;
        }

        direction = default;
        return false;
    }
}
