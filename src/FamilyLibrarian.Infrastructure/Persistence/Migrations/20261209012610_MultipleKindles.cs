using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace FamilyLibrarian.Infrastructure.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class MultipleKindles : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropForeignKey(
                name: "FK_request_participants_delivery_targets_delivery_target_id",
                schema: "requests",
                table: "request_participants");

            migrationBuilder.DropIndex(
                name: "IX_request_participants_delivery_target_id",
                schema: "requests",
                table: "request_participants");

            migrationBuilder.DropIndex(
                name: "ux_delivery_request_user",
                schema: "delivery",
                table: "delivery_attempts");

            migrationBuilder.DropColumn(
                name: "is_default",
                schema: "delivery",
                table: "delivery_targets");

            migrationBuilder.AddColumn<DateTimeOffset>(
                name: "deleted_at_utc",
                schema: "delivery",
                table: "delivery_targets",
                type: "timestamp with time zone",
                nullable: true);

            migrationBuilder.CreateTable(
                name: "request_participant_delivery_targets",
                schema: "requests",
                columns: table => new
                {
                    request_id = table.Column<Guid>(type: "uuid", nullable: false),
                    user_id = table.Column<Guid>(type: "uuid", nullable: false),
                    delivery_target_id = table.Column<Guid>(type: "uuid", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_request_participant_delivery_targets", x => new { x.request_id, x.user_id, x.delivery_target_id });
                    table.ForeignKey(
                        name: "FK_request_participant_delivery_targets_delivery_targets_deliv~",
                        column: x => x.delivery_target_id,
                        principalSchema: "delivery",
                        principalTable: "delivery_targets",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "FK_request_participant_delivery_targets_request_participants_r~",
                        columns: x => new { x.request_id, x.user_id },
                        principalSchema: "requests",
                        principalTable: "request_participants",
                        principalColumns: new[] { "request_id", "user_id" },
                        onDelete: ReferentialAction.Cascade);
                });

            // Every request keeps the Kindle it had already chosen: copy it before the old column goes.
            migrationBuilder.Sql("""
                INSERT INTO requests.request_participant_delivery_targets (request_id, user_id, delivery_target_id)
                SELECT request_id, user_id, delivery_target_id
                FROM requests.request_participants
                WHERE delivery_target_id IS NOT NULL;
                """);

            migrationBuilder.DropColumn(
                name: "delivery_target_id",
                schema: "requests",
                table: "request_participants");

            migrationBuilder.CreateIndex(
                name: "ux_delivery_request_user_target",
                schema: "delivery",
                table: "delivery_attempts",
                columns: new[] { "request_id", "user_id", "delivery_target_id" },
                unique: true,
                filter: "request_id IS NOT NULL AND attempt_number = 1");

            migrationBuilder.CreateIndex(
                name: "IX_request_participant_delivery_targets_delivery_target_id",
                schema: "requests",
                table: "request_participant_delivery_targets",
                column: "delivery_target_id");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropIndex(
                name: "ux_delivery_request_user_target",
                schema: "delivery",
                table: "delivery_attempts");

            migrationBuilder.DropColumn(
                name: "deleted_at_utc",
                schema: "delivery",
                table: "delivery_targets");

            migrationBuilder.AddColumn<Guid>(
                name: "delivery_target_id",
                schema: "requests",
                table: "request_participants",
                type: "uuid",
                nullable: true);

            // The old schema holds one Kindle per request; the others are lost. If two of them were already sent to,
            // the old unique index below cannot be built and the whole rollback is refused.
            migrationBuilder.Sql("""
                UPDATE requests.request_participants AS participant
                SET delivery_target_id = link.delivery_target_id
                FROM (
                    SELECT DISTINCT ON (request_id, user_id) request_id, user_id, delivery_target_id
                    FROM requests.request_participant_delivery_targets
                    ORDER BY request_id, user_id, delivery_target_id
                ) AS link
                WHERE participant.request_id = link.request_id AND participant.user_id = link.user_id;
                """);

            migrationBuilder.DropTable(
                name: "request_participant_delivery_targets",
                schema: "requests");

            migrationBuilder.AddColumn<bool>(
                name: "is_default",
                schema: "delivery",
                table: "delivery_targets",
                type: "boolean",
                nullable: false,
                defaultValue: false);

            migrationBuilder.CreateIndex(
                name: "IX_request_participants_delivery_target_id",
                schema: "requests",
                table: "request_participants",
                column: "delivery_target_id");

            migrationBuilder.CreateIndex(
                name: "ux_delivery_request_user",
                schema: "delivery",
                table: "delivery_attempts",
                columns: new[] { "request_id", "user_id" },
                unique: true,
                filter: "request_id IS NOT NULL AND attempt_number = 1");

            migrationBuilder.AddForeignKey(
                name: "FK_request_participants_delivery_targets_delivery_target_id",
                schema: "requests",
                table: "request_participants",
                column: "delivery_target_id",
                principalSchema: "delivery",
                principalTable: "delivery_targets",
                principalColumn: "id",
                onDelete: ReferentialAction.Restrict);
        }
    }
}
