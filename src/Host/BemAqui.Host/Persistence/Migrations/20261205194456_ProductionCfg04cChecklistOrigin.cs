using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace BemAqui.Host.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class ProductionCfg04cChecklistOrigin : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<Guid>(
                name: "configuration_id",
                schema: "production",
                table: "production_order_checklist",
                type: "uuid",
                nullable: true);

            migrationBuilder.AddColumn<bool>(
                name: "differs_from_contract",
                schema: "production",
                table: "production_order_checklist",
                type: "boolean",
                nullable: false,
                defaultValue: false);

            migrationBuilder.AddColumn<string>(
                name: "origin",
                schema: "production",
                table: "production_order_checklist",
                type: "character varying(16)",
                maxLength: 16,
                nullable: false,
                defaultValue: "Routing");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropColumn(
                name: "configuration_id",
                schema: "production",
                table: "production_order_checklist");

            migrationBuilder.DropColumn(
                name: "differs_from_contract",
                schema: "production",
                table: "production_order_checklist");

            migrationBuilder.DropColumn(
                name: "origin",
                schema: "production",
                table: "production_order_checklist");
        }
    }
}
