using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace FamilyLibrarian.Infrastructure.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class ProviderJobEvents : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.CreateTable(
                name: "provider_job_events",
                schema: "acquisition",
                columns: table => new
                {
                    id = table.Column<Guid>(type: "uuid", nullable: false),
                    provider_acquisition_job_id = table.Column<Guid>(type: "uuid", nullable: false),
                    request_id = table.Column<Guid>(type: "uuid", nullable: false),
                    request_format_id = table.Column<Guid>(type: "uuid", nullable: false),
                    provider_id = table.Column<string>(type: "character varying(128)", maxLength: 128, nullable: false),
                    provider_event_id = table.Column<string>(type: "character varying(128)", maxLength: 128, nullable: false),
                    occurred_at_utc = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    type = table.Column<string>(type: "character varying(64)", maxLength: 64, nullable: false),
                    origin = table.Column<string>(type: "character varying(64)", maxLength: 64, nullable: true),
                    action_id = table.Column<string>(type: "character varying(64)", maxLength: 64, nullable: true),
                    allows_cost = table.Column<bool>(type: "boolean", nullable: true),
                    acknowledged = table.Column<bool>(type: "boolean", nullable: true),
                    shown_cost_state = table.Column<string>(type: "character varying(64)", maxLength: 64, nullable: true),
                    shown_cost_summary = table.Column<string>(type: "character varying(500)", maxLength: 500, nullable: true),
                    observed_cost_state = table.Column<string>(type: "character varying(64)", maxLength: 64, nullable: true),
                    observed_cost_summary = table.Column<string>(type: "character varying(500)", maxLength: 500, nullable: true),
                    warnings_text = table.Column<string>(type: "character varying(2600)", maxLength: 2600, nullable: true),
                    message = table.Column<string>(type: "character varying(500)", maxLength: 500, nullable: true),
                    recorded_at_utc = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_provider_job_events", x => x.id);
                    table.ForeignKey(
                        name: "FK_provider_job_events_book_requests_request_id",
                        column: x => x.request_id,
                        principalSchema: "requests",
                        principalTable: "book_requests",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateIndex(
                name: "IX_provider_job_events_provider_acquisition_job_id_provider_ev~",
                schema: "acquisition",
                table: "provider_job_events",
                columns: new[] { "provider_acquisition_job_id", "provider_event_id" },
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_provider_job_events_request_id",
                schema: "acquisition",
                table: "provider_job_events",
                column: "request_id");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "provider_job_events",
                schema: "acquisition");
        }
    }
}
