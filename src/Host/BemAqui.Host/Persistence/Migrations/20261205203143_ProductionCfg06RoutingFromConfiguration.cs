using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace BemAqui.Host.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class ProductionCfg06RoutingFromConfiguration : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<string>(
                name: "routing_configuration_changes",
                schema: "production",
                table: "production_orders",
                type: "jsonb",
                nullable: true);

            migrationBuilder.AddColumn<int>(
                name: "routing_configuration_revision",
                schema: "production",
                table: "production_orders",
                type: "integer",
                nullable: true);

            migrationBuilder.AddColumn<Guid>(
                name: "routing_from_configuration_root_id",
                schema: "production",
                table: "production_orders",
                type: "uuid",
                nullable: true);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropColumn(
                name: "routing_configuration_changes",
                schema: "production",
                table: "production_orders");

            migrationBuilder.DropColumn(
                name: "routing_configuration_revision",
                schema: "production",
                table: "production_orders");

            migrationBuilder.DropColumn(
                name: "routing_from_configuration_root_id",
                schema: "production",
                table: "production_orders");
        }
    }
}
