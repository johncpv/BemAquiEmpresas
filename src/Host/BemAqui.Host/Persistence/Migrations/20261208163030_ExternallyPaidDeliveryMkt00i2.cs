using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace BemAqui.Host.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class ExternallyPaidDeliveryMkt00i2 : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropCheckConstraint(
                name: "ck_sales_totals",
                schema: "sales",
                table: "sales");

            migrationBuilder.DropCheckConstraint(
                name: "ck_orders_totals",
                schema: "sales",
                table: "orders");

            migrationBuilder.AddColumn<decimal>(
                name: "shipping_amount",
                schema: "sales",
                table: "sales",
                type: "numeric(18,2)",
                precision: 18,
                scale: 2,
                nullable: false,
                defaultValue: 0m);

            migrationBuilder.AddColumn<bool>(
                name: "without_stock_movement",
                schema: "sales",
                table: "sales",
                type: "boolean",
                nullable: false,
                defaultValue: false);

            migrationBuilder.AddColumn<DateTimeOffset>(
                name: "ship_by",
                schema: "sales",
                table: "orders",
                type: "timestamp with time zone",
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "ship_to_city",
                schema: "sales",
                table: "orders",
                type: "character varying(80)",
                maxLength: 80,
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "ship_to_complement",
                schema: "sales",
                table: "orders",
                type: "character varying(80)",
                maxLength: 80,
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "ship_to_district",
                schema: "sales",
                table: "orders",
                type: "character varying(80)",
                maxLength: 80,
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "ship_to_ibge",
                schema: "sales",
                table: "orders",
                type: "character varying(7)",
                maxLength: 7,
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "ship_to_name",
                schema: "sales",
                table: "orders",
                type: "character varying(120)",
                maxLength: 120,
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "ship_to_notes",
                schema: "sales",
                table: "orders",
                type: "character varying(200)",
                maxLength: 200,
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "ship_to_number",
                schema: "sales",
                table: "orders",
                type: "character varying(20)",
                maxLength: 20,
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "ship_to_state",
                schema: "sales",
                table: "orders",
                type: "character varying(2)",
                maxLength: 2,
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "ship_to_street",
                schema: "sales",
                table: "orders",
                type: "character varying(200)",
                maxLength: 200,
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "ship_to_zip",
                schema: "sales",
                table: "orders",
                type: "character varying(8)",
                maxLength: 8,
                nullable: true);

            migrationBuilder.AddColumn<decimal>(
                name: "shipping_amount",
                schema: "sales",
                table: "orders",
                type: "numeric(18,2)",
                precision: 18,
                scale: 2,
                nullable: false,
                defaultValue: 0m);

            migrationBuilder.AddColumn<bool>(
                name: "sold_without_stock",
                schema: "sales",
                table: "orders",
                type: "boolean",
                nullable: false,
                defaultValue: false);

            migrationBuilder.AddColumn<string>(
                name: "stock_handling",
                schema: "sales",
                table: "orders",
                type: "character varying(16)",
                maxLength: 16,
                nullable: true);

            migrationBuilder.AddCheckConstraint(
                name: "ck_sales_totals",
                schema: "sales",
                table: "sales",
                sql: "subtotal >= 0 AND discount_total >= 0 AND service_fee >= 0 AND total >= 0 AND shipping_amount >= 0");

            migrationBuilder.CreateIndex(
                name: "ix_orders_ship_by",
                schema: "sales",
                table: "orders",
                column: "ship_by",
                filter: "ship_by IS NOT NULL");

            migrationBuilder.AddCheckConstraint(
                name: "ck_orders_totals",
                schema: "sales",
                table: "orders",
                sql: "subtotal >= 0 AND discount_total >= 0 AND order_discount >= 0 AND total >= 0 AND shipping_amount >= 0");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropCheckConstraint(
                name: "ck_sales_totals",
                schema: "sales",
                table: "sales");

            migrationBuilder.DropIndex(
                name: "ix_orders_ship_by",
                schema: "sales",
                table: "orders");

            migrationBuilder.DropCheckConstraint(
                name: "ck_orders_totals",
                schema: "sales",
                table: "orders");

            migrationBuilder.DropColumn(
                name: "shipping_amount",
                schema: "sales",
                table: "sales");

            migrationBuilder.DropColumn(
                name: "without_stock_movement",
                schema: "sales",
                table: "sales");

            migrationBuilder.DropColumn(
                name: "ship_by",
                schema: "sales",
                table: "orders");

            migrationBuilder.DropColumn(
                name: "ship_to_city",
                schema: "sales",
                table: "orders");

            migrationBuilder.DropColumn(
                name: "ship_to_complement",
                schema: "sales",
                table: "orders");

            migrationBuilder.DropColumn(
                name: "ship_to_district",
                schema: "sales",
                table: "orders");

            migrationBuilder.DropColumn(
                name: "ship_to_ibge",
                schema: "sales",
                table: "orders");

            migrationBuilder.DropColumn(
                name: "ship_to_name",
                schema: "sales",
                table: "orders");

            migrationBuilder.DropColumn(
                name: "ship_to_notes",
                schema: "sales",
                table: "orders");

            migrationBuilder.DropColumn(
                name: "ship_to_number",
                schema: "sales",
                table: "orders");

            migrationBuilder.DropColumn(
                name: "ship_to_state",
                schema: "sales",
                table: "orders");

            migrationBuilder.DropColumn(
                name: "ship_to_street",
                schema: "sales",
                table: "orders");

            migrationBuilder.DropColumn(
                name: "ship_to_zip",
                schema: "sales",
                table: "orders");

            migrationBuilder.DropColumn(
                name: "shipping_amount",
                schema: "sales",
                table: "orders");

            migrationBuilder.DropColumn(
                name: "sold_without_stock",
                schema: "sales",
                table: "orders");

            migrationBuilder.DropColumn(
                name: "stock_handling",
                schema: "sales",
                table: "orders");

            migrationBuilder.AddCheckConstraint(
                name: "ck_sales_totals",
                schema: "sales",
                table: "sales",
                sql: "subtotal >= 0 AND discount_total >= 0 AND service_fee >= 0 AND total >= 0");

            migrationBuilder.AddCheckConstraint(
                name: "ck_orders_totals",
                schema: "sales",
                table: "orders",
                sql: "subtotal >= 0 AND discount_total >= 0 AND order_discount >= 0 AND total >= 0");
        }
    }
}
