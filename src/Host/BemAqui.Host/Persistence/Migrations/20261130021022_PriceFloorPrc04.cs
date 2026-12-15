using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace BemAqui.Host.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class PriceFloorPrc04 : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<bool>(
                name: "below_minimum",
                schema: "commercial",
                table: "quotes",
                type: "boolean",
                nullable: false,
                defaultValue: false);

            migrationBuilder.AddColumn<DateTimeOffset>(
                name: "price_floor_approved_at",
                schema: "commercial",
                table: "quotes",
                type: "timestamp with time zone",
                nullable: true);

            migrationBuilder.AddColumn<Guid>(
                name: "price_floor_approved_by",
                schema: "commercial",
                table: "quotes",
                type: "uuid",
                nullable: true);

            migrationBuilder.AddColumn<DateTimeOffset>(
                name: "price_floor_requested_at",
                schema: "commercial",
                table: "quotes",
                type: "timestamp with time zone",
                nullable: true);

            migrationBuilder.AddColumn<Guid>(
                name: "price_floor_requested_by",
                schema: "commercial",
                table: "quotes",
                type: "uuid",
                nullable: true);

            migrationBuilder.AddColumn<bool>(
                name: "price_floor_self_approved",
                schema: "commercial",
                table: "quotes",
                type: "boolean",
                nullable: false,
                defaultValue: false);

            migrationBuilder.AddColumn<decimal>(
                name: "minimum_price",
                schema: "commercial",
                table: "quote_items",
                type: "numeric(18,2)",
                precision: 18,
                scale: 2,
                nullable: true);

            migrationBuilder.AddColumn<bool>(
                name: "below_minimum",
                schema: "sales",
                table: "orders",
                type: "boolean",
                nullable: false,
                defaultValue: false);

            migrationBuilder.AddColumn<DateTimeOffset>(
                name: "price_floor_approved_at",
                schema: "sales",
                table: "orders",
                type: "timestamp with time zone",
                nullable: true);

            migrationBuilder.AddColumn<Guid>(
                name: "price_floor_approved_by",
                schema: "sales",
                table: "orders",
                type: "uuid",
                nullable: true);

            migrationBuilder.AddColumn<DateTimeOffset>(
                name: "price_floor_requested_at",
                schema: "sales",
                table: "orders",
                type: "timestamp with time zone",
                nullable: true);

            migrationBuilder.AddColumn<Guid>(
                name: "price_floor_requested_by",
                schema: "sales",
                table: "orders",
                type: "uuid",
                nullable: true);

            migrationBuilder.AddColumn<bool>(
                name: "price_floor_self_approved",
                schema: "sales",
                table: "orders",
                type: "boolean",
                nullable: false,
                defaultValue: false);

            migrationBuilder.AddColumn<decimal>(
                name: "minimum_price",
                schema: "sales",
                table: "order_lines",
                type: "numeric(18,2)",
                precision: 18,
                scale: 2,
                nullable: true);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropColumn(
                name: "below_minimum",
                schema: "commercial",
                table: "quotes");

            migrationBuilder.DropColumn(
                name: "price_floor_approved_at",
                schema: "commercial",
                table: "quotes");

            migrationBuilder.DropColumn(
                name: "price_floor_approved_by",
                schema: "commercial",
                table: "quotes");

            migrationBuilder.DropColumn(
                name: "price_floor_requested_at",
                schema: "commercial",
                table: "quotes");

            migrationBuilder.DropColumn(
                name: "price_floor_requested_by",
                schema: "commercial",
                table: "quotes");

            migrationBuilder.DropColumn(
                name: "price_floor_self_approved",
                schema: "commercial",
                table: "quotes");

            migrationBuilder.DropColumn(
                name: "minimum_price",
                schema: "commercial",
                table: "quote_items");

            migrationBuilder.DropColumn(
                name: "below_minimum",
                schema: "sales",
                table: "orders");

            migrationBuilder.DropColumn(
                name: "price_floor_approved_at",
                schema: "sales",
                table: "orders");

            migrationBuilder.DropColumn(
                name: "price_floor_approved_by",
                schema: "sales",
                table: "orders");

            migrationBuilder.DropColumn(
                name: "price_floor_requested_at",
                schema: "sales",
                table: "orders");

            migrationBuilder.DropColumn(
                name: "price_floor_requested_by",
                schema: "sales",
                table: "orders");

            migrationBuilder.DropColumn(
                name: "price_floor_self_approved",
                schema: "sales",
                table: "orders");

            migrationBuilder.DropColumn(
                name: "minimum_price",
                schema: "sales",
                table: "order_lines");
        }
    }
}
