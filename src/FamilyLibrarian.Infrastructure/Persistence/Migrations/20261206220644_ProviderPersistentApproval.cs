using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace FamilyLibrarian.Infrastructure.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class ProviderPersistentApproval : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<DateTimeOffset>(
                name: "observed_cost_at_utc",
                schema: "acquisition",
                table: "provider_job_events",
                type: "timestamp with time zone",
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "approval_hold",
                schema: "acquisition",
                table: "provider_acquisition_jobs",
                type: "character varying(16)",
                maxLength: 16,
                nullable: false,
                defaultValue: "None");

            migrationBuilder.AddColumn<bool>(
                name: "persistent_approval_opt_in",
                schema: "acquisition",
                table: "provider_acquisition_jobs",
                type: "boolean",
                nullable: false,
                defaultValue: false);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropColumn(
                name: "observed_cost_at_utc",
                schema: "acquisition",
                table: "provider_job_events");

            migrationBuilder.DropColumn(
                name: "approval_hold",
                schema: "acquisition",
                table: "provider_acquisition_jobs");

            migrationBuilder.DropColumn(
                name: "persistent_approval_opt_in",
                schema: "acquisition",
                table: "provider_acquisition_jobs");
        }
    }
}
