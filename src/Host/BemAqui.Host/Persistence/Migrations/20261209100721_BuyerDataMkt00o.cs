using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace BemAqui.Host.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class BuyerDataMkt00o : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<int>(
                name: "buyer_data_retention_days",
                schema: "marketplaces",
                table: "order_settings",
                type: "integer",
                nullable: false,
                defaultValue: 90);

            migrationBuilder.AddColumn<DateTimeOffset>(
                name: "buyer_data_retention_set_at",
                schema: "marketplaces",
                table: "order_settings",
                type: "timestamp with time zone",
                nullable: true);

            migrationBuilder.AddColumn<bool>(
                name: "buyer_data_fiscal_kept",
                schema: "marketplaces",
                table: "channel_orders",
                type: "boolean",
                nullable: false,
                defaultValue: false);

            migrationBuilder.AddColumn<DateOnly>(
                name: "buyer_data_purge_after",
                schema: "marketplaces",
                table: "channel_orders",
                type: "date",
                nullable: true);

            migrationBuilder.AddColumn<DateTimeOffset>(
                name: "buyer_data_purged_at",
                schema: "marketplaces",
                table: "channel_orders",
                type: "timestamp with time zone",
                nullable: true);

            migrationBuilder.CreateIndex(
                name: "ix_channel_orders_buyer_data_purge",
                schema: "marketplaces",
                table: "channel_orders",
                column: "buyer_data_purge_after",
                filter: "buyer_data_purged_at IS NULL AND buyer_data_purge_after IS NOT NULL");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropIndex(
                name: "ix_channel_orders_buyer_data_purge",
                schema: "marketplaces",
                table: "channel_orders");

            migrationBuilder.DropColumn(
                name: "buyer_data_retention_days",
                schema: "marketplaces",
                table: "order_settings");

            migrationBuilder.DropColumn(
                name: "buyer_data_retention_set_at",
                schema: "marketplaces",
                table: "order_settings");

            migrationBuilder.DropColumn(
                name: "buyer_data_fiscal_kept",
                schema: "marketplaces",
                table: "channel_orders");

            migrationBuilder.DropColumn(
                name: "buyer_data_purge_after",
                schema: "marketplaces",
                table: "channel_orders");

            migrationBuilder.DropColumn(
                name: "buyer_data_purged_at",
                schema: "marketplaces",
                table: "channel_orders");
        }
    }
}
