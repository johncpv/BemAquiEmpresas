using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace BemAqui.Host.Persistence.Migrations
{
    /// <summary>PRC-03: origem do preço e da composição, despesas % no item do orçamento e origem do custo na linha. Só colunas anuláveis (aditiva).</summary>
    public partial class QuotePricingPrc03 : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<decimal>(
                name: "commission_pct",
                schema: "commercial",
                table: "quote_items",
                type: "numeric(7,4)",
                precision: 7,
                scale: 4,
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "cost_origin",
                schema: "commercial",
                table: "quote_items",
                type: "character varying(12)",
                maxLength: 12,
                nullable: true);

            migrationBuilder.AddColumn<int>(
                name: "cost_sheet_revision",
                schema: "commercial",
                table: "quote_items",
                type: "integer",
                nullable: true);

            migrationBuilder.AddColumn<decimal>(
                name: "expenses_pct",
                schema: "commercial",
                table: "quote_items",
                type: "numeric(7,4)",
                precision: 7,
                scale: 4,
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "price_source",
                schema: "commercial",
                table: "quote_items",
                type: "character varying(12)",
                maxLength: 12,
                nullable: true);

            migrationBuilder.AddColumn<decimal>(
                name: "tax_pct",
                schema: "commercial",
                table: "quote_items",
                type: "numeric(7,4)",
                precision: 7,
                scale: 4,
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "cost_source",
                schema: "commercial",
                table: "quote_item_costs",
                type: "character varying(16)",
                maxLength: 16,
                nullable: true);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropColumn(name: "commission_pct", schema: "commercial", table: "quote_items");
            migrationBuilder.DropColumn(name: "cost_origin", schema: "commercial", table: "quote_items");
            migrationBuilder.DropColumn(name: "cost_sheet_revision", schema: "commercial", table: "quote_items");
            migrationBuilder.DropColumn(name: "expenses_pct", schema: "commercial", table: "quote_items");
            migrationBuilder.DropColumn(name: "price_source", schema: "commercial", table: "quote_items");
            migrationBuilder.DropColumn(name: "tax_pct", schema: "commercial", table: "quote_items");
            migrationBuilder.DropColumn(name: "cost_source", schema: "commercial", table: "quote_item_costs");
        }
    }
}
