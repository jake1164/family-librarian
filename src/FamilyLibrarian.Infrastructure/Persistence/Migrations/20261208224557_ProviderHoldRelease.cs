using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace FamilyLibrarian.Infrastructure.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class ProviderHoldRelease : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropColumn(
                name: "history_doubt_note",
                schema: "providers",
                table: "external_providers");

            migrationBuilder.DropColumn(
                name: "history_doubted_at_utc",
                schema: "providers",
                table: "external_providers");

            migrationBuilder.AddColumn<bool>(
                name: "is_note",
                schema: "requests",
                table: "request_status_history",
                type: "boolean",
                nullable: false,
                defaultValue: false);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropColumn(
                name: "is_note",
                schema: "requests",
                table: "request_status_history");

            migrationBuilder.AddColumn<string>(
                name: "history_doubt_note",
                schema: "providers",
                table: "external_providers",
                type: "character varying(200)",
                maxLength: 200,
                nullable: true);

            migrationBuilder.AddColumn<DateTimeOffset>(
                name: "history_doubted_at_utc",
                schema: "providers",
                table: "external_providers",
                type: "timestamp with time zone",
                nullable: true);
        }
    }
}
