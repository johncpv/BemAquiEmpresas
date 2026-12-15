using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace BemAqui.Host.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class KitCat09 : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<string>(
                name: "kit_components",
                schema: "sales",
                table: "sale_lines",
                type: "jsonb",
                nullable: true);

            migrationBuilder.AddColumn<bool>(
                name: "is_kit",
                schema: "catalog_products",
                table: "products",
                type: "boolean",
                nullable: false,
                defaultValue: false);

            migrationBuilder.AddColumn<bool>(
                name: "is_kit",
                schema: "inventory",
                table: "items",
                type: "boolean",
                nullable: false,
                defaultValue: false);

            migrationBuilder.CreateTable(
                name: "kit_components",
                schema: "catalog_products",
                columns: table => new
                {
                    id = table.Column<Guid>(type: "uuid", nullable: false),
                    product_id = table.Column<Guid>(type: "uuid", nullable: false),
                    item_id = table.Column<Guid>(type: "uuid", nullable: false),
                    quantity = table.Column<decimal>(type: "numeric(18,4)", precision: 18, scale: 4, nullable: false),
                    sort_order = table.Column<int>(type: "integer", nullable: false),
                    created_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_kit_components", x => x.id);
                    table.ForeignKey(
                        name: "fk_kit_components_products_product_id",
                        column: x => x.product_id,
                        principalSchema: "catalog_products",
                        principalTable: "products",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateIndex(
                name: "ix_kit_components_item_id",
                schema: "catalog_products",
                table: "kit_components",
                column: "item_id");

            migrationBuilder.CreateIndex(
                name: "ix_kit_components_product_item",
                schema: "catalog_products",
                table: "kit_components",
                columns: new[] { "product_id", "item_id" },
                unique: true);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "kit_components",
                schema: "catalog_products");

            migrationBuilder.DropColumn(
                name: "kit_components",
                schema: "sales",
                table: "sale_lines");

            migrationBuilder.DropColumn(
                name: "is_kit",
                schema: "catalog_products",
                table: "products");

            migrationBuilder.DropColumn(
                name: "is_kit",
                schema: "inventory",
                table: "items");
        }
    }
}
