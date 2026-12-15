using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace BemAqui.Host.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class SalesOrderInvoiceVnd02b2 : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<bool>(
                name: "issued_outside",
                schema: "fiscal",
                table: "outgoing_invoices",
                type: "boolean",
                nullable: false,
                defaultValue: false);

            migrationBuilder.AddColumn<int>(
                name: "sale_attempt",
                schema: "fiscal",
                table: "outgoing_invoices",
                type: "integer",
                nullable: false,
                defaultValue: 0);

            migrationBuilder.AddColumn<Guid>(
                name: "sale_id",
                schema: "fiscal",
                table: "outgoing_invoices",
                type: "uuid",
                nullable: true);

            migrationBuilder.AddColumn<Guid>(
                name: "sales_order_id",
                schema: "fiscal",
                table: "outgoing_invoices",
                type: "uuid",
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "sales_order_number",
                schema: "fiscal",
                table: "outgoing_invoices",
                type: "character varying(40)",
                maxLength: 40,
                nullable: true);

            migrationBuilder.AddColumn<Guid>(
                name: "sale_line_id",
                schema: "fiscal",
                table: "outgoing_invoice_items",
                type: "uuid",
                nullable: true);

            migrationBuilder.AddColumn<DateTimeOffset>(
                name: "invoiced_at",
                schema: "sales",
                table: "orders",
                type: "timestamp with time zone",
                nullable: true);

            migrationBuilder.AddColumn<bool>(
                name: "ship_without_invoice",
                schema: "sales",
                table: "order_parameters",
                type: "boolean",
                nullable: false,
                defaultValue: false);

            migrationBuilder.CreateIndex(
                name: "ix_outgoing_invoices_sales_order_id",
                schema: "fiscal",
                table: "outgoing_invoices",
                column: "sales_order_id",
                filter: "sales_order_id IS NOT NULL");

            migrationBuilder.CreateIndex(
                name: "ux_outgoing_invoices_active_sale",
                schema: "fiscal",
                table: "outgoing_invoices",
                column: "sale_id",
                unique: true,
                filter: "sale_id IS NOT NULL AND discarded_at IS NULL AND status NOT IN ('Cancelled', 'Rejected', 'Denied')");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropIndex(
                name: "ix_outgoing_invoices_sales_order_id",
                schema: "fiscal",
                table: "outgoing_invoices");

            migrationBuilder.DropIndex(
                name: "ux_outgoing_invoices_active_sale",
                schema: "fiscal",
                table: "outgoing_invoices");

            migrationBuilder.DropColumn(
                name: "issued_outside",
                schema: "fiscal",
                table: "outgoing_invoices");

            migrationBuilder.DropColumn(
                name: "sale_attempt",
                schema: "fiscal",
                table: "outgoing_invoices");

            migrationBuilder.DropColumn(
                name: "sale_id",
                schema: "fiscal",
                table: "outgoing_invoices");

            migrationBuilder.DropColumn(
                name: "sales_order_id",
                schema: "fiscal",
                table: "outgoing_invoices");

            migrationBuilder.DropColumn(
                name: "sales_order_number",
                schema: "fiscal",
                table: "outgoing_invoices");

            migrationBuilder.DropColumn(
                name: "sale_line_id",
                schema: "fiscal",
                table: "outgoing_invoice_items");

            migrationBuilder.DropColumn(
                name: "invoiced_at",
                schema: "sales",
                table: "orders");

            migrationBuilder.DropColumn(
                name: "ship_without_invoice",
                schema: "sales",
                table: "order_parameters");
        }
    }
}
