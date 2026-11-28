using System.Text.Json;
using DsRail.Application.Abstractions;
using DsRail.Application.Contracts.Telemetry;
using DsRail.Application.Features.Telemetry;
using DsRail.Domain.Entities;
using FluentValidation;
using FluentValidation.Results;
using Microsoft.AspNetCore.SignalR;

namespace DsRail.Api.Hubs;

/// <summary>
/// SignalR ingestion hub matching simulator endpoint `/feature-telemetry` (`ingest` method).
/// Validates payloads and enqueues non-blockingly into the bounded Channel queue (never accesses DbContext directly).
/// </summary>
public sealed class FeatureTelemetryHub(
    IIngestionQueue queue,
    IValidator<FeatureIngestMessageDto> validator,
    ISystemClock clock,
    ILogger<FeatureTelemetryHub> logger) : Hub
{
    private static readonly JsonSerializerOptions JsonOptions = new(JsonSerializerDefaults.Web);

    public override Task OnConnectedAsync()
    {
        string routerId = Context.GetHttpContext()?.Request.Query["routerId"].ToString() ?? "unknown";
        logger.LogInformation("RAIL sensor connected: RouterId={RouterId}, ConnectionId={ConnectionId}", routerId, Context.ConnectionId);
        return base.OnConnectedAsync();
    }

    public override Task OnDisconnectedAsync(Exception? exception)
    {
        string routerId = Context.GetHttpContext()?.Request.Query["routerId"].ToString() ?? "unknown";
        if (exception is not null)
        {
            logger.LogWarning(exception, "RAIL sensor disconnected with error: RouterId={RouterId}, ConnectionId={ConnectionId}", routerId, Context.ConnectionId);
        }
        else
        {
            logger.LogInformation("RAIL sensor disconnected: RouterId={RouterId}, ConnectionId={ConnectionId}", routerId, Context.ConnectionId);
        }

        return base.OnDisconnectedAsync(exception);
    }

    public async Task Ingest(JsonElement rawMessage)
    {
        FeatureIngestMessageDto? dto;
        try
        {
            dto = rawMessage.Deserialize<FeatureIngestMessageDto>(JsonOptions);
        }
        catch (JsonException ex)
        {
            logger.LogWarning(ex, "Rejected malformed RAIL JSON payload on connection {ConnectionId}.", Context.ConnectionId);
            throw new HubException("Malformed RAIL telemetry JSON.");
        }

        if (dto is null)
        {
            logger.LogWarning("Rejected null RAIL payload on connection {ConnectionId}.", Context.ConnectionId);
            throw new HubException("RAIL telemetry payload must not be null.");
        }

        ValidationResult validation = await validator.ValidateAsync(dto, Context.ConnectionAborted);
        if (!validation.IsValid)
        {
            string errors = string.Join("; ", validation.Errors.Select(e => e.ErrorMessage));
            logger.LogWarning(
                "Rejected invalid RAIL record: RouterId={RouterId}, MsgId={MsgId}, Errors={Errors}",
                dto.RouterId,
                dto.MsgId,
                errors);
            throw new HubException($"Invalid RAIL telemetry record: {errors}");
        }

        RailRecordPayloadDto payload = dto.Payload!;
        RailRecordDto rail = payload.RailRecord!;
        if (!TelemetryTimestampParser.TryParseUtc(payload.Ts, out DateTime sensorTsUtc))
        {
            logger.LogWarning("Rejected RAIL record with unparseable timestamp: {Ts}", payload.Ts);
            throw new HubException("Invalid RAIL timestamp.");
        }

        RailTelemetryRecord entity = new(
            routerId: dto.RouterId,
            unitId: dto.UnitId,
            msgId: dto.MsgId,
            canId: payload.CanId,
            sensorTsUtc: sensorTsUtc,
            receivedAtUtc: clock.UtcNow,
            recordType: payload.RecordType,
            sessionId: rail.SessionId,
            sequence: rail.Sequence,
            firstSampleIndex: rail.FirstSampleIndex,
            rmsX: rail.RmsX,
            rmsY: rail.RmsY,
            rmsZ: rail.RmsZ,
            maxMicroRmsX: rail.MaxMicroRmsX,
            maxMicroRmsY: rail.MaxMicroRmsY,
            maxMicroRmsZ: rail.MaxMicroRmsZ,
            peakRawX: rail.PeakRawX,
            peakRawY: rail.PeakRawY,
            peakRawZ: rail.PeakRawZ,
            peakOffsetX: rail.PeakOffsetX,
            peakOffsetY: rail.PeakOffsetY,
            peakOffsetZ: rail.PeakOffsetZ,
            sampleCount: rail.SampleCount,
            flags: rail.Flags);

        if (!queue.TryEnqueueRail(entity))
        {
            logger.LogWarning("RAIL ingestion buffer full ({Depth}); signaling transient retry.", queue.RailQueueDepth);
            throw new InvalidOperationException("RAIL ingestion buffer is temporarily full.");
        }
    }
}
