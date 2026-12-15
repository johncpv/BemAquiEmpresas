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
            migrationBuilder.DropCheckConstraint(
                name: "ck_sale_returns_total",
                schema: "sales",
                table: "sale_returns");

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

            migrationBuilder.AddColumn<decimal>(
                name: "restocked_cost",
                schema: "sales",
                table: "sale_return_lines",
                type: "numeric(18,2)",
                precision: 18,
                scale: 2,
                nullable: true);

            migrationBuilder.CreateIndex(
                name: "ix_sale_returns_sales_order_id",
                schema: "sales",
                table: "sale_returns",
                column: "sales_order_id",
                filter: "sales_order_id IS NOT NULL");

            migrationBuilder.CreateIndex(
                name: "ux_sale_returns_open_order_return",
                schema: "sales",
                table: "sale_returns",
                column: "sale_id",
                unique: true,
                filter: "status = 'Requested' AND origin = 'Order'");

            migrationBuilder.AddCheckConstraint(
                name: "ck_sale_returns_total",
                schema: "sales",
                table: "sale_returns",
                sql: "total > 0 OR (origin = 'Order' AND total >= 0)");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropIndex(
                name: "ix_sale_returns_sales_order_id",
                schema: "sales",
                table: "sale_returns");

            migrationBuilder.DropIndex(
                name: "ux_sale_returns_open_order_return",
                schema: "sales",
                table: "sale_returns");

            migrationBuilder.DropCheckConstraint(
                name: "ck_sale_returns_total",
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

            migrationBuilder.DropColumn(
                name: "restocked_cost",
                schema: "sales",
                table: "sale_return_lines");

            // Revisão B3: a devolução fora do caixa não tem loja, caixa nem aparelho; preenche os nulos antes de voltar a NOT NULL (nunca apaga a devolução).
            migrationBuilder.Sql("UPDATE sales.sale_returns SET store_id = '00000000-0000-0000-0000-000000000000' WHERE store_id IS NULL;");
            migrationBuilder.Sql("UPDATE sales.sale_returns SET register_id = '00000000-0000-0000-0000-000000000000' WHERE register_id IS NULL;");
            migrationBuilder.Sql("UPDATE sales.sale_returns SET device_id = '00000000-0000-0000-0000-000000000000' WHERE device_id IS NULL;");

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

            // A devolução fora do caixa de total zero (brinde) continua; a regra antiga vale só para as novas linhas.
            migrationBuilder.Sql("ALTER TABLE sales.sale_returns ADD CONSTRAINT ck_sale_returns_total CHECK (total > 0) NOT VALID;");
        }
    }
}
