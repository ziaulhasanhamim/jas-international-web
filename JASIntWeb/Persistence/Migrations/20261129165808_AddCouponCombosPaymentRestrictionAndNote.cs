using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace JASIntWeb.Persistence.Migrations;

/// <inheritdoc />
public partial class _20261129165808_AddCouponCombosPaymentRestrictionAndNote : Migration
{
    /// <inheritdoc />
    protected override void Up(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.AddColumn<string>(
            name: "CustomerNote",
            table: "Coupons",
            type: "character varying(500)",
            maxLength: 500,
            nullable: true);

        migrationBuilder.AddColumn<bool>(
            name: "IncludesFreeDelivery",
            table: "Coupons",
            type: "boolean",
            nullable: false,
            defaultValue: false);

        migrationBuilder.AddColumn<int>(
            name: "PaymentRestriction",
            table: "Coupons",
            type: "integer",
            nullable: false,
            defaultValue: 0);
    }

    /// <inheritdoc />
    protected override void Down(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.DropColumn(
            name: "CustomerNote",
            table: "Coupons");

        migrationBuilder.DropColumn(
            name: "IncludesFreeDelivery",
            table: "Coupons");

        migrationBuilder.DropColumn(
            name: "PaymentRestriction",
            table: "Coupons");
    }
}
