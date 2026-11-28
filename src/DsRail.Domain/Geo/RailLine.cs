using System.Text.Json;
using DsRail.Domain.Enums;

namespace DsRail.Domain.Geo;

/// <summary>
/// Represents a 1D-parameterized railway track (polyline + stations + tunnels)
/// supporting forward chainage-to-coordinate interpolation and orthogonal GPS map matching.
/// </summary>
public sealed class RailLine
{
    public const double EarthRadiusM = 6371008.8;
    private const double DegToRad = Math.PI / 180.0;
    private const double RadToDeg = 180.0 / Math.PI;
    private const double HintedFallbackThresholdM = 100.0;

    private readonly double[] _chainages;
    private readonly GeoPoint[] _points;

    private RailLine(
        string name,
        string reference,
        string source,
        string attribution,
        GeoPoint[] points,
        IReadOnlyList<Station> stations,
        IReadOnlyList<TunnelSection> tunnels)
    {
        if (points.Length < 2)
        {
            throw new ArgumentException("A rail line requires at least two track points.", nameof(points));
        }

        if (stations.Count < 2)
        {
            throw new ArgumentException("A rail line requires at least two stations.", nameof(stations));
        }

        Name = name;
        Reference = reference;
        Source = source;
        Attribution = attribution;
        _points = points;
        _chainages = new double[points.Length];

        for (int i = 1; i < points.Length; i++)
        {
            _chainages[i] = _chainages[i - 1] + HaversineDistanceM(points[i - 1], points[i]);
        }

        Stations = stations;
        Tunnels = tunnels;
    }

    public string Name { get; }
    public string Reference { get; }
    public string Source { get; }
    public string Attribution { get; }
    public double LengthM => _chainages[^1];
    public IReadOnlyList<GeoPoint> TrackPoints => _points;
    public IReadOnlyList<Station> Stations { get; }
    public IReadOnlyList<TunnelSection> Tunnels { get; }

    public static RailLine Create(
        IReadOnlyList<GeoPoint> trackPoints,
        IReadOnlyList<Station> stations,
        IReadOnlyList<TunnelSection>? tunnels = null,
        string name = "Synthetic Rail Line",
        string reference = "",
        string source = "",
        string attribution = "")
    {
        ArgumentNullException.ThrowIfNull(trackPoints);
        ArgumentNullException.ThrowIfNull(stations);

        GeoPoint[] points = trackPoints.ToArray();
        List<Station> orderedStations = stations
            .OrderBy(s => s.ChainageM)
            .Select((s, index) => s with { Index = index })
            .ToList();

        List<TunnelSection> orderedTunnels = (tunnels ?? [])
            .OrderBy(t => t.FromM)
            .ToList();

        return new RailLine(name, reference, source, attribution, points, orderedStations, orderedTunnels);
    }

    public static RailLine LoadFromFile(string path)
    {
        if (string.IsNullOrWhiteSpace(path))
        {
            throw new ArgumentException("Track data file path must be provided.", nameof(path));
        }

        string json = File.ReadAllText(path);
        return LoadFromJson(json);
    }

    public static RailLine LoadFromJson(string json)
    {
        if (string.IsNullOrWhiteSpace(json))
        {
            throw new ArgumentException("Track JSON content must not be empty.", nameof(json));
        }

        LineFileDto file = JsonSerializer.Deserialize<LineFileDto>(json, new JsonSerializerOptions(JsonSerializerDefaults.Web))
            ?? throw new InvalidDataException("Failed to deserialize rail line JSON.");

        if (file.Track is not { Length: > 1 })
        {
            throw new InvalidDataException("Rail line JSON must contain at least two track vertices.");
        }

        if (file.Stations is not { Length: > 1 })
        {
            throw new InvalidDataException("Rail line JSON must contain at least two stations.");
        }

        GeoPoint[] points = new GeoPoint[file.Track.Length];
        for (int i = 0; i < file.Track.Length; i++)
        {
            double[] pair = file.Track[i];
            if (pair is not { Length: >= 2 })
            {
                throw new InvalidDataException($"Track vertex at index {i} is malformed.");
            }

            GeoPoint point = new(pair[0], pair[1]);
            if (!point.IsValid)
            {
                throw new InvalidDataException($"Track vertex at index {i} has invalid coordinates.");
            }

            points[i] = point;
        }

        double[] tempChainages = new double[points.Length];
        for (int i = 1; i < points.Length; i++)
        {
            tempChainages[i] = tempChainages[i - 1] + HaversineDistanceM(points[i - 1], points[i]);
        }

        List<Station> stations = file.Stations
            .OrderBy(s => s.ChainageM)
            .Select((s, index) =>
            {
                GeoPoint loc = s.Lat.HasValue && s.Lon.HasValue
                    ? new GeoPoint(s.Lat.Value, s.Lon.Value)
                    : InterpolateOnPolyline(points, tempChainages, s.ChainageM);
                return new Station(index, s.Name, s.ChainageM, loc, s.OffsetFromTrackM ?? 0.0);
            })
            .ToList();

        List<TunnelSection> tunnels = (file.Tunnels ?? [])
            .OrderBy(t => t.FromM)
            .Select(t => new TunnelSection(t.FromM, t.ToM))
            .ToList();

        return new RailLine(
            file.Name ?? string.Empty,
            file.Ref ?? string.Empty,
            file.Source ?? string.Empty,
            file.Attribution ?? string.Empty,
            points,
            stations,
            tunnels);
    }

