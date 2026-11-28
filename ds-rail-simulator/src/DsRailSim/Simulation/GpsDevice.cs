using DsRailSim.Geo;
using DsRailSim.Transport;

namespace DsRailSim.Simulation;

public enum GpsState
{
    Ok,
    Tunnel,
    SignalLost
}

public sealed class GpsDevice(RailLine line, Random rng, DeviceLink link, string routerId)
{
    private long _msgId;

    public GpsState State { get; private set; } = GpsState.Ok;

    public void Tick(DateTime utc, Train train, bool signalLost)
    {
        if (line.InTunnel(train.ChainageM))
        {
            State = GpsState.Tunnel;
        }
        else if (signalLost)
        {
            State = GpsState.SignalLost;
        }
        else
        {
            State = GpsState.Ok;
        }

        if (State != GpsState.Ok)
        {
            return;
        }

        GeoPoint actual = line.PositionAt(train.ChainageM);
        double sigma = rng.Chance(0.02) ? rng.Range(25, 70) : 4.0;
        GeoPoint fix = RailLine.Offset(actual, rng.Gaussian(0, sigma), rng.Gaussian(0, sigma));

        link.Enqueue(new GpsIngestMessage(
            routerId,
            ++_msgId,
            new GpsPayload(
                utc.ToString("yyyy-MM-ddTHH:mm:ssZ"),
                Math.Round(fix.Lat, 7),
                Math.Round(fix.Lon, 7),
                train.RouteName)));
    }
}
