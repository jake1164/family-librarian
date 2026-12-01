using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace FamilyLibrarian.Infrastructure.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class ProviderJobWaitingTime : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<TimeSpan>(
                name: "accumulated_waiting",
                schema: "acquisition",
                table: "provider_acquisition_jobs",
                type: "interval",
                nullable: false,
                defaultValue: new TimeSpan(0, 0, 0, 0, 0));

            migrationBuilder.AddColumn<DateTimeOffset>(
                name: "first_ran_at_utc",
                schema: "acquisition",
                table: "provider_acquisition_jobs",
                type: "timestamp with time zone",
                nullable: true);

            // A job running at upgrade time has run, so it keeps the running limit if it is queued again.
            migrationBuilder.Sql(
                "UPDATE acquisition.provider_acquisition_jobs SET first_ran_at_utc = created_at_utc " +
                "WHERE lifecycle_state = 'Running';");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropColumn(
                name: "accumulated_waiting",
                schema: "acquisition",
                table: "provider_acquisition_jobs");

            migrationBuilder.DropColumn(
                name: "first_ran_at_utc",
                schema: "acquisition",
                table: "provider_acquisition_jobs");
        }
    }
}
