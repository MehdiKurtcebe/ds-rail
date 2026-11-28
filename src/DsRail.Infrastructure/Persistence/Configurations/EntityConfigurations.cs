using DsRail.Domain.Entities;
using DsRail.Domain.Enums;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace DsRail.Infrastructure.Persistence.Configurations;

internal sealed class GpsTelemetryRecordConfiguration : IEntityTypeConfiguration<GpsTelemetryRecord>
{
    public void Configure(EntityTypeBuilder<GpsTelemetryRecord> builder)
    {
        builder.ToTable("gps_telemetry_records");
        builder.HasKey(x => x.Id);

        builder.Property(x => x.Id).HasColumnName("id").UseIdentityByDefaultColumn();
        builder.Property(x => x.RouterId).HasColumnName("router_id").HasMaxLength(64).IsRequired();
        builder.Property(x => x.MsgId).HasColumnName("msg_id").IsRequired();
        builder.Property(x => x.RecordedAtUtc).HasColumnName("recorded_at_utc").HasColumnType("timestamp with time zone").IsRequired();
        builder.Property(x => x.ReceivedAtUtc).HasColumnName("received_at_utc").HasColumnType("timestamp with time zone").IsRequired();
        builder.Property(x => x.Lat).HasColumnName("lat").IsRequired();
        builder.Property(x => x.Lon).HasColumnName("lon").IsRequired();
        builder.Property(x => x.Route).HasColumnName("route").HasMaxLength(128).IsRequired();
        builder.Property(x => x.ProjectedChainageM).HasColumnName("projected_chainage_m");
        builder.Property(x => x.IsOutlier).HasColumnName("is_outlier").HasDefaultValue(false).IsRequired();

        // Guarantees idempotent deduplication against simulator duplicate/retry deliveries
        builder.HasIndex(x => new { x.RouterId, x.MsgId })
            .IsUnique()
            .HasDatabaseName("ux_gps_telemetry_router_msg");

        builder.HasIndex(x => x.RecordedAtUtc)
            .HasDatabaseName("ix_gps_telemetry_recorded_at_utc");
    }
}

