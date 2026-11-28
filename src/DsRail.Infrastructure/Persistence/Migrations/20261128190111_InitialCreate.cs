using System;
using Microsoft.EntityFrameworkCore.Migrations;
using Npgsql.EntityFrameworkCore.PostgreSQL.Metadata;

#nullable disable

namespace DsRail.Infrastructure.Persistence.Migrations;

/// <inheritdoc />
public partial class _20261128190111_InitialCreate : Migration
{
    /// <inheritdoc />
    protected override void Up(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.CreateTable(
            name: "gps_telemetry_records",
            columns: table => new
            {
                id = table.Column<long>(type: "bigint", nullable: false)
                    .Annotation("Npgsql:ValueGenerationStrategy", NpgsqlValueGenerationStrategy.IdentityByDefaultColumn),
                router_id = table.Column<string>(type: "character varying(64)", maxLength: 64, nullable: false),
                msg_id = table.Column<long>(type: "bigint", nullable: false),
                recorded_at_utc = table.Column<DateTime>(type: "timestamp with time zone", nullable: false),
                received_at_utc = table.Column<DateTime>(type: "timestamp with time zone", nullable: false),
                lat = table.Column<double>(type: "double precision", nullable: false),
                lon = table.Column<double>(type: "double precision", nullable: false),
                route = table.Column<string>(type: "character varying(128)", maxLength: 128, nullable: false),
                projected_chainage_m = table.Column<double>(type: "double precision", nullable: true),
                is_outlier = table.Column<bool>(type: "boolean", nullable: false, defaultValue: false)
            },
            constraints: table =>
            {
                table.PrimaryKey("PK_gps_telemetry_records", x => x.id);
            });

        migrationBuilder.CreateTable(
            name: "rail_defects",
            columns: table => new
            {
                id = table.Column<Guid>(type: "uuid", nullable: false),
                chainage_m = table.Column<double>(type: "double precision", nullable: false),
                lat = table.Column<double>(type: "double precision", nullable: false),
                lon = table.Column<double>(type: "double precision", nullable: false),
                confidence = table.Column<double>(type: "double precision", nullable: false),
                pass_count = table.Column<int>(type: "integer", nullable: false),
                first_seen_utc = table.Column<DateTime>(type: "timestamp with time zone", nullable: false),
                last_seen_utc = table.Column<DateTime>(type: "timestamp with time zone", nullable: false),
                is_confirmed = table.Column<bool>(type: "boolean", nullable: false),
                updated_at_utc = table.Column<DateTime>(type: "timestamp with time zone", nullable: false)
            },
            constraints: table =>
            {
                table.PrimaryKey("PK_rail_defects", x => x.id);
            });

        migrationBuilder.CreateTable(
            name: "rail_telemetry_records",
            columns: table => new
            {
                id = table.Column<long>(type: "bigint", nullable: false)
                    .Annotation("Npgsql:ValueGenerationStrategy", NpgsqlValueGenerationStrategy.IdentityByDefaultColumn),
                router_id = table.Column<string>(type: "character varying(64)", maxLength: 64, nullable: false),
                unit_id = table.Column<string>(type: "character varying(64)", maxLength: 64, nullable: false),
                msg_id = table.Column<long>(type: "bigint", nullable: false),
                can_id = table.Column<int>(type: "integer", nullable: false),
                sensor_ts_utc = table.Column<DateTime>(type: "timestamp with time zone", nullable: false),
                received_at_utc = table.Column<DateTime>(type: "timestamp with time zone", nullable: false),
                record_type = table.Column<string>(type: "character varying(32)", maxLength: 32, nullable: false),
                session_id = table.Column<long>(type: "bigint", nullable: false),
                sequence = table.Column<long>(type: "bigint", nullable: false),
                first_sample_index = table.Column<long>(type: "bigint", nullable: false),
                rms_x = table.Column<double>(type: "double precision", nullable: false),
                rms_y = table.Column<double>(type: "double precision", nullable: false),
                rms_z = table.Column<double>(type: "double precision", nullable: false),
                max_micro_rms_x = table.Column<double>(type: "double precision", nullable: false),
                max_micro_rms_y = table.Column<double>(type: "double precision", nullable: false),
                max_micro_rms_z = table.Column<double>(type: "double precision", nullable: false),
                peak_raw_x = table.Column<int>(type: "integer", nullable: false),
                peak_raw_y = table.Column<int>(type: "integer", nullable: false),
                peak_raw_z = table.Column<int>(type: "integer", nullable: false),
                peak_offset_x = table.Column<int>(type: "integer", nullable: false),
                peak_offset_y = table.Column<int>(type: "integer", nullable: false),
                peak_offset_z = table.Column<int>(type: "integer", nullable: false),
                sample_count = table.Column<int>(type: "integer", nullable: false),
                flags = table.Column<int>(type: "integer", nullable: false),
                is_impact_candidate = table.Column<bool>(type: "boolean", nullable: false, defaultValue: false),
                is_processed = table.Column<bool>(type: "boolean", nullable: false, defaultValue: false)
            },
            constraints: table =>
            {
                table.PrimaryKey("PK_rail_telemetry_records", x => x.id);
            });

        migrationBuilder.CreateTable(
            name: "train_state_snapshots",
            columns: table => new
            {
                id = table.Column<string>(type: "character varying(32)", maxLength: 32, nullable: false),
                timestamp_utc = table.Column<DateTime>(type: "timestamp with time zone", nullable: false),
                chainage_m = table.Column<double>(type: "double precision", nullable: false),
                lat = table.Column<double>(type: "double precision", nullable: false),
                lon = table.Column<double>(type: "double precision", nullable: false),
                speed_kmh = table.Column<double>(type: "double precision", nullable: false),
                direction = table.Column<string>(type: "character varying(16)", maxLength: 16, nullable: false),
                source = table.Column<string>(type: "character varying(16)", maxLength: 16, nullable: false),
                uncertainty_m = table.Column<double>(type: "double precision", nullable: false),
                clock_offset_seconds = table.Column<double>(type: "double precision", nullable: false),
                clock_drift_ppm = table.Column<double>(type: "double precision", nullable: false),
                clock_confidence = table.Column<double>(type: "double precision", nullable: false),
                updated_at_utc = table.Column<DateTime>(type: "timestamp with time zone", nullable: false)
            },
            constraints: table =>
            {
                table.PrimaryKey("PK_train_state_snapshots", x => x.id);
            });

        migrationBuilder.CreateTable(
            name: "users",
            columns: table => new
            {
                id = table.Column<Guid>(type: "uuid", nullable: false),
                email = table.Column<string>(type: "character varying(256)", maxLength: 256, nullable: false),
                display_name = table.Column<string>(type: "character varying(128)", maxLength: 128, nullable: false),
                password_hash = table.Column<string>(type: "text", nullable: false),
                created_at_utc = table.Column<DateTime>(type: "timestamp with time zone", nullable: false)
            },
            constraints: table =>
            {
                table.PrimaryKey("PK_users", x => x.id);
            });

        migrationBuilder.CreateTable(
            name: "defect_measurements",
            columns: table => new
            {
                id = table.Column<Guid>(type: "uuid", nullable: false),
                defect_id = table.Column<Guid>(type: "uuid", nullable: false),
                rail_record_id = table.Column<long>(type: "bigint", nullable: false),
                impact_time_utc = table.Column<DateTime>(type: "timestamp with time zone", nullable: false),
                estimated_chainage_m = table.Column<double>(type: "double precision", nullable: false),
                position_uncertainty_m = table.Column<double>(type: "double precision", nullable: false),
                position_source = table.Column<string>(type: "character varying(16)", maxLength: 16, nullable: false),
                direction = table.Column<string>(type: "character varying(16)", maxLength: 16, nullable: false),
                speed_kmh = table.Column<double>(type: "double precision", nullable: false),
                session_id = table.Column<long>(type: "bigint", nullable: false),
                pass_key = table.Column<string>(type: "character varying(64)", maxLength: 64, nullable: false),
                peak_raw_z = table.Column<int>(type: "integer", nullable: false),
                max_micro_rms_z = table.Column<double>(type: "double precision", nullable: false),
                rms_z = table.Column<double>(type: "double precision", nullable: false),
                impact_score = table.Column<double>(type: "double precision", nullable: false),
                is_saturated = table.Column<bool>(type: "boolean", nullable: false)
            },
            constraints: table =>
            {
                table.PrimaryKey("PK_defect_measurements", x => x.id);
                table.ForeignKey(
                    name: "FK_defect_measurements_rail_defects_defect_id",
                    column: x => x.defect_id,
                    principalTable: "rail_defects",
                    principalColumn: "id",
                    onDelete: ReferentialAction.Cascade);
                table.ForeignKey(
                    name: "FK_defect_measurements_rail_telemetry_records_rail_record_id",
                    column: x => x.rail_record_id,
                    principalTable: "rail_telemetry_records",
                    principalColumn: "id",
                    onDelete: ReferentialAction.Cascade);
            });

        migrationBuilder.CreateTable(
            name: "refresh_tokens",
            columns: table => new
            {
                id = table.Column<Guid>(type: "uuid", nullable: false),
                user_id = table.Column<Guid>(type: "uuid", nullable: false),
                token_hash = table.Column<string>(type: "character varying(128)", maxLength: 128, nullable: false),
                created_at_utc = table.Column<DateTime>(type: "timestamp with time zone", nullable: false),
                expires_at_utc = table.Column<DateTime>(type: "timestamp with time zone", nullable: false),
                revoked_at_utc = table.Column<DateTime>(type: "timestamp with time zone", nullable: true),
                replaced_by_token_hash = table.Column<string>(type: "character varying(128)", maxLength: 128, nullable: true)
            },
            constraints: table =>
            {
                table.PrimaryKey("PK_refresh_tokens", x => x.id);
                table.ForeignKey(
                    name: "FK_refresh_tokens_users_user_id",
                    column: x => x.user_id,
                    principalTable: "users",
                    principalColumn: "id",
                    onDelete: ReferentialAction.Cascade);
            });

        migrationBuilder.CreateIndex(
            name: "ix_defect_measurements_chainage_m",
            table: "defect_measurements",
            column: "estimated_chainage_m");

        migrationBuilder.CreateIndex(
            name: "ix_defect_measurements_defect_time",
            table: "defect_measurements",
            columns: new[] { "defect_id", "impact_time_utc" });

        migrationBuilder.CreateIndex(
            name: "ux_defect_measurements_rail_record_id",
            table: "defect_measurements",
            column: "rail_record_id",
            unique: true);

        migrationBuilder.CreateIndex(
            name: "ix_gps_telemetry_recorded_at_utc",
            table: "gps_telemetry_records",
            column: "recorded_at_utc");

        migrationBuilder.CreateIndex(
            name: "ux_gps_telemetry_router_msg",
            table: "gps_telemetry_records",
            columns: new[] { "router_id", "msg_id" },
            unique: true);

        migrationBuilder.CreateIndex(
            name: "ix_rail_defects_chainage_m",
            table: "rail_defects",
            column: "chainage_m");

        migrationBuilder.CreateIndex(
            name: "ix_rail_defects_confirmed_confidence",
            table: "rail_defects",
            columns: new[] { "is_confirmed", "confidence" });

        migrationBuilder.CreateIndex(
            name: "ix_rail_telemetry_impact_candidates",
            table: "rail_telemetry_records",
            columns: new[] { "is_impact_candidate", "is_processed" },
            filter: "is_impact_candidate = true");

        migrationBuilder.CreateIndex(
            name: "ix_rail_telemetry_sensor_ts_utc",
            table: "rail_telemetry_records",
            column: "sensor_ts_utc");

        migrationBuilder.CreateIndex(
            name: "ix_rail_telemetry_session_sequence",
            table: "rail_telemetry_records",
            columns: new[] { "session_id", "sequence" });

        migrationBuilder.CreateIndex(
            name: "ux_rail_telemetry_router_msg",
            table: "rail_telemetry_records",
            columns: new[] { "router_id", "msg_id" },
            unique: true);

        migrationBuilder.CreateIndex(
            name: "ix_refresh_tokens_user_revoked",
            table: "refresh_tokens",
            columns: new[] { "user_id", "revoked_at_utc" });

        migrationBuilder.CreateIndex(
            name: "ux_refresh_tokens_token_hash",
            table: "refresh_tokens",
            column: "token_hash",
            unique: true);

        migrationBuilder.CreateIndex(
            name: "ux_users_email",
            table: "users",
            column: "email",
            unique: true);
    }

    /// <inheritdoc />
    protected override void Down(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.DropTable(
            name: "defect_measurements");

        migrationBuilder.DropTable(
            name: "gps_telemetry_records");

        migrationBuilder.DropTable(
            name: "refresh_tokens");

        migrationBuilder.DropTable(
            name: "train_state_snapshots");

        migrationBuilder.DropTable(
            name: "rail_defects");

        migrationBuilder.DropTable(
            name: "rail_telemetry_records");

        migrationBuilder.DropTable(
            name: "users");
    }
}
