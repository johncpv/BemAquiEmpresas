using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace BemAqui.Host.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class BrandsSaleDataCat10a : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<Guid>(
                name: "brand_id",
                schema: "catalog_products",
                table: "products",
                type: "uuid",
                nullable: true);

            migrationBuilder.AddColumn<bool>(
                name: "brand_none",
                schema: "catalog_products",
                table: "products",
                type: "boolean",
                nullable: false,
                defaultValue: false);

            migrationBuilder.AddColumn<short>(
                name: "manufacturing_days",
                schema: "catalog_products",
                table: "products",
                type: "smallint",
                nullable: true);

            migrationBuilder.AddColumn<decimal>(
                name: "package_height_cm",
                schema: "catalog_products",
                table: "products",
                type: "numeric(7,1)",
                precision: 7,
                scale: 1,
                nullable: true);

            migrationBuilder.AddColumn<decimal>(
                name: "package_length_cm",
                schema: "catalog_products",
                table: "products",
                type: "numeric(7,1)",
                precision: 7,
                scale: 1,
                nullable: true);

            migrationBuilder.AddColumn<int>(
                name: "package_weight_g",
                schema: "catalog_products",
                table: "products",
                type: "integer",
                nullable: true);

            migrationBuilder.AddColumn<decimal>(
                name: "package_width_cm",
                schema: "catalog_products",
                table: "products",
                type: "numeric(7,1)",
                precision: 7,
                scale: 1,
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "sale_description",
                schema: "catalog_products",
                table: "products",
                type: "text",
                nullable: true);

            migrationBuilder.CreateTable(
                name: "brands",
                schema: "catalog_products",
                columns: table => new
                {
                    id = table.Column<Guid>(type: "uuid", nullable: false),
                    name = table.Column<string>(type: "character varying(60)", maxLength: 60, nullable: false),
                    normalized_name = table.Column<string>(type: "character varying(60)", maxLength: 60, nullable: false),
                    is_active = table.Column<bool>(type: "boolean", nullable: false),
                    created_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    is_deleted = table.Column<bool>(type: "boolean", nullable: false),
                    deleted_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_brands", x => x.id);
                });

            migrationBuilder.CreateIndex(
                name: "ix_products_brand_id",
                schema: "catalog_products",
                table: "products",
                column: "brand_id",
                filter: "brand_id IS NOT NULL");

            migrationBuilder.AddCheckConstraint(
                name: "ck_products_sale_description_length",
                schema: "catalog_products",
                table: "products",
                sql: "char_length(sale_description) <= 5000");

            migrationBuilder.CreateIndex(
                name: "ix_brands_normalized_name",
                schema: "catalog_products",
                table: "brands",
                column: "normalized_name",
                unique: true,
                filter: "NOT is_deleted");

            migrationBuilder.AddForeignKey(
                name: "fk_products_brands_brand_id",
                schema: "catalog_products",
                table: "products",
                column: "brand_id",
                principalSchema: "catalog_products",
                principalTable: "brands",
                principalColumn: "id",
                onDelete: ReferentialAction.Restrict);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropForeignKey(
                name: "fk_products_brands_brand_id",
                schema: "catalog_products",
                table: "products");

            migrationBuilder.DropTable(
                name: "brands",
                schema: "catalog_products");

            migrationBuilder.DropIndex(
                name: "ix_products_brand_id",
                schema: "catalog_products",
                table: "products");

            migrationBuilder.DropCheckConstraint(
                name: "ck_products_sale_description_length",
                schema: "catalog_products",
                table: "products");

            migrationBuilder.DropColumn(
                name: "brand_id",
                schema: "catalog_products",
                table: "products");

            migrationBuilder.DropColumn(
                name: "brand_none",
                schema: "catalog_products",
                table: "products");

            migrationBuilder.DropColumn(
                name: "manufacturing_days",
                schema: "catalog_products",
                table: "products");

            migrationBuilder.DropColumn(
                name: "package_height_cm",
                schema: "catalog_products",
                table: "products");

            migrationBuilder.DropColumn(
                name: "package_length_cm",
                schema: "catalog_products",
                table: "products");

            migrationBuilder.DropColumn(
                name: "package_weight_g",
                schema: "catalog_products",
                table: "products");

            migrationBuilder.DropColumn(
                name: "package_width_cm",
                schema: "catalog_products",
                table: "products");

            migrationBuilder.DropColumn(
                name: "sale_description",
                schema: "catalog_products",
                table: "products");
        }
    }
}
