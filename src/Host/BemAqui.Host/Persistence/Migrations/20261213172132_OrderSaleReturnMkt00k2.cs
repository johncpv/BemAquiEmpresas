using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace BemAqui.Host.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class OrderSaleReturnMkt00k2 : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AlterColumn<Guid>(
                name: "store_id",
                schema: "sales",
                table: "sale_returns",
                type: "uuid",
                nullable: true,
                oldClrType: typeof(Guid),
                oldType: "uuid");

            migrationBuilder.AlterColumn<Guid>(
                name: "register_id",
                schema: "sales",
                table: "sale_returns",
                type: "uuid",
                nullable: true,
                oldClrType: typeof(Guid),
                oldType: "uuid");

            migrationBuilder.AlterColumn<Guid>(
                name: "device_id",
                schema: "sales",
                table: "sale_returns",
                type: "uuid",
                nullable: true,
                oldClrType: typeof(Guid),
                oldType: "uuid");

            migrationBuilder.AddColumn<string>(
                name: "effect_summary",
                schema: "sales",
                table: "sale_returns",
                type: "character varying(300)",
                maxLength: 300,
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "origin",
                schema: "sales",
                table: "sale_returns",
                type: "character varying(16)",
                maxLength: 16,
                nullable: false,
                defaultValue: "Register");

            migrationBuilder.AddColumn<Guid>(
                name: "sales_order_id",
                schema: "sales",
                table: "sale_returns",
                type: "uuid",
                nullable: true);

            migrationBuilder.AddColumn<Guid>(
                name: "stock_location_id",
                schema: "sales",
                table: "sale_returns",
                type: "uuid",
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "component_outcomes",
                schema: "sales",
                table: "sale_return_lines",
                type: "jsonb",
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "loss_reason",
                schema: "sales",
                table: "sale_return_lines",
                type: "character varying(16)",
                maxLength: 16,
                nullable: true);

            migrationBuilder.CreateIndex(
                name: "ix_sale_returns_sale_id1",
                schema: "sales",
                table: "sale_returns",
                column: "sale_id",
                unique: true,
                filter: "status = 'Requested' AND origin = 'Order'");

            migrationBuilder.CreateIndex(
                name: "ix_sale_returns_sales_order_id",
                schema: "sales",
                table: "sale_returns",
                column: "sales_order_id",
                filter: "sales_order_id IS NOT NULL");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropIndex(
                name: "ix_sale_returns_sale_id1",
                schema: "sales",
                table: "sale_returns");

            migrationBuilder.DropIndex(
                name: "ix_sale_returns_sales_order_id",
                schema: "sales",
                table: "sale_returns");

            migrationBuilder.DropColumn(
                name: "effect_summary",
                schema: "sales",
                table: "sale_returns");

            migrationBuilder.DropColumn(
                name: "origin",
                schema: "sales",
                table: "sale_returns");

            migrationBuilder.DropColumn(
                name: "sales_order_id",
                schema: "sales",
                table: "sale_returns");

            migrationBuilder.DropColumn(
                name: "stock_location_id",
                schema: "sales",
                table: "sale_returns");

            migrationBuilder.DropColumn(
                name: "component_outcomes",
                schema: "sales",
                table: "sale_return_lines");

            migrationBuilder.DropColumn(
                name: "loss_reason",
                schema: "sales",
                table: "sale_return_lines");

            migrationBuilder.AlterColumn<Guid>(
                name: "store_id",
                schema: "sales",
                table: "sale_returns",
                type: "uuid",
                nullable: false,
                defaultValue: new Guid("00000000-0000-0000-0000-000000000000"),
                oldClrType: typeof(Guid),
                oldType: "uuid",
                oldNullable: true);

            migrationBuilder.AlterColumn<Guid>(
                name: "register_id",
                schema: "sales",
                table: "sale_returns",
                type: "uuid",
                nullable: false,
                defaultValue: new Guid("00000000-0000-0000-0000-000000000000"),
                oldClrType: typeof(Guid),
                oldType: "uuid",
                oldNullable: true);

            migrationBuilder.AlterColumn<Guid>(
                name: "device_id",
                schema: "sales",
                table: "sale_returns",
                type: "uuid",
                nullable: false,
                defaultValue: new Guid("00000000-0000-0000-0000-000000000000"),
                oldClrType: typeof(Guid),
                oldType: "uuid",
                oldNullable: true);
        }
    }
}
