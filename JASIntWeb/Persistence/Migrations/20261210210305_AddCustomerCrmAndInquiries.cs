using System;
using Microsoft.EntityFrameworkCore.Migrations;
using Npgsql.EntityFrameworkCore.PostgreSQL.Metadata;

#nullable disable

namespace JASIntWeb.Persistence.Migrations;

/// <inheritdoc />
public partial class _20261210210305_AddCustomerCrmAndInquiries : Migration
{
    /// <inheritdoc />
    protected override void Up(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.CreateTable(
            name: "CustomerContacts",
            columns: table => new
            {
                Id = table.Column<int>(type: "integer", nullable: false)
                    .Annotation("Npgsql:ValueGenerationStrategy", NpgsqlValueGenerationStrategy.IdentityByDefaultColumn),
                FullName = table.Column<string>(type: "character varying(120)", maxLength: 120, nullable: false),
                PhoneNumber = table.Column<string>(type: "character varying(30)", maxLength: 30, nullable: false),
                NormalizedPhone = table.Column<string>(type: "character varying(20)", maxLength: 20, nullable: false),
                AlternatePhone = table.Column<string>(type: "character varying(30)", maxLength: 30, nullable: true),
                WhatsAppNumber = table.Column<string>(type: "character varying(30)", maxLength: 30, nullable: true),
                MessengerHandle = table.Column<string>(type: "character varying(120)", maxLength: 120, nullable: true),
                Email = table.Column<string>(type: "character varying(254)", maxLength: 254, nullable: true),
                CompanyOrShopName = table.Column<string>(type: "character varying(160)", maxLength: 160, nullable: true),
                SourceChannel = table.Column<string>(type: "character varying(40)", maxLength: 40, nullable: false),
                IsVip = table.Column<bool>(type: "boolean", nullable: false),
                Tags = table.Column<string>(type: "character varying(300)", maxLength: 300, nullable: true),
                Division = table.Column<string>(type: "character varying(60)", maxLength: 60, nullable: true),
                District = table.Column<string>(type: "character varying(60)", maxLength: 60, nullable: true),
                Thana = table.Column<string>(type: "character varying(80)", maxLength: 80, nullable: true),
                FullAddress = table.Column<string>(type: "character varying(400)", maxLength: 400, nullable: true),
                Notes = table.Column<string>(type: "character varying(2000)", maxLength: 2000, nullable: true),
                LastContactedAt = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                UserId = table.Column<int>(type: "integer", nullable: true),
                CreatedAt = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                UpdatedAt = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                CreatedByUserId = table.Column<int>(type: "integer", nullable: true),
                UpdatedByUserId = table.Column<int>(type: "integer", nullable: true)
            },
            constraints: table =>
            {
                table.PrimaryKey("PK_CustomerContacts", x => x.Id);
            });

        migrationBuilder.CreateTable(
            name: "CustomerInquiries",
            columns: table => new
            {
                Id = table.Column<int>(type: "integer", nullable: false)
                    .Annotation("Npgsql:ValueGenerationStrategy", NpgsqlValueGenerationStrategy.IdentityByDefaultColumn),
                CustomerContactId = table.Column<int>(type: "integer", nullable: false),
                ProductId = table.Column<int>(type: "integer", nullable: true),
                ProductVariantId = table.Column<int>(type: "integer", nullable: true),
                RequestedProductName = table.Column<string>(type: "character varying(200)", maxLength: 200, nullable: false),
                DesiredQuantity = table.Column<int>(type: "integer", nullable: false),
                TargetPrice = table.Column<decimal>(type: "numeric", nullable: true),
                Channel = table.Column<string>(type: "character varying(40)", maxLength: 40, nullable: false),
                Type = table.Column<int>(type: "integer", nullable: false),
                Status = table.Column<int>(type: "integer", nullable: false),
                Notes = table.Column<string>(type: "character varying(1000)", maxLength: 1000, nullable: true),
                FollowUpDate = table.Column<DateOnly>(type: "date", nullable: true),
                NotifiedAt = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                ConvertedOrderId = table.Column<int>(type: "integer", nullable: true),
                CreatedAt = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                UpdatedAt = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                CreatedByUserId = table.Column<int>(type: "integer", nullable: true),
                UpdatedByUserId = table.Column<int>(type: "integer", nullable: true)
            },
            constraints: table =>
            {
                table.PrimaryKey("PK_CustomerInquiries", x => x.Id);
                table.ForeignKey(
                    name: "FK_CustomerInquiries_CustomerContacts_CustomerContactId",
                    column: x => x.CustomerContactId,
                    principalTable: "CustomerContacts",
                    principalColumn: "Id",
                    onDelete: ReferentialAction.Cascade);
                table.ForeignKey(
                    name: "FK_CustomerInquiries_ProductVariants_ProductVariantId",
                    column: x => x.ProductVariantId,
                    principalTable: "ProductVariants",
                    principalColumn: "Id",
                    onDelete: ReferentialAction.SetNull);
                table.ForeignKey(
                    name: "FK_CustomerInquiries_Products_ProductId",
                    column: x => x.ProductId,
                    principalTable: "Products",
                    principalColumn: "Id",
                    onDelete: ReferentialAction.SetNull);
            });

        migrationBuilder.CreateIndex(
            name: "IX_CustomerContacts_IsVip",
            table: "CustomerContacts",
            column: "IsVip");

        migrationBuilder.CreateIndex(
            name: "IX_CustomerContacts_NormalizedPhone",
            table: "CustomerContacts",
            column: "NormalizedPhone",
            unique: true);

        migrationBuilder.CreateIndex(
            name: "IX_CustomerContacts_SourceChannel",
            table: "CustomerContacts",
            column: "SourceChannel");

        migrationBuilder.CreateIndex(
            name: "IX_CustomerContacts_UserId",
            table: "CustomerContacts",
            column: "UserId");

        migrationBuilder.CreateIndex(
            name: "IX_CustomerInquiries_CustomerContactId",
            table: "CustomerInquiries",
            column: "CustomerContactId");

        migrationBuilder.CreateIndex(
            name: "IX_CustomerInquiries_ProductId",
            table: "CustomerInquiries",
            column: "ProductId");

        migrationBuilder.CreateIndex(
            name: "IX_CustomerInquiries_ProductVariantId",
            table: "CustomerInquiries",
            column: "ProductVariantId");

        migrationBuilder.CreateIndex(
            name: "IX_CustomerInquiries_Status_FollowUpDate",
            table: "CustomerInquiries",
            columns: new[] { "Status", "FollowUpDate" });
    }

    /// <inheritdoc />
    protected override void Down(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.DropTable(
            name: "CustomerInquiries");

        migrationBuilder.DropTable(
            name: "CustomerContacts");
    }
}
