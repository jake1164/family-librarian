using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace FamilyLibrarian.Infrastructure.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class ProviderWithdrawalContinuity : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<bool>(
                name: "acquire_withdrawal_opt_in",
                schema: "acquisition",
                table: "provider_acquisition_jobs",
                type: "boolean",
                nullable: false,
                defaultValue: false);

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

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropColumn(
                name: "acquire_withdrawal_opt_in",
                schema: "acquisition",
                table: "provider_acquisition_jobs");

            migrationBuilder.DropColumn(
                name: "history_doubt_note",
                schema: "providers",
                table: "external_providers");

            migrationBuilder.DropColumn(
                name: "history_doubted_at_utc",
                schema: "providers",
                table: "external_providers");
        }
    }
}
