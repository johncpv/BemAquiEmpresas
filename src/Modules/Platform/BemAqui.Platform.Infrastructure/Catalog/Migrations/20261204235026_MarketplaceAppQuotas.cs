using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace BemAqui.Platform.Infrastructure.Catalog.Migrations
{
    /// <inheritdoc />
    public partial class MarketplaceAppQuotas : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.CreateTable(
                name: "marketplace_app_quotas",
                schema: "catalog",
                columns: table => new
                {
                    id = table.Column<Guid>(type: "uuid", nullable: false),
                    channel = table.Column<string>(type: "character varying(32)", maxLength: 32, nullable: false),
                    window_start = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    reserved = table.Column<int>(type: "integer", nullable: false),
                    paused_until = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                    pause_reason = table.Column<string>(type: "character varying(40)", maxLength: 40, nullable: true),
                    pause_level = table.Column<int>(type: "integer", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_marketplace_app_quotas", x => x.id);
                });

            migrationBuilder.CreateTable(
                name: "marketplace_app_refusals",
                schema: "catalog",
                columns: table => new
                {
                    id = table.Column<Guid>(type: "uuid", nullable: false),
                    channel = table.Column<string>(type: "character varying(32)", maxLength: 32, nullable: false),
                    tenant_id = table.Column<Guid>(type: "uuid", nullable: false),
                    occurred_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_marketplace_app_refusals", x => x.id);
                });

            migrationBuilder.CreateIndex(
                name: "ix_marketplace_app_refusals_channel_occurred_at",
                schema: "catalog",
                table: "marketplace_app_refusals",
                columns: new[] { "channel", "occurred_at" });

            migrationBuilder.CreateIndex(
                name: "ix_marketplace_app_quotas_channel_window_start",
                schema: "catalog",
                table: "marketplace_app_quotas",
                columns: new[] { "channel", "window_start" },
                unique: true);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "marketplace_app_refusals",
                schema: "catalog");

            migrationBuilder.DropTable(
                name: "marketplace_app_quotas",
                schema: "catalog");
        }
    }
}
