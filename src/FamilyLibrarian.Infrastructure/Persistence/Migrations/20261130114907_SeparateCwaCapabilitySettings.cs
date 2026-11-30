using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace FamilyLibrarian.Infrastructure.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class SeparateCwaCapabilitySettings : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<string>(
                name: "ereader_last_test_message",
                schema: "publishing",
                table: "cwa_settings",
                type: "character varying(512)",
                maxLength: 512,
                nullable: true);

            migrationBuilder.AddColumn<bool>(
                name: "ereader_last_test_succeeded",
                schema: "publishing",
                table: "cwa_settings",
                type: "boolean",
                nullable: true);

            migrationBuilder.AddColumn<DateTimeOffset>(
                name: "ereader_last_tested_at_utc",
                schema: "publishing",
                table: "cwa_settings",
                type: "timestamp with time zone",
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "ingest_last_test_message",
                schema: "publishing",
                table: "cwa_settings",
                type: "character varying(512)",
                maxLength: 512,
                nullable: true);

            migrationBuilder.AddColumn<bool>(
                name: "ingest_last_test_succeeded",
                schema: "publishing",
                table: "cwa_settings",
                type: "boolean",
                nullable: true);

            migrationBuilder.AddColumn<DateTimeOffset>(
                name: "ingest_last_tested_at_utc",
                schema: "publishing",
                table: "cwa_settings",
                type: "timestamp with time zone",
                nullable: true);

            migrationBuilder.AddColumn<bool>(
                name: "is_ereader_delivery_enabled",
                schema: "publishing",
                table: "cwa_settings",
                type: "boolean",
                nullable: false,
                defaultValue: false);

            migrationBuilder.AddColumn<string>(
                name: "opds_last_test_message",
                schema: "publishing",
                table: "cwa_settings",
                type: "character varying(512)",
                maxLength: 512,
                nullable: true);

            migrationBuilder.AddColumn<bool>(
                name: "opds_last_test_succeeded",
                schema: "publishing",
                table: "cwa_settings",
                type: "boolean",
                nullable: true);

            migrationBuilder.AddColumn<DateTimeOffset>(
                name: "opds_last_tested_at_utc",
                schema: "publishing",
                table: "cwa_settings",
                type: "timestamp with time zone",
                nullable: true);

            // Preserve the previous credential-based availability, including installations
            // that send existing books with ingest disabled. New settings still default off.
            migrationBuilder.Sql("""
                UPDATE publishing.cwa_settings
                SET is_ereader_delivery_enabled = TRUE
                WHERE NULLIF(BTRIM(opds_base_url), '') IS NOT NULL
                  AND NULLIF(BTRIM(ereader_service_account_username), '') IS NOT NULL
                  AND NULLIF(protected_ereader_service_account_password, '') IS NOT NULL;
                """);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropColumn(
                name: "ereader_last_test_message",
                schema: "publishing",
                table: "cwa_settings");

            migrationBuilder.DropColumn(
                name: "ereader_last_test_succeeded",
                schema: "publishing",
                table: "cwa_settings");

            migrationBuilder.DropColumn(
                name: "ereader_last_tested_at_utc",
                schema: "publishing",
                table: "cwa_settings");

            migrationBuilder.DropColumn(
                name: "ingest_last_test_message",
                schema: "publishing",
                table: "cwa_settings");

            migrationBuilder.DropColumn(
                name: "ingest_last_test_succeeded",
                schema: "publishing",
                table: "cwa_settings");

            migrationBuilder.DropColumn(
                name: "ingest_last_tested_at_utc",
                schema: "publishing",
                table: "cwa_settings");

            migrationBuilder.DropColumn(
                name: "is_ereader_delivery_enabled",
                schema: "publishing",
                table: "cwa_settings");

            migrationBuilder.DropColumn(
                name: "opds_last_test_message",
                schema: "publishing",
                table: "cwa_settings");

            migrationBuilder.DropColumn(
                name: "opds_last_test_succeeded",
                schema: "publishing",
                table: "cwa_settings");

            migrationBuilder.DropColumn(
                name: "opds_last_tested_at_utc",
                schema: "publishing",
                table: "cwa_settings");
        }
    }
}
