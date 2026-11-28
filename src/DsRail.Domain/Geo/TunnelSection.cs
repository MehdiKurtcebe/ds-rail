namespace DsRail.Domain.Geo;

public sealed record TunnelSection(double FromM, double ToM)
{
    public double LengthM => Math.Max(0.0, ToM - FromM);

    public bool Contains(double chainageM) => chainageM >= FromM && chainageM <= ToM;
}
