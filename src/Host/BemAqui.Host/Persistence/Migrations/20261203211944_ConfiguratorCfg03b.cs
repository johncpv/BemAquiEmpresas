using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace BemAqui.Host.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class ConfiguratorCfg03b : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<int>(
                name: "applied_configuration_revision",
                schema: "commercial",
                table: "quote_items",
                type: "integer",
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "applied_content_hash",
                schema: "commercial",
                table: "quote_items",
                type: "character varying(64)",
                maxLength: 64,
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "applied_result_hash",
                schema: "commercial",
                table: "quote_items",
                type: "character varying(64)",
                maxLength: 64,
                nullable: true);

            migrationBuilder.AddColumn<DateTimeOffset>(
                name: "configuration_changed_at",
                schema: "commercial",
                table: "quote_items",
                type: "timestamp with time zone",
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "configuration_number",
                schema: "commercial",
                table: "quote_items",
                type: "character varying(20)",
                maxLength: 20,
                nullable: true);

            migrationBuilder.AddColumn<Guid>(
                name: "configuration_root_id",
                schema: "commercial",
                table: "quote_items",
                type: "uuid",
                nullable: true);

            migrationBuilder.AddColumn<bool>(
                name: "configured_product_overridden",
                schema: "commercial",
                table: "quote_items",
                type: "boolean",
                nullable: false,
                defaultValue: false);

            migrationBuilder.AddColumn<string>(
                name: "origin",
                schema: "commercial",
                table: "quote_item_costs",
                type: "character varying(20)",
                maxLength: 20,
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "text_value",
                schema: "commercial",
                table: "parameters",
                type: "character varying(40)",
                maxLength: 40,
                nullable: true);

            migrationBuilder.CreateIndex(
                name: "ix_quote_items_configuration_root",
                schema: "commercial",
                table: "quote_items",
                column: "configuration_root_id",
                filter: "configuration_root_id IS NOT NULL");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropIndex(
                name: "ix_quote_items_configuration_root",
                schema: "commercial",
                table: "quote_items");

            migrationBuilder.DropColumn(
                name: "applied_configuration_revision",
                schema: "commercial",
                table: "quote_items");

            migrationBuilder.DropColumn(
                name: "applied_content_hash",
                schema: "commercial",
                table: "quote_items");

            migrationBuilder.DropColumn(
                name: "applied_result_hash",
                schema: "commercial",
                table: "quote_items");

            migrationBuilder.DropColumn(
                name: "configuration_changed_at",
                schema: "commercial",
                table: "quote_items");

            migrationBuilder.DropColumn(
                name: "configuration_number",
                schema: "commercial",
                table: "quote_items");

            migrationBuilder.DropColumn(
                name: "configuration_root_id",
                schema: "commercial",
                table: "quote_items");

            migrationBuilder.DropColumn(
                name: "configured_product_overridden",
                schema: "commercial",
                table: "quote_items");

            migrationBuilder.DropColumn(
                name: "origin",
                schema: "commercial",
                table: "quote_item_costs");

            migrationBuilder.DropColumn(
                name: "text_value",
                schema: "commercial",
                table: "parameters");
        }
    }
}
