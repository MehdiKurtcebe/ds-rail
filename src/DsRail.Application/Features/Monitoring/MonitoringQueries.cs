using DsRail.Application.Abstractions;
using DsRail.Application.Common.Exceptions;
using DsRail.Application.Common.Mapping;
using DsRail.Application.Contracts.Monitoring;
using FluentValidation;
using MediatR;

namespace DsRail.Application.Features.Monitoring;

public sealed record GetTrainStateQuery : IRequest<TrainStateDto>;

public sealed class GetTrainStateQueryHandler(
    ILiveMonitoringState liveState,
    IMonitoringReadStore readStore)
    : IRequestHandler<GetTrainStateQuery, TrainStateDto>
{
    public async Task<TrainStateDto> Handle(GetTrainStateQuery request, CancellationToken cancellationToken)
    {
        if (liveState.CurrentTrainState is { } live)
        {
            return live.ToDto();
        }

        TrainStateDto? persisted = await readStore.GetLatestTrainStateAsync(cancellationToken);
        return persisted ?? throw new NotFoundException("No train telemetry has been received yet.");
    }
}

public sealed record GetDefectsQuery(double? MinConfidence = null) : IRequest<IReadOnlyList<DefectSummaryDto>>;

public sealed class GetDefectsQueryValidator : AbstractValidator<GetDefectsQuery>
{
    public GetDefectsQueryValidator()
    {
        RuleFor(x => x.MinConfidence)
            .InclusiveBetween(0.0, 1.0)
            .When(x => x.MinConfidence.HasValue);
    }
}

public sealed class GetDefectsQueryHandler(IMonitoringReadStore readStore)
    : IRequestHandler<GetDefectsQuery, IReadOnlyList<DefectSummaryDto>>
{
    public Task<IReadOnlyList<DefectSummaryDto>> Handle(GetDefectsQuery request, CancellationToken cancellationToken) =>
        readStore.GetConfirmedDefectsAsync(request.MinConfidence, cancellationToken);
}

public sealed record GetDefectDetailQuery(Guid Id) : IRequest<DefectDetailDto>;

public sealed class GetDefectDetailQueryValidator : AbstractValidator<GetDefectDetailQuery>
{
    public GetDefectDetailQueryValidator()
    {
        RuleFor(x => x.Id).NotEmpty();
    }
}

public sealed class GetDefectDetailQueryHandler(IMonitoringReadStore readStore)
    : IRequestHandler<GetDefectDetailQuery, DefectDetailDto>
{
    public async Task<DefectDetailDto> Handle(GetDefectDetailQuery request, CancellationToken cancellationToken)
    {
        DefectDetailDto? detail = await readStore.GetDefectDetailAsync(request.Id, cancellationToken);
        return detail ?? throw new NotFoundException($"Defect '{request.Id}' was not found.");
    }
}

public sealed record GetRailLineQuery : IRequest<RailLineDto>;

public sealed class GetRailLineQueryHandler(IRailLineProvider railLineProvider)
    : IRequestHandler<GetRailLineQuery, RailLineDto>
{
    public Task<RailLineDto> Handle(GetRailLineQuery request, CancellationToken cancellationToken) =>
        Task.FromResult(railLineProvider.Line.ToDto());
}

public sealed record GetSystemDiagnosticsQuery : IRequest<SystemDiagnosticsDto>;

public sealed class GetSystemDiagnosticsQueryHandler(ILiveMonitoringState liveState)
    : IRequestHandler<GetSystemDiagnosticsQuery, SystemDiagnosticsDto>
{
    public Task<SystemDiagnosticsDto> Handle(GetSystemDiagnosticsQuery request, CancellationToken cancellationToken) =>
        Task.FromResult(liveState.GetDiagnostics());
}
