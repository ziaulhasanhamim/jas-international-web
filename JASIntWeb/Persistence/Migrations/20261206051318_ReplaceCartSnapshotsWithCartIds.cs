using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace JASIntWeb.Persistence.Migrations;

/// <inheritdoc />
public partial class _20261206051318_ReplaceCartSnapshotsWithCartIds : Migration
{
    /// <inheritdoc />
    protected override void Up(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.DropColumn(
            name: "CartSnapshot",
            table: "VisitorLogs");

        migrationBuilder.AddColumn<int>(
            name: "CartId",
            table: "VisitorLogs",
            type: "integer",
            nullable: true);
    }

    /// <inheritdoc />
    protected override void Down(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.DropColumn(
            name: "CartId",
            table: "VisitorLogs");

        migrationBuilder.AddColumn<string>(
            name: "CartSnapshot",
            table: "VisitorLogs",
            type: "text",
            nullable: true);
    }
}
