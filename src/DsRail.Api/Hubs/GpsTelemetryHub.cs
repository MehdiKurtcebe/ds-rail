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
/// SignalR ingestion hub matching simulator endpoint `/gps-telemetry` (`ingest` method).
/// Validates payloads and enqueues non-blockingly into the bounded Channel queue (never accesses DbContext directly).
/// </summary>
public sealed class GpsTelemetryHub(
    IIngestionQueue queue,
    IValidator<GpsIngestMessageDto> validator,
    ISystemClock clock,
    ILogger<GpsTelemetryHub> logger) : Hub
{
    private static readonly JsonSerializerOptions JsonOptions = new(JsonSerializerDefaults.Web);

    public override Task OnConnectedAsync()
    {
        string routerId = Context.GetHttpContext()?.Request.Query["routerId"].ToString() ?? "unknown";
        logger.LogInformation("GPS device connected: RouterId={RouterId}, ConnectionId={ConnectionId}", routerId, Context.ConnectionId);
        return base.OnConnectedAsync();
    }

    public override Task OnDisconnectedAsync(Exception? exception)
    {
        string routerId = Context.GetHttpContext()?.Request.Query["routerId"].ToString() ?? "unknown";
        if (exception is not null)
        {
            logger.LogWarning(exception, "GPS device disconnected with error: RouterId={RouterId}, ConnectionId={ConnectionId}", routerId, Context.ConnectionId);
        }
        else
        {
            logger.LogInformation("GPS device disconnected: RouterId={RouterId}, ConnectionId={ConnectionId}", routerId, Context.ConnectionId);
        }

        return base.OnDisconnectedAsync(exception);
    }

    public async Task Ingest(JsonElement rawMessage)
    {
        GpsIngestMessageDto? dto;
        try
        {
            dto = rawMessage.Deserialize<GpsIngestMessageDto>(JsonOptions);
        }
        catch (JsonException ex)
        {
            logger.LogWarning(ex, "Rejected malformed GPS JSON payload on connection {ConnectionId}.", Context.ConnectionId);
            throw new HubException("Malformed GPS telemetry JSON.");
        }

        if (dto is null)
        {
            logger.LogWarning("Rejected null GPS payload on connection {ConnectionId}.", Context.ConnectionId);
            throw new HubException("GPS telemetry payload must not be null.");
        }

        ValidationResult validation = await validator.ValidateAsync(dto, Context.ConnectionAborted);
        if (!validation.IsValid)
        {
            string errors = string.Join("; ", validation.Errors.Select(e => e.ErrorMessage));
            logger.LogWarning(
                "Rejected invalid GPS record: RouterId={RouterId}, MsgId={MsgId}, Errors={Errors}",
                dto.RouterId,
                dto.MsgId,
                errors);
            throw new HubException($"Invalid GPS telemetry record: {errors}");
        }

        if (!TelemetryTimestampParser.TryParseUtc(dto.Payload!.Ts, out DateTime recordedAtUtc))
        {
            logger.LogWarning("Rejected GPS record with unparseable timestamp: {Ts}", dto.Payload.Ts);
            throw new HubException("Invalid GPS timestamp.");
        }

        GpsTelemetryRecord entity = new(
            routerId: dto.RouterId,
            msgId: dto.MsgId,
            recordedAtUtc: recordedAtUtc,
            receivedAtUtc: clock.UtcNow,
            lat: dto.Payload.Lat,
            lon: dto.Payload.Lon,
            route: dto.Payload.Route);

        if (!queue.TryEnqueueGps(entity))
        {
            logger.LogWarning("GPS ingestion buffer full ({Depth}); signaling transient retry.", queue.GpsQueueDepth);
            throw new InvalidOperationException("GPS ingestion buffer is temporarily full.");
        }
    }
}
