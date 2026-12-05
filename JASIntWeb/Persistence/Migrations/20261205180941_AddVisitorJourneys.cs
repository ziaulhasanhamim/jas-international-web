using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace JASIntWeb.Persistence.Migrations;

/// <inheritdoc />
public partial class _20261205180941_AddVisitorJourneys : Migration
{
    /// <inheritdoc />
    protected override void Up(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.AddColumn<string>(
            name: "CartSnapshot",
            table: "VisitorLogs",
            type: "text",
            nullable: true);

        migrationBuilder.AddColumn<string>(
            name: "Detail",
            table: "VisitorLogs",
            type: "text",
            nullable: true);

        migrationBuilder.AddColumn<string>(
            name: "EventId",
            table: "VisitorLogs",
            type: "text",
            nullable: true);

        migrationBuilder.AddColumn<string>(
            name: "EventName",
            table: "VisitorLogs",
            type: "text",
            nullable: false,
            defaultValue: "page_view");

        migrationBuilder.AddColumn<DateTimeOffset>(
            name: "LastSeenAt",
            table: "VisitorLogs",
            type: "timestamp with time zone",
            nullable: true);

        migrationBuilder.CreateIndex(
            name: "IX_VisitorLogs_VisitorId_EventId",
            table: "VisitorLogs",
            columns: new[] { "VisitorId", "EventId" });
    }

    /// <inheritdoc />
    protected override void Down(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.DropIndex(
            name: "IX_VisitorLogs_VisitorId_EventId",
            table: "VisitorLogs");

        migrationBuilder.DropColumn(
            name: "CartSnapshot",
            table: "VisitorLogs");

        migrationBuilder.DropColumn(
            name: "Detail",
            table: "VisitorLogs");

        migrationBuilder.DropColumn(
            name: "EventId",
            table: "VisitorLogs");

        migrationBuilder.DropColumn(
            name: "EventName",
            table: "VisitorLogs");

        migrationBuilder.DropColumn(
            name: "LastSeenAt",
            table: "VisitorLogs");
    }
}
