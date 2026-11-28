using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace FamilyLibrarian.Infrastructure.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class AddAcquisitionControls : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<DateTimeOffset>(
                name: "acquisition_failed_at_utc",
                schema: "requests",
                table: "request_formats",
                type: "timestamp with time zone",
                nullable: true);

            migrationBuilder.AddColumn<DateTimeOffset>(
                name: "awaiting_source_since_utc",
                schema: "requests",
                table: "request_formats",
                type: "timestamp with time zone",
                nullable: true);

            migrationBuilder.AddColumn<bool>(
                name: "found_no_eligible_source",
                schema: "acquisition",
                table: "provider_attempts",
                type: "boolean",
                nullable: false,
                defaultValue: false);

            migrationBuilder.AddColumn<DateTimeOffset>(
                name: "start_deferred_at_utc",
                schema: "acquisition",
                table: "library_upgrades",
                type: "timestamp with time zone",
                nullable: true);

            migrationBuilder.CreateTable(
                name: "charges",
                schema: "acquisition",
                columns: table => new
                {
                    request_format_id = table.Column<Guid>(type: "uuid", nullable: false),
                    request_id = table.Column<Guid>(type: "uuid", nullable: false),
                    user_id = table.Column<Guid>(type: "uuid", nullable: false),
                    charged_at_utc = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_charges", x => x.request_format_id);
                });

            migrationBuilder.CreateTable(
                name: "control_settings",
                schema: "acquisition",
                columns: table => new
                {
                    id = table.Column<Guid>(type: "uuid", nullable: false),
                    accept_new_requests = table.Column<bool>(type: "boolean", nullable: false),
                    process_queue = table.Column<bool>(type: "boolean", nullable: false),
                    limits_customized = table.Column<bool>(type: "boolean", nullable: false),
                    global_quota_unlimited = table.Column<bool>(type: "boolean", nullable: false),
                    global_quota_limit = table.Column<int>(type: "integer", nullable: false),
                    global_quota_period = table.Column<string>(type: "character varying(16)", maxLength: 16, nullable: false),
                    global_outstanding_unlimited = table.Column<bool>(type: "boolean", nullable: false),
                    global_outstanding_limit = table.Column<int>(type: "integer", nullable: false),
                    max_concurrent_workflows = table.Column<int>(type: "integer", nullable: false),
                    user_quota_unlimited = table.Column<bool>(type: "boolean", nullable: false),
                    user_quota_limit = table.Column<int>(type: "integer", nullable: false),
                    user_quota_period = table.Column<string>(type: "character varying(16)", maxLength: 16, nullable: false),
                    user_outstanding_unlimited = table.Column<bool>(type: "boolean", nullable: false),
                    user_outstanding_limit = table.Column<int>(type: "integer", nullable: false),
                    time_zone_id = table.Column<string>(type: "character varying(64)", maxLength: 64, nullable: false),
                    updated_by_user_id = table.Column<Guid>(type: "uuid", nullable: true),
                    created_at_utc = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    updated_at_utc = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    xmin = table.Column<uint>(type: "xid", rowVersion: true, nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_control_settings", x => x.id);
                });

            migrationBuilder.CreateTable(
                name: "user_allowances",
                schema: "acquisition",
                columns: table => new
                {
                    user_id = table.Column<Guid>(type: "uuid", nullable: false),
                    quota_mode = table.Column<string>(type: "character varying(16)", maxLength: 16, nullable: false),
                    quota_limit = table.Column<int>(type: "integer", nullable: false),
                    quota_period = table.Column<string>(type: "character varying(16)", maxLength: 16, nullable: false),
                    outstanding_mode = table.Column<string>(type: "character varying(16)", maxLength: 16, nullable: false),
                    outstanding_limit = table.Column<int>(type: "integer", nullable: false),
                    updated_by_user_id = table.Column<Guid>(type: "uuid", nullable: true),
                    updated_at_utc = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_user_allowances", x => x.user_id);
                    table.ForeignKey(
                        name: "FK_user_allowances_users_user_id",
                        column: x => x.user_id,
                        principalSchema: "identity",
                        principalTable: "users",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateIndex(
                name: "IX_charges_charged_at_utc",
                schema: "acquisition",
                table: "charges",
                column: "charged_at_utc");

            migrationBuilder.CreateIndex(
                name: "IX_charges_user_id_charged_at_utc",
                schema: "acquisition",
                table: "charges",
                columns: new[] { "user_id", "charged_at_utc" });
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "charges",
                schema: "acquisition");

            migrationBuilder.DropTable(
                name: "control_settings",
                schema: "acquisition");

            migrationBuilder.DropTable(
                name: "user_allowances",
                schema: "acquisition");

            migrationBuilder.DropColumn(
                name: "acquisition_failed_at_utc",
                schema: "requests",
                table: "request_formats");

            migrationBuilder.DropColumn(
                name: "awaiting_source_since_utc",
                schema: "requests",
                table: "request_formats");

            migrationBuilder.DropColumn(
                name: "found_no_eligible_source",
                schema: "acquisition",
                table: "provider_attempts");

            migrationBuilder.DropColumn(
                name: "start_deferred_at_utc",
                schema: "acquisition",
                table: "library_upgrades");
        }
    }
}
