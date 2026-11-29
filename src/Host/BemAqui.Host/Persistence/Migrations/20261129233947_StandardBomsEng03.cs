using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace BemAqui.Host.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class StandardBomsEng03 : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<bool>(
                name: "use_standard_bom",
                schema: "pricing",
                table: "cost_sheets",
                type: "boolean",
                nullable: false,
                defaultValue: false);

            migrationBuilder.AddColumn<Guid>(
                name: "copied_from_standard_bom_id",
                schema: "engineering",
                table: "boms",
                type: "uuid",
                nullable: true);

            migrationBuilder.CreateTable(
                name: "standard_boms",
                schema: "engineering",
                columns: table => new
                {
                    id = table.Column<Guid>(type: "uuid", nullable: false),
                    item_id = table.Column<Guid>(type: "uuid", nullable: false),
                    revision = table.Column<int>(type: "integer", nullable: false),
                    status = table.Column<string>(type: "character varying(16)", maxLength: 16, nullable: false),
                    released_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                    released_by = table.Column<Guid>(type: "uuid", nullable: true),
                    copied_from_bom_id = table.Column<Guid>(type: "uuid", nullable: true),
                    created_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    created_by = table.Column<Guid>(type: "uuid", nullable: true),
                    xmin = table.Column<uint>(type: "xid", rowVersion: true, nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_standard_boms", x => x.id);
                });

            migrationBuilder.CreateTable(
                name: "standard_bom_lines",
                schema: "engineering",
                columns: table => new
                {
                    id = table.Column<Guid>(type: "uuid", nullable: false),
                    standard_bom_id = table.Column<Guid>(type: "uuid", nullable: false),
                    sequence = table.Column<int>(type: "integer", nullable: false),
                    item_id = table.Column<Guid>(type: "uuid", nullable: false),
                    quantity = table.Column<decimal>(type: "numeric(18,4)", precision: 18, scale: 4, nullable: false),
                    unit_id = table.Column<Guid>(type: "uuid", nullable: false),
                    scrap_pct = table.Column<decimal>(type: "numeric(7,4)", precision: 7, scale: 4, nullable: false),
                    notes = table.Column<string>(type: "character varying(200)", maxLength: 200, nullable: true),
                    quantity_per_unit = table.Column<decimal>(type: "numeric(18,4)", precision: 18, scale: 4, nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_standard_bom_lines", x => x.id);
                    table.ForeignKey(
                        name: "fk_standard_bom_lines_standard_boms_standard_bom_id",
                        column: x => x.standard_bom_id,
                        principalSchema: "engineering",
                        principalTable: "standard_boms",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateIndex(
                name: "ix_standard_bom_lines_item_id",
                schema: "engineering",
                table: "standard_bom_lines",
                column: "item_id");

            migrationBuilder.CreateIndex(
                name: "ux_standard_bom_lines_item",
                schema: "engineering",
                table: "standard_bom_lines",
                columns: new[] { "standard_bom_id", "item_id" },
                unique: true);

            migrationBuilder.CreateIndex(
                name: "ux_standard_boms_draft",
                schema: "engineering",
                table: "standard_boms",
                column: "item_id",
                unique: true,
                filter: "status = 'Draft'");

            migrationBuilder.CreateIndex(
                name: "ux_standard_boms_item_revision",
                schema: "engineering",
                table: "standard_boms",
                columns: new[] { "item_id", "revision" },
                unique: true);

            migrationBuilder.CreateIndex(
                name: "ux_standard_boms_released",
                schema: "engineering",
                table: "standard_boms",
                column: "item_id",
                unique: true,
                filter: "status = 'Released'");

            // ENG-03: as mesmas regras da BOM da OS (ENG-02), no banco.
            migrationBuilder.Sql("""
                ALTER TABLE engineering.standard_boms ADD CONSTRAINT ck_standard_boms_status CHECK (status IN ('Draft', 'Released', 'Superseded'));
                ALTER TABLE engineering.standard_boms ADD CONSTRAINT ck_standard_boms_released CHECK (status = 'Draft' OR released_at IS NOT NULL);
                ALTER TABLE engineering.standard_boms ADD CONSTRAINT ck_standard_boms_revision CHECK (revision >= 0);
                ALTER TABLE engineering.standard_bom_lines ADD CONSTRAINT ck_standard_bom_lines_quantity CHECK (quantity > 0);
                ALTER TABLE engineering.standard_bom_lines ADD CONSTRAINT ck_standard_bom_lines_scrap_pct CHECK (scrap_pct >= 0 AND scrap_pct <= 100);
                ALTER TABLE engineering.standard_bom_lines ADD CONSTRAINT ck_standard_bom_lines_per_unit CHECK (quantity_per_unit >= 0);
                """);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "standard_bom_lines",
                schema: "engineering");

            migrationBuilder.DropTable(
                name: "standard_boms",
                schema: "engineering");

            migrationBuilder.DropColumn(
                name: "use_standard_bom",
                schema: "pricing",
                table: "cost_sheets");

            migrationBuilder.DropColumn(
                name: "copied_from_standard_bom_id",
                schema: "engineering",
                table: "boms");
        }
    }
}
