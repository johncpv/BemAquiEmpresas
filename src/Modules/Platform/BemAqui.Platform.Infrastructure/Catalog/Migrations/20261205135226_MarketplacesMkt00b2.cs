using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace BemAqui.Platform.Infrastructure.Catalog.Migrations
{
    /// <inheritdoc />
    public partial class MarketplacesMkt00b2 : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<string>(
                name: "pause_reason",
                schema: "catalog",
                table: "marketplace_apps",
                type: "character varying(200)",
                maxLength: 200,
                nullable: true);

            migrationBuilder.AddColumn<DateTimeOffset>(
                name: "paused_at",
                schema: "catalog",
                table: "marketplace_apps",
                type: "timestamp with time zone",
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "previous_credentials_cipher",
                schema: "catalog",
                table: "marketplace_apps",
                type: "character varying(2048)",
                maxLength: 2048,
                nullable: true);

            migrationBuilder.AddColumn<DateTimeOffset>(
                name: "previous_credentials_expires_at",
                schema: "catalog",
                table: "marketplace_apps",
                type: "timestamp with time zone",
                nullable: true);

            migrationBuilder.CreateTable(
                name: "marketplace_account_failures",
                schema: "catalog",
                columns: table => new
                {
                    id = table.Column<Guid>(type: "uuid", nullable: false),
                    channel = table.Column<string>(type: "character varying(32)", maxLength: 32, nullable: false),
                    tenant_id = table.Column<Guid>(type: "uuid", nullable: false),
                    seller_id = table.Column<string>(type: "character varying(64)", maxLength: 64, nullable: false),
                    occurred_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_marketplace_account_failures", x => x.id);
                });

            migrationBuilder.CreateIndex(
                name: "ix_marketplace_account_failures_channel_occurred_at",
                schema: "catalog",
                table: "marketplace_account_failures",
                columns: new[] { "channel", "occurred_at" });
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "marketplace_account_failures",
                schema: "catalog");

            migrationBuilder.DropColumn(
                name: "pause_reason",
                schema: "catalog",
                table: "marketplace_apps");

            migrationBuilder.DropColumn(
                name: "paused_at",
                schema: "catalog",
                table: "marketplace_apps");

            migrationBuilder.DropColumn(
                name: "previous_credentials_cipher",
                schema: "catalog",
                table: "marketplace_apps");

            migrationBuilder.DropColumn(
                name: "previous_credentials_expires_at",
                schema: "catalog",
                table: "marketplace_apps");
        }
    }
}
