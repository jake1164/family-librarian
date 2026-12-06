using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace FamilyLibrarian.Infrastructure.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class CwaIngestReadinessResults : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<string>(
                name: "ingest_connection_result",
                schema: "publishing",
                table: "cwa_settings",
                type: "character varying(16)",
                maxLength: 16,
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "ingest_folder_access_result",
                schema: "publishing",
                table: "cwa_settings",
                type: "character varying(16)",
                maxLength: 16,
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "ingest_write_message",
                schema: "publishing",
                table: "cwa_settings",
                type: "character varying(512)",
                maxLength: 512,
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "ingest_write_result",
                schema: "publishing",
                table: "cwa_settings",
                type: "character varying(16)",
                maxLength: 16,
                nullable: true);

            migrationBuilder.AddColumn<DateTimeOffset>(
                name: "ingest_write_tested_at_utc",
                schema: "publishing",
                table: "cwa_settings",
                type: "timestamp with time zone",
                nullable: true);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropColumn(
                name: "ingest_connection_result",
                schema: "publishing",
                table: "cwa_settings");

            migrationBuilder.DropColumn(
                name: "ingest_folder_access_result",
                schema: "publishing",
                table: "cwa_settings");

            migrationBuilder.DropColumn(
                name: "ingest_write_message",
                schema: "publishing",
                table: "cwa_settings");

            migrationBuilder.DropColumn(
                name: "ingest_write_result",
                schema: "publishing",
                table: "cwa_settings");

            migrationBuilder.DropColumn(
                name: "ingest_write_tested_at_utc",
                schema: "publishing",
                table: "cwa_settings");
        }
    }
}
