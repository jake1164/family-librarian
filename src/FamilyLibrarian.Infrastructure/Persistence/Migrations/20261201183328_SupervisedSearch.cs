using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace FamilyLibrarian.Infrastructure.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class SupervisedSearch : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<bool>(
                name: "fallback_search_enabled",
                schema: "providers",
                table: "external_providers",
                type: "boolean",
                nullable: false,
                defaultValue: false);

            migrationBuilder.AddColumn<int>(
                name: "inconclusive_source_grace_minutes",
                schema: "providers",
                table: "external_providers",
                type: "integer",
                nullable: false,
                defaultValue: 60);

            migrationBuilder.CreateTable(
                name: "supervised_searches",
                schema: "acquisition",
                columns: table => new
                {
                    id = table.Column<Guid>(type: "uuid", nullable: false),
                    request_id = table.Column<Guid>(type: "uuid", nullable: false),
                    request_format_id = table.Column<Guid>(type: "uuid", nullable: false),
                    external_provider_id = table.Column<Guid>(type: "uuid", nullable: false),
                    provider_id = table.Column<string>(type: "character varying(128)", maxLength: 128, nullable: false),
                    cycle_started_at_utc = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    completed_at_utc = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                    failed_attempts = table.Column<int>(type: "integer", nullable: false),
                    next_attempt_at_utc = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                    last_error = table.Column<string>(type: "character varying(512)", maxLength: 512, nullable: true),
                    candidates_json = table.Column<string>(type: "jsonb", nullable: false),
                    candidate_count = table.Column<int>(type: "integer", nullable: false),
                    updated_at_utc = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    xmin = table.Column<uint>(type: "xid", rowVersion: true, nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_supervised_searches", x => x.id);
                    table.ForeignKey(
                        name: "FK_supervised_searches_book_requests_request_id",
                        column: x => x.request_id,
                        principalSchema: "requests",
                        principalTable: "book_requests",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Cascade);
                    table.ForeignKey(
                        name: "FK_supervised_searches_external_providers_external_provider_id",
                        column: x => x.external_provider_id,
                        principalSchema: "providers",
                        principalTable: "external_providers",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Cascade);
                    table.ForeignKey(
                        name: "FK_supervised_searches_request_formats_request_format_id",
                        column: x => x.request_format_id,
                        principalSchema: "requests",
                        principalTable: "request_formats",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateIndex(
                name: "IX_supervised_searches_external_provider_id",
                schema: "acquisition",
                table: "supervised_searches",
                column: "external_provider_id");

            migrationBuilder.CreateIndex(
                name: "IX_supervised_searches_request_format_id_external_provider_id_~",
                schema: "acquisition",
                table: "supervised_searches",
                columns: new[] { "request_format_id", "external_provider_id", "cycle_started_at_utc" },
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_supervised_searches_request_id",
                schema: "acquisition",
                table: "supervised_searches",
                column: "request_id");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "supervised_searches",
                schema: "acquisition");

            migrationBuilder.DropColumn(
                name: "fallback_search_enabled",
                schema: "providers",
                table: "external_providers");

            migrationBuilder.DropColumn(
                name: "inconclusive_source_grace_minutes",
                schema: "providers",
                table: "external_providers");
        }
    }
}
