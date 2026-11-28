using DsRail.Application.Abstractions;
using DsRail.Application.Contracts.Monitoring;

namespace DsRail.Infrastructure.Processing;

internal sealed class NoOpMonitoringNotifier : IMonitoringNotifier
{
    public Task NotifyTrainUpdatedAsync(TrainStateDto train, CancellationToken cancellationToken) =>
        Task.CompletedTask;

    public Task NotifyDefectsUpdatedAsync(IReadOnlyList<DefectSummaryDto> defects, CancellationToken cancellationToken) =>
        Task.CompletedTask;

    public Task NotifyDiagnosticsUpdatedAsync(SystemDiagnosticsDto diagnostics, CancellationToken cancellationToken) =>
        Task.CompletedTask;
}
