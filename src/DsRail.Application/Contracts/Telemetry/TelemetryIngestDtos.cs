using System.Text.Json.Serialization;

namespace DsRail.Application.Contracts.Telemetry;

public sealed record GpsIngestMessageDto(
    [property: JsonPropertyName("routerId")] string RouterId,
    [property: JsonPropertyName("msgId")] long MsgId,
    [property: JsonPropertyName("payload")] GpsPayloadDto? Payload);

public sealed record GpsPayloadDto(
    [property: JsonPropertyName("ts")] string Ts,
    [property: JsonPropertyName("lat")] double Lat,
    [property: JsonPropertyName("lon")] double Lon,
    [property: JsonPropertyName("route")] string Route);

public sealed record FeatureIngestMessageDto(
    [property: JsonPropertyName("routerId")] string RouterId,
    [property: JsonPropertyName("unitId")] string UnitId,
    [property: JsonPropertyName("msgId")] long MsgId,
    [property: JsonPropertyName("payload")] RailRecordPayloadDto? Payload);

public sealed record RailRecordPayloadDto(
    [property: JsonPropertyName("uuid")] string Uuid,
    [property: JsonPropertyName("mid")] long Mid,
    [property: JsonPropertyName("can_id")] int CanId,
    [property: JsonPropertyName("ts")] string Ts,
    [property: JsonPropertyName("source_row_id")] long SourceRowId,
    [property: JsonPropertyName("record_type")] string RecordType,
    [property: JsonPropertyName("rail_record")] RailRecordDto? RailRecord);

public sealed record RailRecordDto
{
    [JsonPropertyName("session_id")] public long SessionId { get; init; }
    [JsonPropertyName("sequence")] public long Sequence { get; init; }
    [JsonPropertyName("first_sample_index")] public long FirstSampleIndex { get; init; }
    [JsonPropertyName("rms_x")] public double RmsX { get; init; }
    [JsonPropertyName("rms_y")] public double RmsY { get; init; }
    [JsonPropertyName("rms_z")] public double RmsZ { get; init; }
    [JsonPropertyName("max_micro_rms_x")] public double MaxMicroRmsX { get; init; }
    [JsonPropertyName("max_micro_rms_y")] public double MaxMicroRmsY { get; init; }
    [JsonPropertyName("max_micro_rms_z")] public double MaxMicroRmsZ { get; init; }
    [JsonPropertyName("peak_raw_x")] public int PeakRawX { get; init; }
    [JsonPropertyName("peak_raw_y")] public int PeakRawY { get; init; }
    [JsonPropertyName("peak_raw_z")] public int PeakRawZ { get; init; }
    [JsonPropertyName("peak_offset_x")] public int PeakOffsetX { get; init; }
    [JsonPropertyName("peak_offset_y")] public int PeakOffsetY { get; init; }
    [JsonPropertyName("peak_offset_z")] public int PeakOffsetZ { get; init; }
    [JsonPropertyName("sample_count")] public int SampleCount { get; init; }
    [JsonPropertyName("flags")] public int Flags { get; init; }
}
