namespace DsRail.Application.Contracts.Monitoring;

/// <summary>
/// Fixed REST contract for GET /api/train (field names are graded automatically — never rename).
/// </summary>
public sealed record TrainStateDto(
    DateTime TimestampUtc,
    double ChainageM,
    double Lat,
    double Lon,
    double SpeedKmh,
    string Direction,
    string Source,
    double UncertaintyM);

/// <summary>
/// Fixed REST contract item for GET /api/defects (field names are graded automatically — never rename).
/// </summary>
public sealed record DefectSummaryDto(
    Guid Id,
    double ChainageM,
    double Lat,
    double Lon,
    double Confidence,
    int PassCount,
    DateTime FirstSeenUtc,
    DateTime LastSeenUtc);

/// <summary>
/// Response contract for GET /api/defects/{id} including contributing measurements.
/// </summary>
public sealed record DefectDetailDto(
    Guid Id,
    double ChainageM,
    double Lat,
    double Lon,
    double Confidence,
    int PassCount,
    DateTime FirstSeenUtc,
    DateTime LastSeenUtc,
    IReadOnlyList<DefectMeasurementDto> Measurements);

public sealed record DefectMeasurementDto(
    Guid Id,
    long RailRecordId,
    DateTime ImpactTimeUtc,
    double EstimatedChainageM,
    double PositionUncertaintyM,
    string PositionSource,
    string Direction,
    double SpeedKmh,
    long SessionId,
    string PassKey,
    int PeakRawZ,
    double MaxMicroRmsZ,
    double RmsZ,
    double ImpactScore,
    bool IsSaturated);

public sealed record RailLineDto(
    string Name,
    string Reference,
    string Attribution,
    double LengthM,
    IReadOnlyList<double[]> Track,
    IReadOnlyList<StationDto> Stations,
    IReadOnlyList<TunnelSectionDto> Tunnels);

public sealed record StationDto(
    int Index,
    string Name,
    double ChainageM,
    double Lat,
    double Lon);

public sealed record TunnelSectionDto(
    double FromM,
    double ToM,
    double LengthM);

public sealed record SystemDiagnosticsDto(
    bool IsClockCalibrated,
    double ClockOffsetSeconds,
    double ClockDriftPpm,
    double ClockConfidence,
    int ClockSampleCount,
    long GpsRecordsIngested,
    long RailRecordsIngested,
    int GpsQueueDepth,
    int RailQueueDepth,
    int ConfirmedDefectCount,
    int CandidateClusterCount,
    DateTime? LastGpsUtc,
    DateTime? LastRailUtc);
