using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace BemAqui.Host.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class ItemSupplyModeCfg05a : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<string>(
                name: "supply_mode",
                schema: "inventory",
                table: "items",
                type: "character varying(4)",
                maxLength: 4,
                nullable: false,
                defaultValue: "Buy");

            migrationBuilder.AddCheckConstraint(
                name: "ck_items_supply_mode",
                schema: "inventory",
                table: "items",
                sql: "supply_mode IN ('Buy', 'Make')");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropCheckConstraint(
                name: "ck_items_supply_mode",
                schema: "inventory",
                table: "items");

            migrationBuilder.DropColumn(
                name: "supply_mode",
                schema: "inventory",
                table: "items");
        }
    }
}
