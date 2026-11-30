using System;
using System.Collections.Generic;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace BemAqui.Host.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class PriceFloorPrc04Review : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<List<Guid>>(
                name: "price_floor_involved",
                schema: "commercial",
                table: "quotes",
                type: "uuid[]",
                nullable: false,
                defaultValueSql: "'{}'::uuid[]");

            migrationBuilder.AddColumn<DateTimeOffset>(
                name: "updated_at",
                schema: "commercial",
                table: "quotes",
                type: "timestamp with time zone",
                nullable: true);

            migrationBuilder.AddColumn<decimal>(
                name: "approved_net_price",
                schema: "sales",
                table: "order_lines",
                type: "numeric(18,6)",
                precision: 18,
                scale: 6,
                nullable: true);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropColumn(
                name: "price_floor_involved",
                schema: "commercial",
                table: "quotes");

            migrationBuilder.DropColumn(
                name: "updated_at",
                schema: "commercial",
                table: "quotes");

            migrationBuilder.DropColumn(
                name: "approved_net_price",
                schema: "sales",
                table: "order_lines");
        }
    }
}
