using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace BemAqui.Host.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class PriceListsCat03a : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<Guid>(
                name: "price_list_id",
                schema: "commercial",
                table: "quote_items",
                type: "uuid",
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "price_list_name",
                schema: "commercial",
                table: "quote_items",
                type: "character varying(80)",
                maxLength: 80,
                nullable: true);

            migrationBuilder.AddColumn<long>(
                name: "price_list_version",
                schema: "commercial",
                table: "quote_items",
                type: "bigint",
                nullable: true);

            migrationBuilder.AddColumn<decimal>(
                name: "adjust_amount",
                schema: "catalog_products",
                table: "price_lists",
                type: "numeric(18,2)",
                precision: 18,
                scale: 2,
                nullable: true);

            migrationBuilder.AddColumn<decimal>(
                name: "adjust_pct",
                schema: "catalog_products",
                table: "price_lists",
                type: "numeric(9,4)",
                precision: 9,
                scale: 4,
                nullable: true);

            migrationBuilder.AddColumn<bool>(
                name: "all_channels",
                schema: "catalog_products",
                table: "price_lists",
                type: "boolean",
                nullable: false,
                defaultValue: false);

            migrationBuilder.AddColumn<Guid>(
                name: "app_id",
                schema: "catalog_products",
                table: "price_lists",
                type: "uuid",
                nullable: true);

            migrationBuilder.AddColumn<Guid>(
                name: "base_list_id",
                schema: "catalog_products",
                table: "price_lists",
                type: "uuid",
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "kind",
                schema: "catalog_products",
                table: "price_lists",
                type: "character varying(20)",
                maxLength: 20,
                nullable: false,
                defaultValue: "Channel");

            migrationBuilder.AddColumn<decimal>(
                name: "margin_pct",
                schema: "catalog_products",
                table: "price_lists",
                type: "numeric(9,4)",
                precision: 9,
                scale: 4,
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "rounding",
                schema: "catalog_products",
                table: "price_lists",
                type: "character varying(10)",
                maxLength: 10,
                nullable: false,
                defaultValue: "Cent");

            migrationBuilder.AddColumn<string>(
                name: "rule_kind",
                schema: "catalog_products",
                table: "price_lists",
                type: "character varying(20)",
                maxLength: 20,
                nullable: false,
                defaultValue: "Fixed");

            migrationBuilder.AddColumn<bool>(
                name: "is_exception",
                schema: "catalog_products",
                table: "price_list_items",
                type: "boolean",
                nullable: false,
                defaultValue: false);

            migrationBuilder.AddColumn<Guid>(
                name: "price_list_id",
                schema: "sales",
                table: "order_lines",
                type: "uuid",
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "price_list_name",
                schema: "sales",
                table: "order_lines",
                type: "character varying(80)",
                maxLength: 80,
                nullable: true);

            // CAT-03a: a "Balcão" (padrão) que já existe vira o tipo Default; regra fixa e centavo pelos padrões acima.
            migrationBuilder.Sql("UPDATE catalog_products.price_lists SET kind = 'Default' WHERE is_default;");

            migrationBuilder.CreateTable(
                name: "customer_price_lists",
                schema: "catalog_products",
                columns: table => new
                {
                    id = table.Column<Guid>(type: "uuid", nullable: false),
                    party_id = table.Column<Guid>(type: "uuid", nullable: false),
                    price_list_id = table.Column<Guid>(type: "uuid", nullable: false),
                    created_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    created_by = table.Column<Guid>(type: "uuid", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_customer_price_lists", x => x.id);
                    table.ForeignKey(
                        name: "fk_customer_price_lists_price_lists_price_list_id",
                        column: x => x.price_list_id,
                        principalSchema: "catalog_products",
                        principalTable: "price_lists",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateIndex(
                name: "ix_price_lists_base_list_id",
                schema: "catalog_products",
                table: "price_lists",
                column: "base_list_id");

            migrationBuilder.CreateIndex(
                name: "ix_customer_price_lists_party_id",
                schema: "catalog_products",
                table: "customer_price_lists",
                column: "party_id",
                unique: true);

            migrationBuilder.CreateIndex(
                name: "ix_customer_price_lists_price_list_id",
                schema: "catalog_products",
                table: "customer_price_lists",
                column: "price_list_id");

            migrationBuilder.AddForeignKey(
                name: "fk_price_lists_price_lists_base_list_id",
                schema: "catalog_products",
                table: "price_lists",
                column: "base_list_id",
                principalSchema: "catalog_products",
                principalTable: "price_lists",
                principalColumn: "id",
                onDelete: ReferentialAction.Restrict);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropForeignKey(
                name: "fk_price_lists_price_lists_base_list_id",
                schema: "catalog_products",
                table: "price_lists");

            migrationBuilder.DropTable(
                name: "customer_price_lists",
                schema: "catalog_products");

            migrationBuilder.DropIndex(
                name: "ix_price_lists_base_list_id",
                schema: "catalog_products",
                table: "price_lists");

            migrationBuilder.DropColumn(
                name: "price_list_id",
                schema: "commercial",
                table: "quote_items");

            migrationBuilder.DropColumn(
                name: "price_list_name",
                schema: "commercial",
                table: "quote_items");

            migrationBuilder.DropColumn(
                name: "price_list_version",
                schema: "commercial",
                table: "quote_items");

            migrationBuilder.DropColumn(
                name: "adjust_amount",
                schema: "catalog_products",
                table: "price_lists");

            migrationBuilder.DropColumn(
                name: "adjust_pct",
                schema: "catalog_products",
                table: "price_lists");

            migrationBuilder.DropColumn(
                name: "all_channels",
                schema: "catalog_products",
                table: "price_lists");

            migrationBuilder.DropColumn(
                name: "app_id",
                schema: "catalog_products",
                table: "price_lists");

            migrationBuilder.DropColumn(
                name: "base_list_id",
                schema: "catalog_products",
                table: "price_lists");

            migrationBuilder.DropColumn(
                name: "kind",
                schema: "catalog_products",
                table: "price_lists");

            migrationBuilder.DropColumn(
                name: "margin_pct",
                schema: "catalog_products",
                table: "price_lists");

            migrationBuilder.DropColumn(
                name: "rounding",
                schema: "catalog_products",
                table: "price_lists");

            migrationBuilder.DropColumn(
                name: "rule_kind",
                schema: "catalog_products",
                table: "price_lists");

            migrationBuilder.DropColumn(
                name: "is_exception",
                schema: "catalog_products",
                table: "price_list_items");

            migrationBuilder.DropColumn(
                name: "price_list_id",
                schema: "sales",
                table: "order_lines");

            migrationBuilder.DropColumn(
                name: "price_list_name",
                schema: "sales",
                table: "order_lines");
        }
    }
}
