using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace BemAqui.Host.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class ExternallyPaidOrdersMkt00i1 : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<bool>(
                name: "below_minimum_external",
                schema: "sales",
                table: "orders",
                type: "boolean",
                nullable: false,
                defaultValue: false);

            migrationBuilder.AddColumn<Guid>(
                name: "external_account_ref",
                schema: "sales",
                table: "orders",
                type: "uuid",
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "external_number",
                schema: "sales",
                table: "orders",
                type: "character varying(40)",
                maxLength: 40,
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "external_source",
                schema: "sales",
                table: "orders",
                type: "character varying(40)",
                maxLength: 40,
                nullable: true);

            migrationBuilder.AddColumn<bool>(
                name: "paid_externally",
                schema: "sales",
                table: "orders",
                type: "boolean",
                nullable: false,
                defaultValue: false);

            migrationBuilder.AddColumn<string>(
                name: "sale_channel",
                schema: "sales",
                table: "orders",
                type: "character varying(16)",
                maxLength: 16,
                nullable: true);

            migrationBuilder.AddColumn<decimal>(
                name: "list_price",
                schema: "sales",
                table: "order_lines",
                type: "numeric(18,2)",
                precision: 18,
                scale: 2,
                nullable: true);

            migrationBuilder.CreateIndex(
                name: "ix_orders_external_account_ref",
                schema: "sales",
                table: "orders",
                column: "external_account_ref",
                filter: "external_account_ref IS NOT NULL");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropIndex(
                name: "ix_orders_external_account_ref",
                schema: "sales",
                table: "orders");

            migrationBuilder.DropColumn(
                name: "below_minimum_external",
                schema: "sales",
                table: "orders");

            migrationBuilder.DropColumn(
                name: "external_account_ref",
                schema: "sales",
                table: "orders");

            migrationBuilder.DropColumn(
                name: "external_number",
                schema: "sales",
                table: "orders");

            migrationBuilder.DropColumn(
                name: "external_source",
                schema: "sales",
                table: "orders");

            migrationBuilder.DropColumn(
                name: "paid_externally",
                schema: "sales",
                table: "orders");

            migrationBuilder.DropColumn(
                name: "sale_channel",
                schema: "sales",
                table: "orders");

            migrationBuilder.DropColumn(
                name: "list_price",
                schema: "sales",
                table: "order_lines");
        }
    }
}