    /// <summary>
    /// Converts a 1D chainage (metres from Halkalı) to interpolated geographic coordinates on the track.
    /// </summary>
    public GeoPoint PositionAt(double chainageM) =>
        InterpolateOnPolyline(_points, _chainages, chainageM);

    /// <summary>
    /// Projects a raw GPS coordinate orthogonally onto the closest track segment using local tangent plane (ENU) geometry.
    /// When <paramref name="hintChainageM"/> is supplied, searches locally around the hint first and falls back to the
    /// full track if no match lies within 100 m.
    /// </summary>
    public TrackProjection Project(GeoPoint point, double? hintChainageM = null, double hintWindowM = 1200.0)
    {
        if (!point.IsValid)
        {
            throw new ArgumentOutOfRangeException(nameof(point), "GPS coordinate is out of valid WGS84 bounds.");
        }

        if (hintChainageM.HasValue && double.IsFinite(hintChainageM.Value) && hintWindowM > 0.0)
        {
            double loS = Math.Clamp(hintChainageM.Value - hintWindowM, 0.0, LengthM);
            double hiS = Math.Clamp(hintChainageM.Value + hintWindowM, 0.0, LengthM);

            int startSeg = Math.Max(0, FindSegmentIndex(loS) - 1);
            int endSeg = Math.Min(_points.Length - 2, FindSegmentIndex(hiS) + 1);

            TrackProjection localBest = ProjectRange(point, startSeg, endSeg);
            if (localBest.PerpendicularDistanceM <= HintedFallbackThresholdM)
            {
                return localBest;
            }
        }

        return ProjectRange(point, 0, _points.Length - 2);
    }

    public bool InTunnel(double chainageM) => GetTunnelAt(chainageM) is not null;

    public TunnelSection? GetTunnelAt(double chainageM)
    {
        for (int i = 0; i < Tunnels.Count; i++)
        {
            if (Tunnels[i].Contains(chainageM))
            {
                return Tunnels[i];
            }
        }

        return null;
    }

    public Station FindNearestStation(double chainageM)
    {
        double clamped = Math.Clamp(chainageM, 0.0, LengthM);
        Station best = Stations[0];
        double bestDist = Math.Abs(best.ChainageM - clamped);

        for (int i = 1; i < Stations.Count; i++)
        {
            double dist = Math.Abs(Stations[i].ChainageM - clamped);
            if (dist < bestDist)
            {
                bestDist = dist;
                best = Stations[i];
            }
        }

        return best;
    }

    public Station? FindStationByIndex(int index) =>
        index >= 0 && index < Stations.Count ? Stations[index] : null;

    /// <summary>
    /// Returns the next station ahead in the given travel direction (strictly beyond <paramref name="toleranceM"/>).
    /// Returns null if already at or past the terminal station in that direction.
    /// </summary>
    public Station? FindNextStation(double chainageM, TravelDirection direction, double toleranceM = 25.0)
    {
        if (direction == TravelDirection.Gebze)
        {
            for (int i = 0; i < Stations.Count; i++)
            {
                if (Stations[i].ChainageM > chainageM + toleranceM)
                {
                    return Stations[i];
                }
            }

            return null;
        }

        for (int i = Stations.Count - 1; i >= 0; i--)
        {
            if (Stations[i].ChainageM < chainageM - toleranceM)
            {
                return Stations[i];
            }
        }

        return null;
    }

