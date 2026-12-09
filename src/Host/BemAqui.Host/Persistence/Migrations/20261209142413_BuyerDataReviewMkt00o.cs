using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace BemAqui.Host.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class BuyerDataReviewMkt00o : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<bool>(
                name: "channel_buyer",
                schema: "parties",
                table: "parties",
                type: "boolean",
                nullable: false,
                defaultValue: false);

            // MKT-00o (revisão B7): marca os compradores já criados pelo módulo de canais (o terceiro do próprio canal, "#canal", não é comprador).
            migrationBuilder.Sql("UPDATE parties.parties SET channel_buyer = true WHERE origin = 'marketplace' AND origin_channel IS NOT NULL AND origin_external_id IS NOT NULL AND origin_external_id <> '#canal';");

            migrationBuilder.AddColumn<DateOnly>(
                name: "buyer_data_fiscal_kept_until",
                schema: "marketplaces",
                table: "channel_orders",
                type: "date",
                nullable: true);

            migrationBuilder.AddColumn<DateTimeOffset>(
                name: "buyer_data_purge_requested_at",
                schema: "marketplaces",
                table: "channel_orders",
                type: "timestamp with time zone",
                nullable: true);

            migrationBuilder.AddColumn<DateTimeOffset>(
                name: "buyer_party_checked_at",
                schema: "marketplaces",
                table: "channel_orders",
                type: "timestamp with time zone",
                nullable: true);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropColumn(
                name: "channel_buyer",
                schema: "parties",
                table: "parties");

            migrationBuilder.DropColumn(
                name: "buyer_data_fiscal_kept_until",
                schema: "marketplaces",
                table: "channel_orders");

            migrationBuilder.DropColumn(
                name: "buyer_data_purge_requested_at",
                schema: "marketplaces",
                table: "channel_orders");

            migrationBuilder.DropColumn(
                name: "buyer_party_checked_at",
                schema: "marketplaces",
                table: "channel_orders");
        }
    }
}
