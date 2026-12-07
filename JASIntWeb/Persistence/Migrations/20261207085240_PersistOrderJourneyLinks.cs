using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace JASIntWeb.Persistence.Migrations;

/// <inheritdoc />
public partial class _20261207085240_PersistOrderJourneyLinks : Migration
{
    /// <inheritdoc />
    protected override void Up(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.AddColumn<bool>(
            name: "TrackingAllowed",
            table: "Orders",
            type: "boolean",
            nullable: true);

        migrationBuilder.AddColumn<int>(
            name: "TrackingCartId",
            table: "Orders",
            type: "integer",
            nullable: true);

        migrationBuilder.AddColumn<string>(
            name: "TrackingSessionId",
            table: "Orders",
            type: "character varying(100)",
            maxLength: 100,
            nullable: true);

        migrationBuilder.AddColumn<string>(
            name: "TrackingVisitorId",
            table: "Orders",
            type: "character varying(100)",
            maxLength: 100,
            nullable: true);
    }

    /// <inheritdoc />
    protected override void Down(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.DropColumn(
            name: "TrackingAllowed",
            table: "Orders");

        migrationBuilder.DropColumn(
            name: "TrackingCartId",
            table: "Orders");

        migrationBuilder.DropColumn(
            name: "TrackingSessionId",
            table: "Orders");

        migrationBuilder.DropColumn(
            name: "TrackingVisitorId",
            table: "Orders");
    }
}
