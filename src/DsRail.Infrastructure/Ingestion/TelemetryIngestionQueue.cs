using System.Threading.Channels;
using DsRail.Application.Abstractions;
using DsRail.Domain.Entities;

namespace DsRail.Infrastructure.Ingestion;

/// <summary>
/// Singleton bounded Channel-based ingestion buffer decoupling SignalR telemetry hubs
/// from PostgreSQL batch persistence so hub invocations acknowledge immediately even under 60x bursts.
/// </summary>
public sealed class TelemetryIngestionQueue : IIngestionQueue
{
    public const int DefaultCapacity = 50_000;

    private readonly Channel<GpsTelemetryRecord> _gpsChannel;
    private readonly Channel<RailTelemetryRecord> _railChannel;
    private int _gpsDepth;
    private int _railDepth;

    public TelemetryIngestionQueue()
    {
        BoundedChannelOptions options = new(DefaultCapacity)
        {
            SingleReader = true,
            SingleWriter = false,
            FullMode = BoundedChannelFullMode.Wait
        };

        _gpsChannel = Channel.CreateBounded<GpsTelemetryRecord>(options);
        _railChannel = Channel.CreateBounded<RailTelemetryRecord>(options);
    }

    public int GpsQueueDepth => Math.Max(0, Volatile.Read(ref _gpsDepth));
    public int RailQueueDepth => Math.Max(0, Volatile.Read(ref _railDepth));

    internal ChannelReader<GpsTelemetryRecord> GpsReader => _gpsChannel.Reader;
    internal ChannelReader<RailTelemetryRecord> RailReader => _railChannel.Reader;

    public bool TryEnqueueGps(GpsTelemetryRecord record)
    {
        ArgumentNullException.ThrowIfNull(record);
        if (_gpsChannel.Writer.TryWrite(record))
        {
            Interlocked.Increment(ref _gpsDepth);
            return true;
        }

        return false;
    }

    public bool TryEnqueueRail(RailTelemetryRecord record)
    {
        ArgumentNullException.ThrowIfNull(record);
        if (_railChannel.Writer.TryWrite(record))
        {
            Interlocked.Increment(ref _railDepth);
            return true;
        }

        return false;
    }

    internal void DecrementGpsDepth(int count) => Interlocked.Add(ref _gpsDepth, -count);
    internal void DecrementRailDepth(int count) => Interlocked.Add(ref _railDepth, -count);
}
