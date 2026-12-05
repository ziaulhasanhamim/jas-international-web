using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace JASIntWeb.Persistence.Migrations;

/// <inheritdoc />
public partial class _20261205184648_IndexAccountVisitorJourneys : Migration
{
    /// <inheritdoc />
    protected override void Up(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.CreateIndex(
            name: "IX_VisitorLogs_ConvertedOrderId",
            table: "VisitorLogs",
            column: "ConvertedOrderId");

        migrationBuilder.CreateIndex(
            name: "IX_VisitorLogs_UserId_Timestamp",
            table: "VisitorLogs",
            columns: new[] { "UserId", "Timestamp" });
    }

    /// <inheritdoc />
    protected override void Down(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.DropIndex(
            name: "IX_VisitorLogs_ConvertedOrderId",
            table: "VisitorLogs");

        migrationBuilder.DropIndex(
            name: "IX_VisitorLogs_UserId_Timestamp",
            table: "VisitorLogs");
    }
}
