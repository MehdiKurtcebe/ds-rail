using DsRail.Domain;
using DsRail.Domain.Entities;
using DsRail.Domain.Enums;
using DsRail.Domain.ValueObjects;

namespace DsRail.Domain.Tests.Entities;

public sealed class DomainModelTests
{
    [Theory]
    [InlineData("Marmaray: Halkalı - Gebze", TravelDirection.Gebze, "Gebze")]
    [InlineData("Marmaray: Gebze - Halkalı", TravelDirection.Halkali, "Halkalı")]
    public void TravelDirection_ParsesSimulatorRoutesAndMapsToExactApiValues(
        string route,
        TravelDirection expected,
        string expectedApiString)
    {
        bool parsed = TravelDirectionExtensions.TryParseFromRoute(route, out TravelDirection actual);

        Assert.True(parsed);
        Assert.Equal(expected, actual);
        Assert.Equal(expectedApiString, actual.ToApiString());
    }

    [Fact]
    public void PositionSource_MapsToExactApiValues()
    {
        Assert.Equal("gps", PositionSource.Gps.ToApiString());
        Assert.Equal("estimate", PositionSource.Estimate.ToApiString());
    }

    [Fact]
    public void ClockSyncEstimate_ToSensorUtcAndToGpsUtc_RoundTripsWithOffsetAndDrift()
    {
        DateTime refUtc = new(2026, 11, 17, 8, 0, 0, DateTimeKind.Utc);
        ClockSyncEstimate estimate = new(
            OffsetSeconds: -3.25,
            DriftPpm: 48.0,
            ReferenceUtc: refUtc,
            Confidence: 0.95,
            SampleCount: 12);

        DateTime gpsTime = refUtc.AddHours(3.5);
        DateTime sensorTime = estimate.ToSensorUtc(gpsTime);
        DateTime recoveredGps = estimate.ToGpsUtc(sensorTime);

        // At +3.5h (12600 s), +48 ppm drift adds 0.6048 s -> net offset = -2.6452 s
        double expectedNetOffsetS = -3.25 + (12_600.0 * 48.0 / 1_000_000.0);
        Assert.InRange((sensorTime - gpsTime).TotalSeconds, expectedNetOffsetS - 1e-6, expectedNetOffsetS + 1e-6);
        Assert.InRange(Math.Abs((recoveredGps - gpsTime).TotalMilliseconds), 0.0, 0.01);
    }

    [Fact]
    public void RailTelemetryRecord_ComputesImpactTimestampAndSaturationFlag()
    {
        DateTime ts = new(2026, 11, 17, 9, 41, 5, 412, DateTimeKind.Utc);
        RailTelemetryRecord record = new(
            routerId: "MR-RTR-207",
            unitId: "unit-1",
            msgId: 912,
            canId: 3,
            sensorTsUtc: ts,
            receivedAtUtc: ts.AddSeconds(1),
            recordType: "rail",
            sessionId: 4127,
            sequence: 38,
            firstSampleIndex: 18_734_000,
            rmsX: 0.05, rmsY: 0.06, rmsZ: 0.08,
            maxMicroRmsX: 0.07, maxMicroRmsY: 0.09, maxMicroRmsZ: 0.35,
            peakRawX: 4000, peakRawY: 6000, peakRawZ: DomainConstants.MaxRawPeakCount,
            peakOffsetX: 729, peakOffsetY: 730, peakOffsetZ: 731,
            sampleCount: 1000,
            flags: DomainConstants.SaturationFlagMask);

        Assert.True(record.IsSaturated);
        Assert.Equal(ts.AddMilliseconds(731), record.ImpactTimeSensorUtc);
    }

    [Fact]
    public void RailDefect_ClampsConfidenceAndPreservesChronology()
    {
        DateTime first = new(2026, 11, 17, 8, 12, 44, DateTimeKind.Utc);
        DateTime earlier = first.AddMinutes(-5);

        RailDefect defect = new(
            id: Guid.NewGuid(),
            chainageM: 18492.0,
            lat: 41.0021550,
            lon: 28.9139021,
            confidence: 1.45,
            passCount: 4,
            firstSeenUtc: first,
            lastSeenUtc: earlier,
            isConfirmed: true,
            updatedAtUtc: first);

        Assert.Equal(1.0, defect.Confidence);
        Assert.Equal(first, defect.LastSeenUtc);
        Assert.True(defect.IsConfirmed);
    }

    [Fact]
    public void RefreshToken_TracksExpirationAndRevocationLifecycle()
    {
        DateTime created = new(2026, 11, 17, 10, 0, 0, DateTimeKind.Utc);
        DateTime expires = created.AddDays(7);

        RefreshToken token = new(Guid.NewGuid(), Guid.NewGuid(), "hash-1", created, expires);

        Assert.True(token.IsActive(created.AddDays(1)));
        Assert.False(token.IsActive(expires));

        token.Revoke(created.AddDays(2), replacedByTokenHash: "hash-2");
        Assert.True(token.IsRevoked);
        Assert.False(token.IsActive(created.AddDays(3)));
        Assert.Equal("hash-2", token.ReplacedByTokenHash);
    }
}