internal sealed class RailTelemetryRecordConfiguration : IEntityTypeConfiguration<RailTelemetryRecord>
{
    public void Configure(EntityTypeBuilder<RailTelemetryRecord> builder)
    {
        builder.ToTable("rail_telemetry_records");
        builder.HasKey(x => x.Id);

        builder.Property(x => x.Id).HasColumnName("id").UseIdentityByDefaultColumn();
        builder.Property(x => x.RouterId).HasColumnName("router_id").HasMaxLength(64).IsRequired();
        builder.Property(x => x.UnitId).HasColumnName("unit_id").HasMaxLength(64).IsRequired();
        builder.Property(x => x.MsgId).HasColumnName("msg_id").IsRequired();
        builder.Property(x => x.CanId).HasColumnName("can_id").IsRequired();
        builder.Property(x => x.SensorTsUtc).HasColumnName("sensor_ts_utc").HasColumnType("timestamp with time zone").IsRequired();
        builder.Property(x => x.ReceivedAtUtc).HasColumnName("received_at_utc").HasColumnType("timestamp with time zone").IsRequired();
        builder.Property(x => x.RecordType).HasColumnName("record_type").HasMaxLength(32).IsRequired();
        builder.Property(x => x.SessionId).HasColumnName("session_id").IsRequired();
        builder.Property(x => x.Sequence).HasColumnName("sequence").IsRequired();
        builder.Property(x => x.FirstSampleIndex).HasColumnName("first_sample_index").IsRequired();
        builder.Property(x => x.RmsX).HasColumnName("rms_x").IsRequired();
        builder.Property(x => x.RmsY).HasColumnName("rms_y").IsRequired();
        builder.Property(x => x.RmsZ).HasColumnName("rms_z").IsRequired();
        builder.Property(x => x.MaxMicroRmsX).HasColumnName("max_micro_rms_x").IsRequired();
        builder.Property(x => x.MaxMicroRmsY).HasColumnName("max_micro_rms_y").IsRequired();
        builder.Property(x => x.MaxMicroRmsZ).HasColumnName("max_micro_rms_z").IsRequired();
        builder.Property(x => x.PeakRawX).HasColumnName("peak_raw_x").IsRequired();
        builder.Property(x => x.PeakRawY).HasColumnName("peak_raw_y").IsRequired();
        builder.Property(x => x.PeakRawZ).HasColumnName("peak_raw_z").IsRequired();
        builder.Property(x => x.PeakOffsetX).HasColumnName("peak_offset_x").IsRequired();
        builder.Property(x => x.PeakOffsetY).HasColumnName("peak_offset_y").IsRequired();
        builder.Property(x => x.PeakOffsetZ).HasColumnName("peak_offset_z").IsRequired();
        builder.Property(x => x.SampleCount).HasColumnName("sample_count").IsRequired();
        builder.Property(x => x.Flags).HasColumnName("flags").IsRequired();
        builder.Property(x => x.IsImpactCandidate).HasColumnName("is_impact_candidate").HasDefaultValue(false).IsRequired();
        builder.Property(x => x.IsProcessed).HasColumnName("is_processed").HasDefaultValue(false).IsRequired();

        builder.Ignore(x => x.IsSaturated);
        builder.Ignore(x => x.ImpactTimeSensorUtc);

        builder.HasIndex(x => new { x.RouterId, x.MsgId })
            .IsUnique()
            .HasDatabaseName("ux_rail_telemetry_router_msg");

        builder.HasIndex(x => x.SensorTsUtc)
            .HasDatabaseName("ix_rail_telemetry_sensor_ts_utc");

        builder.HasIndex(x => new { x.SessionId, x.Sequence })
            .HasDatabaseName("ix_rail_telemetry_session_sequence");

        builder.HasIndex(x => new { x.IsImpactCandidate, x.IsProcessed })
            .HasFilter("is_impact_candidate = true")
            .HasDatabaseName("ix_rail_telemetry_impact_candidates");
    }
}

internal sealed class RailDefectConfiguration : IEntityTypeConfiguration<RailDefect>
{
    public void Configure(EntityTypeBuilder<RailDefect> builder)
    {
        builder.ToTable("rail_defects");
        builder.HasKey(x => x.Id);

        builder.Property(x => x.Id).HasColumnName("id");
        builder.Property(x => x.ChainageM).HasColumnName("chainage_m").IsRequired();
        builder.Property(x => x.Lat).HasColumnName("lat").IsRequired();
        builder.Property(x => x.Lon).HasColumnName("lon").IsRequired();
        builder.Property(x => x.Confidence).HasColumnName("confidence").IsRequired();
        builder.Property(x => x.PassCount).HasColumnName("pass_count").IsRequired();
        builder.Property(x => x.FirstSeenUtc).HasColumnName("first_seen_utc").HasColumnType("timestamp with time zone").IsRequired();
        builder.Property(x => x.LastSeenUtc).HasColumnName("last_seen_utc").HasColumnType("timestamp with time zone").IsRequired();
        builder.Property(x => x.IsConfirmed).HasColumnName("is_confirmed").IsRequired();
        builder.Property(x => x.UpdatedAtUtc).HasColumnName("updated_at_utc").HasColumnType("timestamp with time zone").IsRequired();

        builder.Navigation(x => x.Measurements).UsePropertyAccessMode(PropertyAccessMode.Field);

        builder.HasIndex(x => x.ChainageM)
            .HasDatabaseName("ix_rail_defects_chainage_m");

        builder.HasIndex(x => new { x.IsConfirmed, x.Confidence })
            .HasDatabaseName("ix_rail_defects_confirmed_confidence");
    }
}

