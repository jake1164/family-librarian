using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace FamilyLibrarian.Infrastructure.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class RestrictedCopyHoldMarker : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<DateTimeOffset>(
                name: "searched_source_enabled_at_utc",
                schema: "acquisition",
                table: "supervised_searches",
                type: "timestamp with time zone",
                nullable: true);

            migrationBuilder.AddColumn<bool>(
                name: "held_for_restricted_copy",
                schema: "acquisition",
                table: "provider_attempts",
                type: "boolean",
                nullable: false,
                defaultValue: false);

            migrationBuilder.AddColumn<DateTimeOffset>(
                name: "fallback_search_enabled_at_utc",
                schema: "providers",
                table: "external_providers",
                type: "timestamp with time zone",
                nullable: true);

            // Holds recorded before the marker existed are recognizable by the sentence the hold wrote, so the
            // requests they are holding resume as soon as the hold ends instead of waiting out their schedule.
            migrationBuilder.Sql(
                """
                UPDATE acquisition.provider_attempts
                SET held_for_restricted_copy = TRUE
                WHERE outcome = 'CandidatesFound'
                  AND summary LIKE 'A usable copy from a restricted source is waiting for an administrator%';
                """);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropColumn(
                name: "searched_source_enabled_at_utc",
                schema: "acquisition",
                table: "supervised_searches");

            migrationBuilder.DropColumn(
                name: "held_for_restricted_copy",
                schema: "acquisition",
                table: "provider_attempts");

            migrationBuilder.DropColumn(
                name: "fallback_search_enabled_at_utc",
                schema: "providers",
                table: "external_providers");
        }
    }
}
