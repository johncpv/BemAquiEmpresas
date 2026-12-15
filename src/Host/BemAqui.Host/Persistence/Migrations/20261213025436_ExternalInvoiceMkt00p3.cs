using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace BemAqui.Host.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class ExternalInvoiceMkt00p3 : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<DateTimeOffset>(
                name: "external_invoice_at",
                schema: "marketplaces",
                table: "channel_orders",
                type: "timestamp with time zone",
                nullable: true);

            migrationBuilder.AddColumn<Guid>(
                name: "external_invoice_attachment_id",
                schema: "marketplaces",
                table: "channel_orders",
                type: "uuid",
                nullable: true);

            migrationBuilder.AddColumn<Guid>(
                name: "external_invoice_by",
                schema: "marketplaces",
                table: "channel_orders",
                type: "uuid",
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "external_invoice_reason",
                schema: "marketplaces",
                table: "channel_orders",
                type: "character varying(300)",
                maxLength: 300,
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "external_invoice_sha256",
                schema: "marketplaces",
                table: "channel_orders",
                type: "character varying(64)",
                maxLength: 64,
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "external_invoice_taxes",
                schema: "marketplaces",
                table: "channel_orders",
                type: "jsonb",
                nullable: true);

            migrationBuilder.CreateIndex(
                name: "ux_channel_orders_external_invoice_key",
                schema: "marketplaces",
                table: "channel_orders",
                column: "invoice_access_key",
                unique: true,
                filter: "external_invoice_at IS NOT NULL");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropIndex(
                name: "ux_channel_orders_external_invoice_key",
                schema: "marketplaces",
                table: "channel_orders");

            migrationBuilder.DropColumn(
                name: "external_invoice_at",
                schema: "marketplaces",
                table: "channel_orders");

            migrationBuilder.DropColumn(
                name: "external_invoice_attachment_id",
                schema: "marketplaces",
                table: "channel_orders");

            migrationBuilder.DropColumn(
                name: "external_invoice_by",
                schema: "marketplaces",
                table: "channel_orders");

            migrationBuilder.DropColumn(
                name: "external_invoice_reason",
                schema: "marketplaces",
                table: "channel_orders");

            migrationBuilder.DropColumn(
                name: "external_invoice_sha256",
                schema: "marketplaces",
                table: "channel_orders");

            migrationBuilder.DropColumn(
                name: "external_invoice_taxes",
                schema: "marketplaces",
                table: "channel_orders");
        }
    }
}