    public static double HaversineDistanceM(GeoPoint a, GeoPoint b)
    {
        double lat1 = a.Lat * DegToRad;
        double lat2 = b.Lat * DegToRad;
        double dLat = lat2 - lat1;
        double dLon = (b.Lon - a.Lon) * DegToRad;
        double sinLat = Math.Sin(dLat * 0.5);
        double sinLon = Math.Sin(dLon * 0.5);
        double h = (sinLat * sinLat) + (Math.Cos(lat1) * Math.Cos(lat2) * sinLon * sinLon);
        return 2.0 * EarthRadiusM * Math.Asin(Math.Sqrt(Math.Clamp(h, 0.0, 1.0)));
    }

    public static GeoPoint OffsetMeters(GeoPoint origin, double northM, double eastM)
    {
        double dLat = northM / EarthRadiusM * RadToDeg;
        double cosLat = Math.Cos(origin.Lat * DegToRad);
        double dLon = cosLat <= 1e-12 ? 0.0 : eastM / (EarthRadiusM * cosLat) * RadToDeg;
        return new GeoPoint(origin.Lat + dLat, origin.Lon + dLon);
    }

    private TrackProjection ProjectRange(GeoPoint point, int startSeg, int endSeg)
    {
        double bestDistSq = double.PositiveInfinity;
        double bestChainage = 0.0;
        GeoPoint bestSnap = _points[startSeg];
        int bestSeg = startSeg;

        for (int i = startSeg; i <= endSeg; i++)
        {
            GeoPoint a = _points[i];
            GeoPoint b = _points[i + 1];

            double refLatRad = ((a.Lat + b.Lat) * 0.5) * DegToRad;
            double mPerDegLat = EarthRadiusM * DegToRad;
            double mPerDegLon = EarthRadiusM * Math.Cos(refLatRad) * DegToRad;

            double abEast = (b.Lon - a.Lon) * mPerDegLon;
            double abNorth = (b.Lat - a.Lat) * mPerDegLat;
            double apEast = (point.Lon - a.Lon) * mPerDegLon;
            double apNorth = (point.Lat - a.Lat) * mPerDegLat;

            double abLenSq = (abEast * abEast) + (abNorth * abNorth);
            double t = abLenSq <= 1e-12
                ? 0.0
                : Math.Clamp(((apEast * abEast) + (apNorth * abNorth)) / abLenSq, 0.0, 1.0);

            double projEast = t * abEast;
            double projNorth = t * abNorth;
            double dx = apEast - projEast;
            double dy = apNorth - projNorth;
            double distSq = (dx * dx) + (dy * dy);

            if (distSq < bestDistSq)
            {
                bestDistSq = distSq;
                bestSeg = i;
                bestChainage = _chainages[i] + (t * (_chainages[i + 1] - _chainages[i]));
                bestSnap = new GeoPoint(
                    a.Lat + (t * (b.Lat - a.Lat)),
                    a.Lon + (t * (b.Lon - a.Lon)));
            }
        }

        double exactPerpDist = HaversineDistanceM(point, bestSnap);
        return new TrackProjection(bestChainage, bestSnap, exactPerpDist, bestSeg);
    }

    private int FindSegmentIndex(double chainageM)
    {
        double clamped = Math.Clamp(chainageM, 0.0, LengthM);
        int idx = Array.BinarySearch(_chainages, clamped);
        if (idx >= 0)
        {
            return Math.Min(idx, _points.Length - 2);
        }

        int insertPoint = ~idx;
        return Math.Clamp(insertPoint - 1, 0, _points.Length - 2);
    }

    private static GeoPoint InterpolateOnPolyline(GeoPoint[] points, double[] chainages, double chainageM)
    {
        double totalLength = chainages[^1];
        double s = Math.Clamp(chainageM, 0.0, totalLength);
        int hi = Array.BinarySearch(chainages, s);
        if (hi >= 0)
        {
            return points[hi];
        }

        hi = ~hi;
        if (hi <= 0)
        {
            return points[0];
        }

        if (hi >= points.Length)
        {
            return points[^1];
        }

        int lo = hi - 1;
        double span = chainages[hi] - chainages[lo];
        double t = span <= 0.0 ? 0.0 : (s - chainages[lo]) / span;
        return new GeoPoint(
            points[lo].Lat + (t * (points[hi].Lat - points[lo].Lat)),
            points[lo].Lon + (t * (points[hi].Lon - points[lo].Lon)));
    }

    private sealed record LineFileDto(
        string? Name,
        string? Ref,
        string? Source,
        string? Attribution,
        double[][]? Track,
        StationDto[]? Stations,
        TunnelDto[]? Tunnels);

    private sealed record StationDto(
        string Name,
        double ChainageM,
        double? Lat,
        double? Lon,
        double? OffsetFromTrackM);

    private sealed record TunnelDto(double FromM, double ToM);
}
