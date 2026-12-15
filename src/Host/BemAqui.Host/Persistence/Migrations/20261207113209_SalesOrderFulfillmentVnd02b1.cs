using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace BemAqui.Host.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class SalesOrderFulfillmentVnd02b1 : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<DateTimeOffset>(
                name: "delivered_at",
                schema: "sales",
                table: "orders",
                type: "timestamp with time zone",
                nullable: true);

            migrationBuilder.AddColumn<DateTimeOffset>(
                name: "picked_at",
                schema: "sales",
                table: "orders",
                type: "timestamp with time zone",
                nullable: true);

            migrationBuilder.AddColumn<DateTimeOffset>(
                name: "shipped_at",
                schema: "sales",
                table: "orders",
                type: "timestamp with time zone",
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "shipped_without_invoice_reason",
                schema: "sales",
                table: "orders",
                type: "character varying(200)",
                maxLength: 200,
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "shipping_method",
                schema: "sales",
                table: "orders",
                type: "character varying(20)",
                maxLength: 20,
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "tracking_code",
                schema: "sales",
                table: "orders",
                type: "character varying(60)",
                maxLength: 60,
                nullable: true);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropColumn(
                name: "delivered_at",
                schema: "sales",
                table: "orders");

            migrationBuilder.DropColumn(
                name: "picked_at",
                schema: "sales",
                table: "orders");

            migrationBuilder.DropColumn(
                name: "shipped_at",
                schema: "sales",
                table: "orders");

            migrationBuilder.DropColumn(
                name: "shipped_without_invoice_reason",
                schema: "sales",
                table: "orders");

            migrationBuilder.DropColumn(
                name: "shipping_method",
                schema: "sales",
                table: "orders");

            migrationBuilder.DropColumn(
                name: "tracking_code",
                schema: "sales",
                table: "orders");
        }
    }
}
