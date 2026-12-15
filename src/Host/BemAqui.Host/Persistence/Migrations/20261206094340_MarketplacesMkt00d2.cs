using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace BemAqui.Host.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class MarketplacesMkt00d2 : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<DateTimeOffset>(
                name: "emailed_at",
                schema: "marketplaces",
                table: "health_events",
                type: "timestamp with time zone",
                nullable: true);

            migrationBuilder.AddColumn<bool>(
                name: "email_shipping_deadline",
                schema: "marketplaces",
                table: "channel_accounts",
                type: "boolean",
                nullable: false,
                defaultValue: true);

            migrationBuilder.AddColumn<bool>(
                name: "email_sold_without_stock",
                schema: "marketplaces",
                table: "channel_accounts",
                type: "boolean",
                nullable: false,
                defaultValue: true);

            migrationBuilder.CreateIndex(
                name: "ix_health_events_emailed",
                schema: "marketplaces",
                table: "health_events",
                columns: new[] { "account_id", "kind", "emailed_at" });
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropIndex(
                name: "ix_health_events_emailed",
                schema: "marketplaces",
                table: "health_events");

            migrationBuilder.DropColumn(
                name: "emailed_at",
                schema: "marketplaces",
                table: "health_events");

            migrationBuilder.DropColumn(
                name: "email_shipping_deadline",
                schema: "marketplaces",
                table: "channel_accounts");

            migrationBuilder.DropColumn(
                name: "email_sold_without_stock",
                schema: "marketplaces",
                table: "channel_accounts");
        }
    }
}
