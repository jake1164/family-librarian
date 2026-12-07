using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace FamilyLibrarian.Infrastructure.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class ProviderBrowserLinkGate : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.CreateTable(
                name: "browser_link_settings",
                schema: "providers",
                columns: table => new
                {
                    registration_id = table.Column<Guid>(type: "uuid", nullable: false),
                    restricted = table.Column<bool>(type: "boolean", nullable: false),
                    inspection_base = table.Column<string>(type: "character varying(512)", maxLength: 512, nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_browser_link_settings", x => x.registration_id);
                    table.ForeignKey(
                        name: "FK_browser_link_settings_external_providers_registration_id",
                        column: x => x.registration_id,
                        principalSchema: "providers",
                        principalTable: "external_providers",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateTable(
                name: "browser_network_settings",
                schema: "providers",
                columns: table => new
                {
                    id = table.Column<int>(type: "integer", nullable: false),
                    networks = table.Column<string>(type: "character varying(2048)", maxLength: 2048, nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_browser_network_settings", x => x.id);
                });

            migrationBuilder.InsertData(
                schema: "providers",
                table: "browser_network_settings",
                columns: new[] { "id", "networks" },
                values: new object[] { 1, "" });
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "browser_link_settings",
                schema: "providers");

            migrationBuilder.DropTable(
                name: "browser_network_settings",
                schema: "providers");
        }
    }
}
