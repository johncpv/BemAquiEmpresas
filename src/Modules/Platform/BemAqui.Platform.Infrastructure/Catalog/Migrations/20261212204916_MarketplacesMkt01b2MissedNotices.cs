using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace BemAqui.Platform.Infrastructure.Catalog.Migrations
{
    /// <inheritdoc />
    public partial class MarketplacesMkt01b2MissedNotices : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<string>(
                name: "missed_key",
                schema: "catalog",
                table: "marketplace_notice_inbox",
                type: "character varying(40)",
                maxLength: 40,
                nullable: true);

            migrationBuilder.CreateTable(
                name: "marketplace_missed_notice_runs",
                schema: "catalog",
                columns: table => new
                {
                    id = table.Column<Guid>(type: "uuid", nullable: false),
                    channel = table.Column<string>(type: "character varying(32)", maxLength: 32, nullable: false),
                    cursor = table.Column<string>(type: "character varying(80)", maxLength: 80, nullable: true),
                    checked_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                    attempt_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                    last_error = table.Column<string>(type: "character varying(40)", maxLength: 40, nullable: true),
                    last_recovered = table.Column<int>(type: "integer", nullable: false),
                    running_until = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                    run_token = table.Column<Guid>(type: "uuid", nullable: true),
                    updated_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_marketplace_missed_notice_runs", x => x.id);
                });

            migrationBuilder.CreateIndex(
                name: "ix_marketplace_notice_inbox_resource",
                schema: "catalog",
                table: "marketplace_notice_inbox",
                columns: new[] { "channel", "seller_id", "resource_id" });

            migrationBuilder.CreateIndex(
                name: "ux_marketplace_notice_inbox_missed",
                schema: "catalog",
                table: "marketplace_notice_inbox",
                columns: new[] { "channel", "missed_key" },
                unique: true,
                filter: "missed_key IS NOT NULL");

            migrationBuilder.CreateIndex(
                name: "ux_marketplace_missed_notice_runs_channel",
                schema: "catalog",
                table: "marketplace_missed_notice_runs",
                column: "channel",
                unique: true);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "marketplace_missed_notice_runs",
                schema: "catalog");

            migrationBuilder.DropIndex(
                name: "ix_marketplace_notice_inbox_resource",
                schema: "catalog",
                table: "marketplace_notice_inbox");

            migrationBuilder.DropIndex(
                name: "ux_marketplace_notice_inbox_missed",
                schema: "catalog",
                table: "marketplace_notice_inbox");

            migrationBuilder.DropColumn(
                name: "missed_key",
                schema: "catalog",
                table: "marketplace_notice_inbox");
        }
    }
}
