using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace BemAqui.Host.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class CostSheetsPrc02 : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.CreateTable(
                name: "cost_sheets",
                schema: "pricing",
                columns: table => new
                {
                    id = table.Column<Guid>(type: "uuid", nullable: false),
                    item_id = table.Column<Guid>(type: "uuid", nullable: false),
                    cost_basis = table.Column<string>(type: "character varying(16)", maxLength: 16, nullable: true),
                    pct = table.Column<decimal>(type: "numeric(9,4)", precision: 9, scale: 4, nullable: true),
                    tax_pct = table.Column<decimal>(type: "numeric(9,4)", precision: 9, scale: 4, nullable: true),
                    commission_pct = table.Column<decimal>(type: "numeric(9,4)", precision: 9, scale: 4, nullable: true),
                    expenses_pct = table.Column<decimal>(type: "numeric(9,4)", precision: 9, scale: 4, nullable: true),
                    min_margin_pct = table.Column<decimal>(type: "numeric(9,4)", precision: 9, scale: 4, nullable: true),
                    min_price = table.Column<decimal>(type: "numeric(18,2)", precision: 18, scale: 2, nullable: true),
                    revision = table.Column<int>(type: "integer", nullable: false),
                    created_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    updated_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    updated_by = table.Column<Guid>(type: "uuid", nullable: true),
                    xmin = table.Column<uint>(type: "xid", rowVersion: true, nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_cost_sheets", x => x.id);
                    table.CheckConstraint("ck_cost_sheets_min_price", "min_price IS NULL OR min_price >= 0");
                    table.CheckConstraint("ck_cost_sheets_percents", "(pct IS NULL OR pct BETWEEN 0 AND 1000) AND (tax_pct IS NULL OR tax_pct BETWEEN 0 AND 99.9999) AND (commission_pct IS NULL OR commission_pct BETWEEN 0 AND 99.9999) AND (expenses_pct IS NULL OR expenses_pct BETWEEN 0 AND 99.9999) AND (min_margin_pct IS NULL OR min_margin_pct BETWEEN 0 AND 99.9999)");
                    table.CheckConstraint("ck_cost_sheets_revision", "revision > 0");
                });

            migrationBuilder.CreateTable(
                name: "item_prices",
                schema: "pricing",
                columns: table => new
                {
                    id = table.Column<Guid>(type: "uuid", nullable: false),
                    item_id = table.Column<Guid>(type: "uuid", nullable: false),
                    reference_cost = table.Column<decimal>(type: "numeric(18,6)", precision: 18, scale: 6, nullable: true),
                    suggested_price = table.Column<decimal>(type: "numeric(18,2)", precision: 18, scale: 2, nullable: true),
                    minimum_price = table.Column<decimal>(type: "numeric(18,2)", precision: 18, scale: 2, nullable: true),
                    margin_pct = table.Column<decimal>(type: "numeric(9,4)", precision: 9, scale: 4, nullable: true),
                    sheet_revision = table.Column<int>(type: "integer", nullable: false),
                    calculated_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_item_prices", x => x.id);
                });

            migrationBuilder.CreateTable(
                name: "cost_sheet_lines",
                schema: "pricing",
                columns: table => new
                {
                    id = table.Column<Guid>(type: "uuid", nullable: false),
                    cost_sheet_id = table.Column<Guid>(type: "uuid", nullable: false),
                    sequence = table.Column<int>(type: "integer", nullable: false),
                    cost_type = table.Column<string>(type: "character varying(16)", maxLength: 16, nullable: false),
                    description = table.Column<string>(type: "character varying(200)", maxLength: 200, nullable: true),
                    item_id = table.Column<Guid>(type: "uuid", nullable: true),
                    work_center_id = table.Column<Guid>(type: "uuid", nullable: true),
                    position_id = table.Column<Guid>(type: "uuid", nullable: true),
                    party_id = table.Column<Guid>(type: "uuid", nullable: true),
                    quantity = table.Column<decimal>(type: "numeric(18,4)", precision: 18, scale: 4, nullable: false),
                    unit_cost = table.Column<decimal>(type: "numeric(18,6)", precision: 18, scale: 6, nullable: true),
                    unit_cost_fixed_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_cost_sheet_lines", x => x.id);
                    table.CheckConstraint("ck_cost_sheet_lines_quantity", "quantity > 0");
                    table.CheckConstraint("ck_cost_sheet_lines_unit_cost", "unit_cost IS NULL OR unit_cost >= 0");
                    table.ForeignKey(
                        name: "fk_cost_sheet_lines_cost_sheets_cost_sheet_id",
                        column: x => x.cost_sheet_id,
                        principalSchema: "pricing",
                        principalTable: "cost_sheets",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateIndex(
                name: "ix_cost_sheet_lines_item_id",
                schema: "pricing",
                table: "cost_sheet_lines",
                column: "item_id");

            migrationBuilder.CreateIndex(
                name: "ix_cost_sheet_lines_sheet_sequence",
                schema: "pricing",
                table: "cost_sheet_lines",
                columns: new[] { "cost_sheet_id", "sequence" });

            migrationBuilder.CreateIndex(
                name: "ix_cost_sheets_item_id",
                schema: "pricing",
                table: "cost_sheets",
                column: "item_id",
                unique: true);

            migrationBuilder.CreateIndex(
                name: "ix_item_prices_item_id",
                schema: "pricing",
                table: "item_prices",
                column: "item_id",
                unique: true);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "cost_sheet_lines",
                schema: "pricing");

            migrationBuilder.DropTable(
                name: "item_prices",
                schema: "pricing");

            migrationBuilder.DropTable(
                name: "cost_sheets",
                schema: "pricing");
        }
    }
}
