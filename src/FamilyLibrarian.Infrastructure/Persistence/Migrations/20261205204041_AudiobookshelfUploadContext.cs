using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace FamilyLibrarian.Infrastructure.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class AudiobookshelfUploadContext : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<string>(
                name: "upload_author",
                schema: "publishing",
                table: "deliveries",
                type: "character varying(1024)",
                maxLength: 1024,
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "upload_destination",
                schema: "publishing",
                table: "deliveries",
                type: "character varying(512)",
                maxLength: 512,
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "upload_folder_id",
                schema: "publishing",
                table: "deliveries",
                type: "character varying(128)",
                maxLength: 128,
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "upload_library_id",
                schema: "publishing",
                table: "deliveries",
                type: "character varying(128)",
                maxLength: 128,
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "upload_title",
                schema: "publishing",
                table: "deliveries",
                type: "character varying(1024)",
                maxLength: 1024,
                nullable: true);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropColumn(
                name: "upload_author",
                schema: "publishing",
                table: "deliveries");

            migrationBuilder.DropColumn(
                name: "upload_destination",
                schema: "publishing",
                table: "deliveries");

            migrationBuilder.DropColumn(
                name: "upload_folder_id",
                schema: "publishing",
                table: "deliveries");

            migrationBuilder.DropColumn(
                name: "upload_library_id",
                schema: "publishing",
                table: "deliveries");

            migrationBuilder.DropColumn(
                name: "upload_title",
                schema: "publishing",
                table: "deliveries");
        }
    }
}
