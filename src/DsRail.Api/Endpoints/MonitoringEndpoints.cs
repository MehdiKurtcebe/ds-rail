using DsRail.Application.Contracts.Monitoring;
using DsRail.Application.Features.Monitoring;
using MediatR;

namespace DsRail.Api.Endpoints;

public static class MonitoringEndpoints
{
    public static IEndpointRouteBuilder MapMonitoringEndpoints(
        this IEndpointRouteBuilder app,
        bool protectReadEndpoints)
    {
        RouteGroupBuilder group = app.MapGroup("/api")
            .WithTags("Monitoring");

        if (protectReadEndpoints)
        {
            group.RequireAuthorization();
        }

        group.MapGet("/train", async (ISender sender, CancellationToken ct) =>
            {
                TrainStateDto result = await sender.Send(new GetTrainStateQuery(), ct);
                return Results.Ok(result);
            })
            .WithName("GetTrainState")
            .WithSummary("Returns the live train position, speed, direction, source (gps/estimate), and uncertainty.")
            .Produces<TrainStateDto>(StatusCodes.Status200OK)
            .ProducesProblem(StatusCodes.Status404NotFound);

        group.MapGet("/defects", async (double? minConfidence, ISender sender, CancellationToken ct) =>
            {
                IReadOnlyList<DefectSummaryDto> result = await sender.Send(new GetDefectsQuery(minConfidence), ct);
                return Results.Ok(result);
            })
            .WithName("GetDefects")
            .WithSummary("Returns all confirmed rail defects ordered by chainage.")
            .Produces<IReadOnlyList<DefectSummaryDto>>(StatusCodes.Status200OK)
            .ProducesValidationProblem();

        group.MapGet("/defects/{id:guid}", async (Guid id, ISender sender, CancellationToken ct) =>
            {
                DefectDetailDto result = await sender.Send(new GetDefectDetailQuery(id), ct);
                return Results.Ok(result);
            })
            .WithName("GetDefectDetail")
            .WithSummary("Returns full details and contributing vibration measurements for a single rail defect.")
            .Produces<DefectDetailDto>(StatusCodes.Status200OK)
            .ProducesProblem(StatusCodes.Status404NotFound);

        group.MapGet("/line", async (ISender sender, CancellationToken ct) =>
            {
                RailLineDto result = await sender.Send(new GetRailLineQuery(), ct);
                return Results.Ok(result);
            })
            .WithName("GetRailLine")
            .WithSummary("Returns Marmaray B1 track geometry, stations, and tunnel sections.")
            .Produces<RailLineDto>(StatusCodes.Status200OK);

        group.MapGet("/diagnostics", async (ISender sender, CancellationToken ct) =>
            {
                SystemDiagnosticsDto result = await sender.Send(new GetSystemDiagnosticsQuery(), ct);
                return Results.Ok(result);
            })
            .WithName("GetSystemDiagnostics")
            .WithSummary("Returns live clock offset/drift calibration metrics and telemetry ingestion counters.")
            .Produces<SystemDiagnosticsDto>(StatusCodes.Status200OK);

        return app;
    }
}
