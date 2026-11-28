namespace DsRailSim.Simulation;

internal static class RandomExtensions
{
    public static double Range(this Random rng, double min, double max) => min + (rng.NextDouble() * (max - min));

    public static bool Chance(this Random rng, double probability) => rng.NextDouble() < probability;

    public static double Gaussian(this Random rng, double mean = 0, double sigma = 1)
    {
        double u1 = 1.0 - rng.NextDouble();
        double u2 = rng.NextDouble();
        return mean + (sigma * Math.Sqrt(-2.0 * Math.Log(u1)) * Math.Cos(2.0 * Math.PI * u2));
    }

    public static double Exponential(this Random rng, double mean) => -mean * Math.Log(1.0 - rng.NextDouble());
}
