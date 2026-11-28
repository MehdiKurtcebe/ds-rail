using DsRail.Application.Abstractions;
using DsRail.Application.Contracts.Monitoring;
using Microsoft.AspNetCore.SignalR;

namespace DsRail.Api.Hubs;

/// <summary>
/// Real-time server-push hub (`/hubs/monitoring`) streaming live train position, detected defects,
/// and clock-sync diagnostics to connected web UI clients without REST polling.
/// </summary>
public sealed class MonitoringHub(ILogger<MonitoringHub> logger) : Hub
{
    public override Task OnConnectedAsync()
    {
        logger.LogDebug("Monitoring UI client connected: {ConnectionId}", Context.ConnectionId);
        return base.OnConnectedAsync();
    }

    public override Task OnDisconnectedAsync(Exception? exception)
    {
        logger.LogDebug("Monitoring UI client disconnected: {ConnectionId}", Context.ConnectionId);
        return base.OnDisconnectedAsync(exception);
    }
}

public sealed class SignalRMonitoringNotifier(IHubContext<MonitoringHub> hubContext) : IMonitoringNotifier
{
    public Task NotifyTrainUpdatedAsync(TrainStateDto train, CancellationToken cancellationToken) =>
        hubContext.Clients.All.SendAsync("TrainUpdated", train, cancellationToken);

    public Task NotifyDefectsUpdatedAsync(IReadOnlyList<DefectSummaryDto> defects, CancellationToken cancellationToken) =>
        hubContext.Clients.All.SendAsync("DefectsUpdated", defects, cancellationToken);

    public Task NotifyDiagnosticsUpdatedAsync(SystemDiagnosticsDto diagnostics, CancellationToken cancellationToken) =>
        hubContext.Clients.All.SendAsync("DiagnosticsUpdated", diagnostics, cancellationToken);
}
