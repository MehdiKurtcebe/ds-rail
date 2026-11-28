using DsRail.Domain.Enums;
using DsRail.Domain.Geo;

namespace DsRail.Domain.Tests.Geo;

public sealed class RailLineTests
{
    private static readonly Lazy<RailLine> MarmarayLine = new(() =>
        RailLine.LoadFromFile(Path.Combine(AppContext.BaseDirectory, "data", "marmaray.json")));

    [Fact]
    public void LoadFromFile_Marmaray_LoadsExpectedTrackStationsAndTunnels()
    {
        RailLine line = MarmarayLine.Value;

        Assert.Equal(43, line.Stations.Count);
        Assert.Equal(4, line.Tunnels.Count);
        Assert.InRange(line.LengthM, 75_640.0, 75_660.0);

        Assert.Equal("Halkalı", line.Stations[0].Name);
        Assert.Equal(0.0, line.Stations[0].ChainageM, precision: 1);
        Assert.Equal("Gebze", line.Stations[^1].Name);
        Assert.InRange(line.Stations[^1].ChainageM, 75_640.0, 75_660.0);

        // Verify the 12.4 km Bosphorus tube tunnel contains Yenikapı, Sirkeci, and Üsküdar
        TunnelSection longestTunnel = line.Tunnels.OrderByDescending(t => t.LengthM).First();
        Assert.InRange(longestTunnel.LengthM, 12_350.0, 12_450.0);

        Station kazlicesme = line.Stations.Single(s => s.Name == "Kazlıçeşme");
        Station yenikapi = line.Stations.Single(s => s.Name == "Yenikapı");
        Station sirkeci = line.Stations.Single(s => s.Name == "Sirkeci");
        Station uskudar = line.Stations.Single(s => s.Name == "Üsküdar");
        Station ayrilikCesmesi = line.Stations.Single(s => s.Name == "Ayrılık Çeşmesi");

        Assert.False(line.InTunnel(kazlicesme.ChainageM));
        Assert.True(line.InTunnel(yenikapi.ChainageM));
        Assert.True(line.InTunnel(sirkeci.ChainageM));
        Assert.True(line.InTunnel(uskudar.ChainageM));
        Assert.False(line.InTunnel(ayrilikCesmesi.ChainageM));
    }

    [Fact]
    public void PositionAt_ClampsBelowZeroAndAboveLineLength()
    {
        RailLine line = MarmarayLine.Value;

        Assert.Equal(line.PositionAt(0.0), line.PositionAt(-250.0));
        Assert.Equal(line.PositionAt(line.LengthM), line.PositionAt(line.LengthM + 500.0));
    }

    [Fact]
    public void Project_OnTrackPointsAlongMarmaray_RoundTripsWithinHalfMeter()
    {
        RailLine line = MarmarayLine.Value;

        for (double chainage = 0.0; chainage <= line.LengthM; chainage += 2500.0)
        {
            GeoPoint point = line.PositionAt(chainage);
            TrackProjection projection = line.Project(point);

            Assert.True(
                Math.Abs(projection.ChainageM - chainage) < 0.5,
                $"Expected chainage {chainage:F1}m but projected {projection.ChainageM:F2}m");
            Assert.True(
                projection.PerpendicularDistanceM < 0.5,
                $"Expected < 0.5m perpendicular distance at {chainage:F1}m, got {projection.PerpendicularDistanceM:F2}m");
        }
    }

    [Theory]
    [InlineData(5.0)]
    [InlineData(55.0)]
    public void Project_SyntheticStraightTrackWithPerpendicularOffset_RecoversChainageAndDistance(double northOffsetM)
    {
        GeoPoint start = new(41.000000, 28.900000);
        GeoPoint end = RailLine.OffsetMeters(start, northM: 0.0, eastM: 1000.0);

        RailLine line = RailLine.Create(
            trackPoints: [start, end],
            stations:
            [
                new Station(0, "Start", 0.0, start),
                new Station(1, "End", 1000.0, end)
            ]);

        GeoPoint truePoint = line.PositionAt(420.0);
        GeoPoint noisyGps = RailLine.OffsetMeters(truePoint, northM: northOffsetM, eastM: 0.0);

        TrackProjection projection = line.Project(noisyGps);

        Assert.InRange(projection.ChainageM, 419.5, 420.5);
        Assert.InRange(projection.PerpendicularDistanceM, northOffsetM - 0.5, northOffsetM + 0.5);
    }

    [Fact]
    public void Project_WithStaleHintAfterLongOutage_FallsBackToFullTrackSearch()
    {
        RailLine line = MarmarayLine.Value;
        double actualChainage = 48_500.0;
        GeoPoint gps = line.PositionAt(actualChainage);

        // Stale hint 20 km away (outside the 1200 m hint window)
        TrackProjection projection = line.Project(gps, hintChainageM: 28_000.0, hintWindowM: 1200.0);

        Assert.InRange(projection.ChainageM, actualChainage - 1.0, actualChainage + 1.0);
        Assert.True(projection.PerpendicularDistanceM < 1.0);
    }

    [Fact]
    public void FindNearestAndNextStation_WorksInBothDirectionsAndTerminals()
    {
        RailLine line = MarmarayLine.Value;
        Station yenikapi = line.Stations.Single(s => s.Name == "Yenikapı");
        Station sirkeci = line.Stations.Single(s => s.Name == "Sirkeci");
        Station kazlicesme = line.Stations.Single(s => s.Name == "Kazlıçeşme");

        Station nearest = line.FindNearestStation(yenikapi.ChainageM + 100.0);
        Assert.Equal("Yenikapı", nearest.Name);

        Station? nextToGebze = line.FindNextStation(yenikapi.ChainageM + 100.0, TravelDirection.Gebze);
        Assert.NotNull(nextToGebze);
        Assert.Equal(sirkeci.Name, nextToGebze.Name);

        Station? nextToHalkali = line.FindNextStation(yenikapi.ChainageM - 100.0, TravelDirection.Halkali);
        Assert.NotNull(nextToHalkali);
        Assert.Equal(kazlicesme.Name, nextToHalkali.Name);

        Assert.Null(line.FindNextStation(line.LengthM, TravelDirection.Gebze));
        Assert.Null(line.FindNextStation(0.0, TravelDirection.Halkali));
    }
}
