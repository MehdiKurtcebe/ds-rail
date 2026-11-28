using DsRail.Application.Abstractions;
using DsRail.Application.Contracts.Monitoring;
using DsRail.Domain.Entities;
using DsRail.Domain.Enums;
using Microsoft.EntityFrameworkCore;

namespace DsRail.Infrastructure.Persistence;

/// <summary>
/// Read-only query implementation using EF Core AsNoTracking projections so HTTP reads
/// incur zero change-tracking overhead.
/// </summary>
public sealed class MonitoringReadStore(AppDbContext dbContext) : IMonitoringReadStore
{
    public async Task<TrainStateDto?> GetLatestTrainStateAsync(CancellationToken cancellationToken)
    {
        TrainStateSnapshot? snapshot = await dbContext.TrainStateSnapshots
            .AsNoTracking()
            .FirstOrDefaultAsync(x => x.Id == TrainStateSnapshot.ActiveKey, cancellationToken);

        if (snapshot is null)
        {
            return null;
        }

        return new TrainStateDto(
            TimestampUtc: DateTime.SpecifyKind(snapshot.TimestampUtc, DateTimeKind.Utc),
            ChainageM: Math.Round(snapshot.ChainageM, 2),
            Lat: Math.Round(snapshot.Lat, 7),
            Lon: Math.Round(snapshot.Lon, 7),
            SpeedKmh: Math.Round(snapshot.SpeedKmh, 2),
            Direction: snapshot.Direction.ToApiString(),
            Source: snapshot.Source.ToApiString(),
            UncertaintyM: Math.Round(snapshot.UncertaintyM, 2));
    }

    public async Task<IReadOnlyList<DefectSummaryDto>> GetConfirmedDefectsAsync(
        double? minConfidence,
        CancellationToken cancellationToken)
    {
        IQueryable<RailDefect> query = dbContext.RailDefects
            .AsNoTracking()
            .Where(d => d.IsConfirmed);

        if (minConfidence.HasValue)
        {
            double threshold = minConfidence.Value;
            query = query.Where(d => d.Confidence >= threshold);
        }

        return await query
            .OrderBy(d => d.ChainageM)
            .Select(d => new DefectSummaryDto(
                d.Id,
                Math.Round(d.ChainageM, 2),
                Math.Round(d.Lat, 7),
                Math.Round(d.Lon, 7),
                Math.Round(d.Confidence, 3),
                d.PassCount,
                DateTime.SpecifyKind(d.FirstSeenUtc, DateTimeKind.Utc),
                DateTime.SpecifyKind(d.LastSeenUtc, DateTimeKind.Utc)))
            .ToListAsync(cancellationToken);
    }

    public async Task<DefectDetailDto?> GetDefectDetailAsync(Guid id, CancellationToken cancellationToken)
    {
        RailDefect? defect = await dbContext.RailDefects
            .AsNoTracking()
            .Include(d => d.Measurements)
            .FirstOrDefaultAsync(d => d.Id == id, cancellationToken);

        if (defect is null)
        {
            return null;
        }

        List<DefectMeasurementDto> measurements = defect.Measurements
            .OrderByDescending(m => m.ImpactTimeUtc)
            .Select(m => new DefectMeasurementDto(
                m.Id,
                m.RailRecordId,
                DateTime.SpecifyKind(m.ImpactTimeUtc, DateTimeKind.Utc),
                Math.Round(m.EstimatedChainageM, 2),
                Math.Round(m.PositionUncertaintyM, 2),
                m.PositionSource.ToApiString(),
                m.Direction.ToApiString(),
                Math.Round(m.SpeedKmh, 2),
                m.SessionId,
                m.PassKey,
                m.PeakRawZ,
                m.MaxMicroRmsZ,
                m.RmsZ,
                m.ImpactScore,
                m.IsSaturated))
            .ToList();

        return new DefectDetailDto(
            defect.Id,
            Math.Round(defect.ChainageM, 2),
            Math.Round(defect.Lat, 7),
            Math.Round(defect.Lon, 7),
            Math.Round(defect.Confidence, 3),
            defect.PassCount,
            DateTime.SpecifyKind(defect.FirstSeenUtc, DateTimeKind.Utc),
            DateTime.SpecifyKind(defect.LastSeenUtc, DateTimeKind.Utc),
            measurements);
    }
}
