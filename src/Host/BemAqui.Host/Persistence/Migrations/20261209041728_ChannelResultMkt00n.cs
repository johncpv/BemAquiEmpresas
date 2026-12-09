using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace BemAqui.Host.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class ChannelResultMkt00n : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<decimal>(
                name: "tax_amount",
                schema: "marketplaces",
                table: "channel_orders",
                type: "numeric(18,2)",
                precision: 18,
                scale: 2,
                nullable: true);

            migrationBuilder.AddColumn<Guid>(
                name: "tax_invoice_id",
                schema: "marketplaces",
                table: "channel_orders",
                type: "uuid",
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "tax_source",
                schema: "marketplaces",
                table: "channel_orders",
                type: "character varying(16)",
                maxLength: 16,
                nullable: true);

            migrationBuilder.AddColumn<decimal>(
                name: "estimated_tax_percent",
                schema: "marketplaces",
                table: "channel_accounts",
                type: "numeric(5,2)",
                precision: 5,
                scale: 2,
                nullable: true);

            migrationBuilder.AddColumn<DateTimeOffset>(
                name: "estimated_tax_percent_at",
                schema: "marketplaces",
                table: "channel_accounts",
                type: "timestamp with time zone",
                nullable: true);

            migrationBuilder.AddColumn<Guid>(
                name: "estimated_tax_percent_by",
                schema: "marketplaces",
                table: "channel_accounts",
                type: "uuid",
                nullable: true);

            migrationBuilder.CreateIndex(
                name: "ix_channel_orders_sale",
                schema: "marketplaces",
                table: "channel_orders",
                column: "sale_id",
                filter: "sale_id IS NOT NULL");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropIndex(
                name: "ix_channel_orders_sale",
                schema: "marketplaces",
                table: "channel_orders");

            migrationBuilder.DropColumn(
                name: "tax_amount",
                schema: "marketplaces",
                table: "channel_orders");

            migrationBuilder.DropColumn(
                name: "tax_invoice_id",
                schema: "marketplaces",
                table: "channel_orders");

            migrationBuilder.DropColumn(
                name: "tax_source",
                schema: "marketplaces",
                table: "channel_orders");

            migrationBuilder.DropColumn(
                name: "estimated_tax_percent",
                schema: "marketplaces",
                table: "channel_accounts");

            migrationBuilder.DropColumn(
                name: "estimated_tax_percent_at",
                schema: "marketplaces",
                table: "channel_accounts");

            migrationBuilder.DropColumn(
                name: "estimated_tax_percent_by",
                schema: "marketplaces",
                table: "channel_accounts");
        }
    }
}
