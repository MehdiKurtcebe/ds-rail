using DsRail.Application.Abstractions;
using DsRail.Domain.Geo;
using Microsoft.Extensions.Configuration;

namespace DsRail.Infrastructure.Services;

public sealed class RailLineProvider : IRailLineProvider
{
    public RailLineProvider(IConfiguration configuration)
    {
        string configuredPath = configuration["RailLine:DataPath"] ?? "data/marmaray.json";
        string resolvedPath = ResolvePath(configuredPath);
        Line = RailLine.LoadFromFile(resolvedPath);
    }

    public RailLine Line { get; }

    private static string ResolvePath(string configuredPath)
    {
        if (Path.IsPathRooted(configuredPath) && File.Exists(configuredPath))
        {
            return configuredPath;
        }

        string baseCandidate = Path.Combine(AppContext.BaseDirectory, configuredPath);
        if (File.Exists(baseCandidate))
        {
            return baseCandidate;
        }

        string cwdCandidate = Path.GetFullPath(configuredPath);
        if (File.Exists(cwdCandidate))
        {
            return cwdCandidate;
        }

        throw new FileNotFoundException($"Marmaray track data file was not found at '{configuredPath}'.", configuredPath);
    }
}

public sealed class SystemClock : ISystemClock
{
    public DateTime UtcNow => DateTime.UtcNow;
}
