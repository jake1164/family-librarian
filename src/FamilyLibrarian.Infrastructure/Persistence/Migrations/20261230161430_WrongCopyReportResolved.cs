using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace FamilyLibrarian.Infrastructure.Persistence.Migrations;

/// <inheritdoc />
public partial class _20261230161430_WrongCopyReportResolved : Migration
{
    /// <inheritdoc />
    protected override void Up(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.AddColumn<DateTimeOffset>(
            name: "report_resolved_at_utc",
            schema: "requests",
            table: "book_requests",
            type: "timestamp with time zone",
            nullable: true);

        // Reports acted on before this column existed are known only by the reason written when they were closed.
        migrationBuilder.Sql(
            """
            UPDATE requests.book_requests AS request
            SET report_resolved_at_utc = history.occurred_at_utc
            FROM requests.request_status_history AS history
            WHERE history.request_id = request.id
              AND request.version_kind = 'Replacement'
              AND request.requires_manual_fulfillment
              AND request.status = 'Cancelled'
              AND history.to_status = 'Cancelled'
              AND history.reason IN (
                  'Replacement approved: the wrong copy was removed and the book is being looked for again.',
                  'The wrong copy was already removed by an administrator.');
            """);
    }

    /// <inheritdoc />
    protected override void Down(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.DropColumn(
            name: "report_resolved_at_utc",
            schema: "requests",
            table: "book_requests");
    }
}