internal sealed class DefectMeasurementConfiguration : IEntityTypeConfiguration<DefectMeasurement>
{
    public void Configure(EntityTypeBuilder<DefectMeasurement> builder)
    {
        builder.ToTable("defect_measurements");
        builder.HasKey(x => x.Id);

        builder.Property(x => x.Id).HasColumnName("id");
        builder.Property(x => x.DefectId).HasColumnName("defect_id").IsRequired();
        builder.Property(x => x.RailRecordId).HasColumnName("rail_record_id").IsRequired();
        builder.Property(x => x.ImpactTimeUtc).HasColumnName("impact_time_utc").HasColumnType("timestamp with time zone").IsRequired();
        builder.Property(x => x.EstimatedChainageM).HasColumnName("estimated_chainage_m").IsRequired();
        builder.Property(x => x.PositionUncertaintyM).HasColumnName("position_uncertainty_m").IsRequired();
        builder.Property(x => x.PositionSource)
            .HasColumnName("position_source")
            .HasMaxLength(16)
            .HasConversion(
                v => v.ToApiString(),
                s => EnumConversionHelpers.ParsePositionSource(s))
            .IsRequired();
        builder.Property(x => x.Direction)
            .HasColumnName("direction")
            .HasMaxLength(16)
            .HasConversion(
                v => v.ToApiString(),
                s => EnumConversionHelpers.ParseTravelDirection(s))
            .IsRequired();
        builder.Property(x => x.SpeedKmh).HasColumnName("speed_kmh").IsRequired();
        builder.Property(x => x.SessionId).HasColumnName("session_id").IsRequired();
        builder.Property(x => x.PassKey).HasColumnName("pass_key").HasMaxLength(64).IsRequired();
        builder.Property(x => x.PeakRawZ).HasColumnName("peak_raw_z").IsRequired();
        builder.Property(x => x.MaxMicroRmsZ).HasColumnName("max_micro_rms_z").IsRequired();
        builder.Property(x => x.RmsZ).HasColumnName("rms_z").IsRequired();
        builder.Property(x => x.ImpactScore).HasColumnName("impact_score").IsRequired();
        builder.Property(x => x.IsSaturated).HasColumnName("is_saturated").IsRequired();

        builder.HasOne(x => x.Defect)
            .WithMany(d => d.Measurements)
            .HasForeignKey(x => x.DefectId)
            .OnDelete(DeleteBehavior.Cascade);

        builder.HasOne<RailTelemetryRecord>()
            .WithMany()
            .HasForeignKey(x => x.RailRecordId)
            .OnDelete(DeleteBehavior.Cascade);

        builder.HasIndex(x => x.RailRecordId)
            .IsUnique()
            .HasDatabaseName("ux_defect_measurements_rail_record_id");

        builder.HasIndex(x => new { x.DefectId, x.ImpactTimeUtc })
            .HasDatabaseName("ix_defect_measurements_defect_time");

        builder.HasIndex(x => x.EstimatedChainageM)
            .HasDatabaseName("ix_defect_measurements_chainage_m");
    }
}

internal sealed class TrainStateSnapshotConfiguration : IEntityTypeConfiguration<TrainStateSnapshot>
{
    public void Configure(EntityTypeBuilder<TrainStateSnapshot> builder)
    {
        builder.ToTable("train_state_snapshots");
        builder.HasKey(x => x.Id);

        builder.Property(x => x.Id).HasColumnName("id").HasMaxLength(32);
        builder.Property(x => x.TimestampUtc).HasColumnName("timestamp_utc").HasColumnType("timestamp with time zone").IsRequired();
        builder.Property(x => x.ChainageM).HasColumnName("chainage_m").IsRequired();
        builder.Property(x => x.Lat).HasColumnName("lat").IsRequired();
        builder.Property(x => x.Lon).HasColumnName("lon").IsRequired();
        builder.Property(x => x.SpeedKmh).HasColumnName("speed_kmh").IsRequired();
        builder.Property(x => x.Direction)
            .HasColumnName("direction")
            .HasMaxLength(16)
            .HasConversion(
                v => v.ToApiString(),
                s => EnumConversionHelpers.ParseTravelDirection(s))
            .IsRequired();
        builder.Property(x => x.Source)
            .HasColumnName("source")
            .HasMaxLength(16)
            .HasConversion(
                v => v.ToApiString(),
                s => EnumConversionHelpers.ParsePositionSource(s))
            .IsRequired();
        builder.Property(x => x.UncertaintyM).HasColumnName("uncertainty_m").IsRequired();
        builder.Property(x => x.ClockOffsetSeconds).HasColumnName("clock_offset_seconds").IsRequired();
        builder.Property(x => x.ClockDriftPpm).HasColumnName("clock_drift_ppm").IsRequired();
        builder.Property(x => x.ClockConfidence).HasColumnName("clock_confidence").IsRequired();
        builder.Property(x => x.UpdatedAtUtc).HasColumnName("updated_at_utc").HasColumnType("timestamp with time zone").IsRequired();
    }
}

