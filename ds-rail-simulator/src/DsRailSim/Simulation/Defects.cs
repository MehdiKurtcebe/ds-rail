using DsRailSim.Geo;

namespace DsRailSim.Simulation;

public sealed record RailDefect(double ChainageM, double Severity);

public static class DefectGenerator
{
    private const double MinSeparationM = 400;

    public static IReadOnlyList<RailDefect> Generate(RailLine line, Random rng, int count)
    {
        var positions = new List<double>();
        TunnelSection? longest = line.Tunnels.OrderByDescending(t => t.ToM - t.FromM).FirstOrDefault();
        int inTunnel = longest is null ? 0 : Math.Min(2, count);

        for (int i = 0; i < inTunnel; i++)
        {
            TryPlace(positions, rng, longest!.FromM + 300, longest.ToM - 300);
        }

        int guard = 0;
        while (positions.Count < count && guard++ < 10_000)
        {
            TryPlace(positions, rng, 300, line.LengthM - 300);
        }

        return positions
            .OrderBy(p => p)
            .Select(s =>
            {
                double severity = rng.Chance(0.3) ? rng.Range(0.12, 0.3) : rng.Range(0.35, 1.0);
                return new RailDefect(s, severity);
            })
            .ToList();
    }

    private static void TryPlace(List<double> positions, Random rng, double from, double to)
    {
        for (int attempt = 0; attempt < 200; attempt++)
        {
            double s = rng.Range(from, to);
            if (positions.All(p => Math.Abs(p - s) >= MinSeparationM))
            {
                positions.Add(s);
                return;
            }
        }
    }
}
