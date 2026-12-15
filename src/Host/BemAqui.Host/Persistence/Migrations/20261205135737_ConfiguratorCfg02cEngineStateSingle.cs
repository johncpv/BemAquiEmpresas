using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace BemAqui.Host.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class ConfiguratorCfg02cEngineStateSingle : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<bool>(
                name: "only_row",
                schema: "configurator",
                table: "engine_check_state",
                type: "boolean",
                nullable: false,
                defaultValue: true);

            migrationBuilder.CreateIndex(
                name: "ux_engine_check_state_single",
                schema: "configurator",
                table: "engine_check_state",
                column: "only_row",
                unique: true);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropIndex(
                name: "ux_engine_check_state_single",
                schema: "configurator",
                table: "engine_check_state");

            migrationBuilder.DropColumn(
                name: "only_row",
                schema: "configurator",
                table: "engine_check_state");
        }
    }
}
