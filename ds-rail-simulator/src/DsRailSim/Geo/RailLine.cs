using System.Text.Json;

namespace DsRailSim.Geo;

public readonly record struct GeoPoint(double Lat, double Lon);

public sealed record Station(string Name, double ChainageM);

public sealed record TunnelSection(double FromM, double ToM)
{
    public bool Contains(double chainageM) => chainageM >= FromM && chainageM <= ToM;
}

public sealed class RailLine
{
    private const double EarthRadiusM = 6371008.8;

    private readonly double[] _chainage;
    private readonly double[] _lat;
    private readonly double[] _lon;

    private RailLine(string attribution, double[] lat, double[] lon, IReadOnlyList<Station> stations,
        IReadOnlyList<TunnelSection> tunnels)
    {
        Attribution = attribution;
        _lat = lat;
        _lon = lon;
        _chainage = new double[lat.Length];
        for (int i = 1; i < lat.Length; i++)
        {
            _chainage[i] = _chainage[i - 1] + Haversine(new GeoPoint(lat[i - 1], lon[i - 1]), new GeoPoint(lat[i], lon[i]));
        }

        Stations = stations;
        Tunnels = tunnels;
    }

    public string Attribution { get; }
    public double LengthM => _chainage[^1];
    public IReadOnlyList<Station> Stations { get; }
    public IReadOnlyList<TunnelSection> Tunnels { get; }

    public static RailLine Load(string path)
    {
        LineFile file = JsonSerializer.Deserialize<LineFile>(File.ReadAllText(path), new JsonSerializerOptions(JsonSerializerDefaults.Web))
            ?? throw new InvalidDataException($"Hat dosyası okunamadı: {path}");

        if (file.Track is not { Length: > 1 } || file.Stations is not { Length: > 1 })
        {
            throw new InvalidDataException($"Hat dosyasında iz ya da istasyon yok: {path}");
        }

        double[] lat = file.Track.Select(p => p[0]).ToArray();
        double[] lon = file.Track.Select(p => p[1]).ToArray();
        List<Station> stations = file.Stations
            .OrderBy(s => s.ChainageM)
            .Select(s => new Station(s.Name, s.ChainageM))
            .ToList();
        List<TunnelSection> tunnels = (file.Tunnels ?? []).Select(t => new TunnelSection(t.FromM, t.ToM)).ToList();

        return new RailLine(file.Attribution ?? string.Empty, lat, lon, stations, tunnels);
    }

    public GeoPoint PositionAt(double chainageM)
    {
        double s = Math.Clamp(chainageM, 0, LengthM);
        int hi = Array.BinarySearch(_chainage, s);
        if (hi >= 0)
        {
            return new GeoPoint(_lat[hi], _lon[hi]);
        }

        hi = ~hi;
        int lo = hi - 1;
        double span = _chainage[hi] - _chainage[lo];
        double t = span <= 0 ? 0 : (s - _chainage[lo]) / span;
        return new GeoPoint(_lat[lo] + (t * (_lat[hi] - _lat[lo])), _lon[lo] + (t * (_lon[hi] - _lon[lo])));
    }

    public bool InTunnel(double chainageM) => Tunnels.Any(t => t.Contains(chainageM));

    public static GeoPoint Offset(GeoPoint p, double northM, double eastM)
    {
        double dLat = northM / EarthRadiusM * (180 / Math.PI);
        double dLon = eastM / (EarthRadiusM * Math.Cos(p.Lat * Math.PI / 180)) * (180 / Math.PI);
        return new GeoPoint(p.Lat + dLat, p.Lon + dLon);
    }

    public static double Haversine(GeoPoint a, GeoPoint b)
    {
        double p1 = a.Lat * Math.PI / 180;
        double p2 = b.Lat * Math.PI / 180;
        double dp = p2 - p1;
        double dl = (b.Lon - a.Lon) * Math.PI / 180;
        double h = (Math.Sin(dp / 2) * Math.Sin(dp / 2)) + (Math.Cos(p1) * Math.Cos(p2) * Math.Sin(dl / 2) * Math.Sin(dl / 2));
        return 2 * EarthRadiusM * Math.Asin(Math.Sqrt(h));
    }

    private sealed record LineFile(
        string? Attribution,
        double[][]? Track,
        StationDto[]? Stations,
        TunnelDto[]? Tunnels);

    private sealed record StationDto(string Name, double ChainageM);

    private sealed record TunnelDto(double FromM, double ToM);
}
