using DsRail.Application.Contracts.Auth;
using DsRail.Application.Contracts.Monitoring;
using DsRail.Domain.Algorithms;
using DsRail.Domain.Entities;
using DsRail.Domain.Enums;
using DsRail.Domain.Geo;
using DsRail.Domain.ValueObjects;

namespace DsRail.Application.Common.Mapping;

public static class MonitoringMapper
{
    public static TrainStateDto ToDto(this TrainState state) => new(
        TimestampUtc: DateTime.SpecifyKind(state.TimestampUtc, DateTimeKind.Utc),
        ChainageM: Math.Round(state.ChainageM, 2),
        Lat: Math.Round(state.Lat, 7),
        Lon: Math.Round(state.Lon, 7),
        SpeedKmh: Math.Round(state.SpeedKmh, 2),
        Direction: state.Direction.ToApiString(),
        Source: state.Source.ToApiString(),
        UncertaintyM: Math.Round(state.UncertaintyM, 2));

    public static DefectSummaryDto ToSummaryDto(this ClusteredDefect defect) => new(
        Id: defect.Id,
        ChainageM: Math.Round(defect.ChainageM, 2),
        Lat: Math.Round(defect.Lat, 7),
        Lon: Math.Round(defect.Lon, 7),
        Confidence: Math.Round(defect.Confidence, 3),
        PassCount: defect.PassCount,
        FirstSeenUtc: DateTime.SpecifyKind(defect.FirstSeenUtc, DateTimeKind.Utc),
        LastSeenUtc: DateTime.SpecifyKind(defect.LastSeenUtc, DateTimeKind.Utc));

    public static RailLineDto ToDto(this RailLine line) => new(
        Name: line.Name,
        Reference: line.Reference,
        Attribution: line.Attribution,
        LengthM: Math.Round(line.LengthM, 1),
        Track: line.TrackPoints.Select(p => new[] { p.Lat, p.Lon }).ToList(),
        Stations: line.Stations.Select(s => new StationDto(s.Index, s.Name, Math.Round(s.ChainageM, 1), s.Location.Lat, s.Location.Lon)).ToList(),
        Tunnels: line.Tunnels.Select(t => new TunnelSectionDto(Math.Round(t.FromM, 1), Math.Round(t.ToM, 1), Math.Round(t.LengthM, 1))).ToList());

    public static UserProfileDto ToProfileDto(this User user) => new(
        Id: user.Id,
        Email: user.Email,
        DisplayName: user.DisplayName,
        CreatedAtUtc: DateTime.SpecifyKind(user.CreatedAtUtc, DateTimeKind.Utc));
}
