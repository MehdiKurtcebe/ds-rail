using System.Data;
using System.Threading.Channels;
using DsRail.Domain.Entities;
using DsRail.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Npgsql;
using NpgsqlTypes;

namespace DsRail.Infrastructure.Ingestion;

/// <summary>
/// Background worker draining bounded GPS and Rail telemetry channels in batches (up to 200 records
/// or 250 ms latency cap) and writing them to PostgreSQL in a single transactional NpgsqlBatch
/// using ON CONFLICT (router_id, msg_id) DO NOTHING RETURNING id for strict idempotency.
/// Creates and disposes a dedicated DI scope / DbContext per batch (never retains a Singleton DbContext).
/// </summary>
public sealed class TelemetryBatchWriterService(
    TelemetryIngestionQueue queue,
    IServiceScopeFactory scopeFactory,
    ITelemetryBatchSink batchSink,
    ILogger<TelemetryBatchWriterService> logger) : BackgroundService
{
    private const int MaxBatchSize = 200;
    private static readonly TimeSpan FlushInterval = TimeSpan.FromMilliseconds(250);

    private const string InsertGpsSql = """
        INSERT INTO gps_telemetry_records
            (router_id, msg_id, recorded_at_utc, received_at_utc, lat, lon, route, projected_chainage_m, is_outlier)
        VALUES
            ($1, $2, $3, $4, $5, $6, $7, $8, $9)
        ON CONFLICT (router_id, msg_id) DO NOTHING
        RETURNING id;
        """;

    private const string InsertRailSql = """
        INSERT INTO rail_telemetry_records
            (router_id, unit_id, msg_id, can_id, sensor_ts_utc, received_at_utc, record_type,
             session_id, sequence, first_sample_index,
             rms_x, rms_y, rms_z, max_micro_rms_x, max_micro_rms_y, max_micro_rms_z,
             peak_raw_x, peak_raw_y, peak_raw_z, peak_offset_x, peak_offset_y, peak_offset_z,
             sample_count, flags, is_impact_candidate, is_processed)
        VALUES
            ($1, $2, $3, $4, $5, $6, $7,
             $8, $9, $10,
             $11, $12, $13, $14, $15, $16,
             $17, $18, $19, $20, $21, $22,
             $23, $24, $25, $26)
        ON CONFLICT (router_id, msg_id) DO NOTHING
        RETURNING id;
        """;

    protected override Task ExecuteAsync(CancellationToken stoppingToken)
    {
        Task gpsLoop = RunChannelLoopAsync(
            queue.GpsReader,
            queue.DecrementGpsDepth,
            FlushGpsBatchAsync,
            "GPS",
            stoppingToken);

        Task railLoop = RunChannelLoopAsync(
            queue.RailReader,
            queue.DecrementRailDepth,
            FlushRailBatchAsync,
            "RAIL",
            stoppingToken);

        return Task.WhenAll(gpsLoop, railLoop);
    }

    private async Task RunChannelLoopAsync<T>(
        ChannelReader<T> reader,
        Action<int> decrementDepth,
        Func<List<T>, CancellationToken, Task> flushAsync,
        string streamName,
        CancellationToken stoppingToken)
    {
        List<T> buffer = new(MaxBatchSize);

        while (!stoppingToken.IsCancellationRequested)
        {
            try
            {
                if (!await reader.WaitToReadAsync(stoppingToken))
                {
                    break;
                }

                // Drain first item, then coalesce additional items up to MaxBatchSize or FlushInterval
                DateTime deadline = DateTime.UtcNow + FlushInterval;
                while (buffer.Count < MaxBatchSize)
                {
                    while (buffer.Count < MaxBatchSize && reader.TryRead(out T? item))
                    {
                        buffer.Add(item);
                    }

                    if (buffer.Count >= MaxBatchSize)
                    {
                        break;
                    }

                    TimeSpan remaining = deadline - DateTime.UtcNow;
                    if (remaining <= TimeSpan.Zero)
                    {
                        break;
                    }

                    using CancellationTokenSource waitCts = CancellationTokenSource.CreateLinkedTokenSource(stoppingToken);
                    waitCts.CancelAfter(remaining);
                    try
                    {
                        if (!await reader.WaitToReadAsync(waitCts.Token))
                        {
                            break;
                        }
                    }
                    catch (OperationCanceledException) when (!stoppingToken.IsCancellationRequested)
                    {
                        break;
                    }
                }

                if (buffer.Count == 0)
                {
                    continue;
                }

                decrementDepth(buffer.Count);
                await flushAsync(buffer, stoppingToken);
                buffer.Clear();
            }
            catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
            {
                break;
            }
            catch (Exception ex)
            {
                logger.LogError(ex, "Error flushing {Stream} telemetry batch ({Count} records); will continue processing.", streamName, buffer.Count);
                buffer.Clear();
                await Task.Delay(TimeSpan.FromSeconds(1), stoppingToken).ConfigureAwait(false);
            }
        }

        // Best-effort final drain on graceful shutdown
        if (buffer.Count > 0)
        {
            try
            {
                using CancellationTokenSource shutdownCts = new(TimeSpan.FromSeconds(5));
                await flushAsync(buffer, shutdownCts.Token);
            }
            catch (Exception ex)
            {
                logger.LogWarning(ex, "Failed to flush remaining {Count} {Stream} records during shutdown.", buffer.Count, streamName);
            }
        }
    }

    private async Task FlushGpsBatchAsync(List<GpsTelemetryRecord> rawBatch, CancellationToken cancellationToken)
    {
        List<GpsTelemetryRecord> deduplicated = DeduplicateByKey(rawBatch, r => (r.RouterId, r.MsgId));
        if (deduplicated.Count == 0)
        {
            return;
        }

        List<PersistedGpsRecord> inserted = new(deduplicated.Count);

        await using (AsyncServiceScope scope = scopeFactory.CreateAsyncScope())
        {
            AppDbContext db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
            NpgsqlConnection conn = (NpgsqlConnection)db.Database.GetDbConnection();
            if (conn.State != ConnectionState.Open)
            {
                await conn.OpenAsync(cancellationToken);
            }

            await using NpgsqlTransaction tx = await conn.BeginTransactionAsync(cancellationToken);
            await using NpgsqlBatch batch = new(conn, tx);

            foreach (GpsTelemetryRecord record in deduplicated)
            {
                NpgsqlBatchCommand cmd = new(InsertGpsSql);
                cmd.Parameters.Add(new NpgsqlParameter { Value = record.RouterId, NpgsqlDbType = NpgsqlDbType.Varchar });
                cmd.Parameters.Add(new NpgsqlParameter { Value = record.MsgId, NpgsqlDbType = NpgsqlDbType.Bigint });
                cmd.Parameters.Add(new NpgsqlParameter { Value = record.RecordedAtUtc, NpgsqlDbType = NpgsqlDbType.TimestampTz });
                cmd.Parameters.Add(new NpgsqlParameter { Value = record.ReceivedAtUtc, NpgsqlDbType = NpgsqlDbType.TimestampTz });
                cmd.Parameters.Add(new NpgsqlParameter { Value = record.Lat, NpgsqlDbType = NpgsqlDbType.Double });
                cmd.Parameters.Add(new NpgsqlParameter { Value = record.Lon, NpgsqlDbType = NpgsqlDbType.Double });
                cmd.Parameters.Add(new NpgsqlParameter { Value = record.Route, NpgsqlDbType = NpgsqlDbType.Varchar });
                cmd.Parameters.Add(new NpgsqlParameter { Value = (object?)record.ProjectedChainageM ?? DBNull.Value, NpgsqlDbType = NpgsqlDbType.Double });
                cmd.Parameters.Add(new NpgsqlParameter { Value = record.IsOutlier, NpgsqlDbType = NpgsqlDbType.Boolean });
                batch.BatchCommands.Add(cmd);
            }

            await using (NpgsqlDataReader reader = await batch.ExecuteReaderAsync(cancellationToken))
            {
                for (int i = 0; i < deduplicated.Count; i++)
                {
                    if (await reader.ReadAsync(cancellationToken))
                    {
                        long id = reader.GetInt64(0);
                        inserted.Add(new PersistedGpsRecord(id, deduplicated[i]));
                    }

                    if (i < deduplicated.Count - 1)
                    {
                        await reader.NextResultAsync(cancellationToken);
                    }
                }
            }

            await tx.CommitAsync(cancellationToken);
        }

        if (inserted.Count > 0)
        {
            logger.LogDebug("Persisted {Inserted}/{Total} GPS telemetry records.", inserted.Count, rawBatch.Count);
            await batchSink.OnGpsBatchPersistedAsync(inserted, cancellationToken);
        }
    }

    private async Task FlushRailBatchAsync(List<RailTelemetryRecord> rawBatch, CancellationToken cancellationToken)
    {
        List<RailTelemetryRecord> deduplicated = DeduplicateByKey(rawBatch, r => (r.RouterId, r.MsgId));
        if (deduplicated.Count == 0)
        {
            return;
        }

        List<PersistedRailRecord> inserted = new(deduplicated.Count);

        await using (AsyncServiceScope scope = scopeFactory.CreateAsyncScope())
        {
            AppDbContext db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
            NpgsqlConnection conn = (NpgsqlConnection)db.Database.GetDbConnection();
            if (conn.State != ConnectionState.Open)
            {
                await conn.OpenAsync(cancellationToken);
            }

            await using NpgsqlTransaction tx = await conn.BeginTransactionAsync(cancellationToken);
            await using NpgsqlBatch batch = new(conn, tx);

            foreach (RailTelemetryRecord r in deduplicated)
            {
                NpgsqlBatchCommand cmd = new(InsertRailSql);
                cmd.Parameters.Add(new NpgsqlParameter { Value = r.RouterId, NpgsqlDbType = NpgsqlDbType.Varchar });
                cmd.Parameters.Add(new NpgsqlParameter { Value = r.UnitId, NpgsqlDbType = NpgsqlDbType.Varchar });
                cmd.Parameters.Add(new NpgsqlParameter { Value = r.MsgId, NpgsqlDbType = NpgsqlDbType.Bigint });
                cmd.Parameters.Add(new NpgsqlParameter { Value = r.CanId, NpgsqlDbType = NpgsqlDbType.Integer });
                cmd.Parameters.Add(new NpgsqlParameter { Value = r.SensorTsUtc, NpgsqlDbType = NpgsqlDbType.TimestampTz });
                cmd.Parameters.Add(new NpgsqlParameter { Value = r.ReceivedAtUtc, NpgsqlDbType = NpgsqlDbType.TimestampTz });
                cmd.Parameters.Add(new NpgsqlParameter { Value = r.RecordType, NpgsqlDbType = NpgsqlDbType.Varchar });
                cmd.Parameters.Add(new NpgsqlParameter { Value = r.SessionId, NpgsqlDbType = NpgsqlDbType.Bigint });
                cmd.Parameters.Add(new NpgsqlParameter { Value = r.Sequence, NpgsqlDbType = NpgsqlDbType.Bigint });
                cmd.Parameters.Add(new NpgsqlParameter { Value = r.FirstSampleIndex, NpgsqlDbType = NpgsqlDbType.Bigint });
                cmd.Parameters.Add(new NpgsqlParameter { Value = r.RmsX, NpgsqlDbType = NpgsqlDbType.Double });
                cmd.Parameters.Add(new NpgsqlParameter { Value = r.RmsY, NpgsqlDbType = NpgsqlDbType.Double });
                cmd.Parameters.Add(new NpgsqlParameter { Value = r.RmsZ, NpgsqlDbType = NpgsqlDbType.Double });
                cmd.Parameters.Add(new NpgsqlParameter { Value = r.MaxMicroRmsX, NpgsqlDbType = NpgsqlDbType.Double });
                cmd.Parameters.Add(new NpgsqlParameter { Value = r.MaxMicroRmsY, NpgsqlDbType = NpgsqlDbType.Double });
                cmd.Parameters.Add(new NpgsqlParameter { Value = r.MaxMicroRmsZ, NpgsqlDbType = NpgsqlDbType.Double });
                cmd.Parameters.Add(new NpgsqlParameter { Value = r.PeakRawX, NpgsqlDbType = NpgsqlDbType.Integer });
                cmd.Parameters.Add(new NpgsqlParameter { Value = r.PeakRawY, NpgsqlDbType = NpgsqlDbType.Integer });
                cmd.Parameters.Add(new NpgsqlParameter { Value = r.PeakRawZ, NpgsqlDbType = NpgsqlDbType.Integer });
                cmd.Parameters.Add(new NpgsqlParameter { Value = r.PeakOffsetX, NpgsqlDbType = NpgsqlDbType.Integer });
                cmd.Parameters.Add(new NpgsqlParameter { Value = r.PeakOffsetY, NpgsqlDbType = NpgsqlDbType.Integer });
                cmd.Parameters.Add(new NpgsqlParameter { Value = r.PeakOffsetZ, NpgsqlDbType = NpgsqlDbType.Integer });
                cmd.Parameters.Add(new NpgsqlParameter { Value = r.SampleCount, NpgsqlDbType = NpgsqlDbType.Integer });
                cmd.Parameters.Add(new NpgsqlParameter { Value = r.Flags, NpgsqlDbType = NpgsqlDbType.Integer });
                cmd.Parameters.Add(new NpgsqlParameter { Value = r.IsImpactCandidate, NpgsqlDbType = NpgsqlDbType.Boolean });
                cmd.Parameters.Add(new NpgsqlParameter { Value = r.IsProcessed, NpgsqlDbType = NpgsqlDbType.Boolean });
                batch.BatchCommands.Add(cmd);
            }

            await using (NpgsqlDataReader reader = await batch.ExecuteReaderAsync(cancellationToken))
            {
                for (int i = 0; i < deduplicated.Count; i++)
                {
                    if (await reader.ReadAsync(cancellationToken))
                    {
                        long id = reader.GetInt64(0);
                        inserted.Add(new PersistedRailRecord(id, deduplicated[i]));
                    }

                    if (i < deduplicated.Count - 1)
                    {
                        await reader.NextResultAsync(cancellationToken);
                    }
                }
            }

            await tx.CommitAsync(cancellationToken);
        }

        if (inserted.Count > 0)
        {
            logger.LogDebug("Persisted {Inserted}/{Total} RAIL telemetry records.", inserted.Count, rawBatch.Count);
            await batchSink.OnRailBatchPersistedAsync(inserted, cancellationToken);
        }
    }

    private static List<T> DeduplicateByKey<T, TKey>(List<T> items, Func<T, TKey> keySelector)
        where TKey : notnull
    {
        HashSet<TKey> seen = new(items.Count);
        List<T> unique = new(items.Count);
        foreach (T item in items)
        {
            if (seen.Add(keySelector(item)))
            {
                unique.Add(item);
            }
        }

        return unique;
    }
}
