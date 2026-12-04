using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace BemAqui.Host.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class ConfiguratorCfg03d : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<string>(
                name: "configuration_spec",
                schema: "commercial",
                table: "quote_items",
                type: "jsonb",
                nullable: true);

            migrationBuilder.AddColumn<int>(
                name: "configuration_link_attempts",
                schema: "commercial",
                table: "project_items",
                type: "integer",
                nullable: false,
                defaultValue: 0);

            migrationBuilder.AddColumn<string>(
                name: "configuration_link_refusal",
                schema: "commercial",
                table: "project_items",
                type: "character varying(80)",
                maxLength: 80,
                nullable: true);

            migrationBuilder.AddColumn<DateTimeOffset>(
                name: "configuration_linked_at",
                schema: "commercial",
                table: "project_items",
                type: "timestamp with time zone",
                nullable: true);

            migrationBuilder.AddColumn<Guid>(
                name: "configuration_root_id",
                schema: "commercial",
                table: "project_items",
                type: "uuid",
                nullable: true);

            migrationBuilder.CreateIndex(
                name: "ix_project_items_configuration_pending",
                schema: "commercial",
                table: "project_items",
                column: "configuration_root_id",
                filter: "configuration_root_id IS NOT NULL AND configuration_linked_at IS NULL");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropIndex(
                name: "ix_project_items_configuration_pending",
                schema: "commercial",
                table: "project_items");

            migrationBuilder.DropColumn(
                name: "configuration_spec",
                schema: "commercial",
                table: "quote_items");

            migrationBuilder.DropColumn(
                name: "configuration_link_attempts",
                schema: "commercial",
                table: "project_items");

            migrationBuilder.DropColumn(
                name: "configuration_link_refusal",
                schema: "commercial",
                table: "project_items");

            migrationBuilder.DropColumn(
                name: "configuration_linked_at",
                schema: "commercial",
                table: "project_items");

            migrationBuilder.DropColumn(
                name: "configuration_root_id",
                schema: "commercial",
                table: "project_items");
        }
    }
}