internal sealed class UserConfiguration : IEntityTypeConfiguration<User>
{
    public void Configure(EntityTypeBuilder<User> builder)
    {
        builder.ToTable("users");
        builder.HasKey(x => x.Id);

        builder.Property(x => x.Id).HasColumnName("id");
        builder.Property(x => x.Email).HasColumnName("email").HasMaxLength(256).IsRequired();
        builder.Property(x => x.DisplayName).HasColumnName("display_name").HasMaxLength(128).IsRequired();
        builder.Property(x => x.PasswordHash).HasColumnName("password_hash").IsRequired();
        builder.Property(x => x.CreatedAtUtc).HasColumnName("created_at_utc").HasColumnType("timestamp with time zone").IsRequired();

        builder.Navigation(x => x.RefreshTokens).UsePropertyAccessMode(PropertyAccessMode.Field);

        builder.HasIndex(x => x.Email)
            .IsUnique()
            .HasDatabaseName("ux_users_email");
    }
}

internal sealed class RefreshTokenConfiguration : IEntityTypeConfiguration<RefreshToken>
{
    public void Configure(EntityTypeBuilder<RefreshToken> builder)
    {
        builder.ToTable("refresh_tokens");
        builder.HasKey(x => x.Id);

        builder.Property(x => x.Id).HasColumnName("id");
        builder.Property(x => x.UserId).HasColumnName("user_id").IsRequired();
        builder.Property(x => x.TokenHash).HasColumnName("token_hash").HasMaxLength(128).IsRequired();
        builder.Property(x => x.CreatedAtUtc).HasColumnName("created_at_utc").HasColumnType("timestamp with time zone").IsRequired();
        builder.Property(x => x.ExpiresAtUtc).HasColumnName("expires_at_utc").HasColumnType("timestamp with time zone").IsRequired();
        builder.Property(x => x.RevokedAtUtc).HasColumnName("revoked_at_utc").HasColumnType("timestamp with time zone");
        builder.Property(x => x.ReplacedByTokenHash).HasColumnName("replaced_by_token_hash").HasMaxLength(128);

        builder.HasOne(x => x.User)
            .WithMany(u => u.RefreshTokens)
            .HasForeignKey(x => x.UserId)
            .OnDelete(DeleteBehavior.Cascade);

        builder.HasIndex(x => x.TokenHash)
            .IsUnique()
            .HasDatabaseName("ux_refresh_tokens_token_hash");

        builder.HasIndex(x => new { x.UserId, x.RevokedAtUtc })
            .HasDatabaseName("ix_refresh_tokens_user_revoked");
    }
}

internal static class EnumConversionHelpers
{
    public static PositionSource ParsePositionSource(string value) =>
        PositionSourceExtensions.TryParseFromApiString(value, out PositionSource parsed)
            ? parsed
            : PositionSource.Estimate;

    public static TravelDirection ParseTravelDirection(string value) =>
        TravelDirectionExtensions.TryParseFromApiString(value, out TravelDirection parsed)
            ? parsed
            : TravelDirection.Gebze;
}
