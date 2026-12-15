using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace BemAqui.Host.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class ConfiguratorCfg04a : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<bool>(
                name: "commercial_changed",
                schema: "configurator",
                table: "configurations",
                type: "boolean",
                nullable: false,
                defaultValue: false);

            migrationBuilder.AddColumn<Guid>(
                name: "copied_from_configuration_id",
                schema: "engineering",
                table: "boms",
                type: "uuid",
                nullable: true);

            migrationBuilder.AddColumn<bool>(
                name: "from_configuration_override",
                schema: "engineering",
                table: "bom_lines",
                type: "boolean",
                nullable: false,
                defaultValue: false);

            migrationBuilder.CreateIndex(
                name: "ix_boms_copied_from_configuration_id",
                schema: "engineering",
                table: "boms",
                column: "copied_from_configuration_id",
                filter: "copied_from_configuration_id IS NOT NULL");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropIndex(
                name: "ix_boms_copied_from_configuration_id",
                schema: "engineering",
                table: "boms");

            migrationBuilder.DropColumn(
                name: "commercial_changed",
                schema: "configurator",
                table: "configurations");

            migrationBuilder.DropColumn(
                name: "copied_from_configuration_id",
                schema: "engineering",
                table: "boms");

            migrationBuilder.DropColumn(
                name: "from_configuration_override",
                schema: "engineering",
                table: "bom_lines");
        }
    }
}
