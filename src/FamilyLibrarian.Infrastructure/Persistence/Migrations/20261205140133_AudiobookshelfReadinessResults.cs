using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace FamilyLibrarian.Infrastructure.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class AudiobookshelfReadinessResults : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<string>(
                name: "last_connection_result",
                schema: "publishing",
                table: "audiobookshelf_settings",
                type: "character varying(16)",
                maxLength: 16,
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "last_library_access_result",
                schema: "publishing",
                table: "audiobookshelf_settings",
                type: "character varying(16)",
                maxLength: 16,
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "last_upload_permission_result",
                schema: "publishing",
                table: "audiobookshelf_settings",
                type: "character varying(16)",
                maxLength: 16,
                nullable: true);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropColumn(
                name: "last_connection_result",
                schema: "publishing",
                table: "audiobookshelf_settings");

            migrationBuilder.DropColumn(
                name: "last_library_access_result",
                schema: "publishing",
                table: "audiobookshelf_settings");

            migrationBuilder.DropColumn(
                name: "last_upload_permission_result",
                schema: "publishing",
                table: "audiobookshelf_settings");
        }
    }
}
