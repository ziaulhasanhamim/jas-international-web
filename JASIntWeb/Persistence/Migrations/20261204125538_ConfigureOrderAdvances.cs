using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace JASIntWeb.Persistence.Migrations;

/// <inheritdoc />
public partial class _20261204125538_ConfigureOrderAdvances : Migration
{
    /// <inheritdoc />
    protected override void Up(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.AddColumn<decimal>(
            name: "CodAdvanceAmount",
            table: "Products",
            type: "numeric",
            nullable: true);

        migrationBuilder.AddColumn<decimal>(
            name: "RequiredAdvanceAmount",
            table: "Orders",
            type: "numeric",
            nullable: true);

        migrationBuilder.AddColumn<int>(
            name: "AdvanceBasis",
            table: "DeliverySettings",
            type: "integer",
            nullable: false,
            defaultValue: 0);

        migrationBuilder.AddColumn<bool>(
            name: "LimitHubRateToCity",
            table: "DeliverySettings",
            type: "boolean",
            nullable: false,
            defaultValue: false);

        migrationBuilder.AddColumn<int>(
            name: "ProductAdvanceStrategy",
            table: "DeliverySettings",
            type: "integer",
            nullable: false,
            defaultValue: 0);

        migrationBuilder.AddColumn<bool>(
            name: "WaiveHubCityAdvance",
            table: "DeliverySettings",
            type: "boolean",
            nullable: false,
            defaultValue: false);
    }

    /// <inheritdoc />
    protected override void Down(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.DropColumn(
            name: "CodAdvanceAmount",
            table: "Products");

        migrationBuilder.DropColumn(
            name: "RequiredAdvanceAmount",
            table: "Orders");

        migrationBuilder.DropColumn(
            name: "AdvanceBasis",
            table: "DeliverySettings");

        migrationBuilder.DropColumn(
            name: "LimitHubRateToCity",
            table: "DeliverySettings");

        migrationBuilder.DropColumn(
            name: "ProductAdvanceStrategy",
            table: "DeliverySettings");

        migrationBuilder.DropColumn(
            name: "WaiveHubCityAdvance",
            table: "DeliverySettings");
    }
}
