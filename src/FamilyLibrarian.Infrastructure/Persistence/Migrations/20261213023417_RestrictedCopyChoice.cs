using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace FamilyLibrarian.Infrastructure.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class RestrictedCopyChoice : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<DateTimeOffset>(
                name: "released_at_utc",
                schema: "acquisition",
                table: "supervised_searches",
                type: "timestamp with time zone",
                nullable: true);

            migrationBuilder.AddColumn<bool>(
                name: "ask_when_restricted_copy_exists",
                schema: "policy",
                table: "acquisition_policy_settings",
                type: "boolean",
                nullable: false,
                defaultValue: true);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropColumn(
                name: "released_at_utc",
                schema: "acquisition",
                table: "supervised_searches");

            migrationBuilder.DropColumn(
                name: "ask_when_restricted_copy_exists",
                schema: "policy",
                table: "acquisition_policy_settings");
        }
    }
}
