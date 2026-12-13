using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace BemAqui.Host.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class PriceBreakerMemoryMkt00h2 : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<decimal>(
                name: "price_peak",
                schema: "marketplaces",
                table: "published_states",
                type: "numeric(18,2)",
                precision: 18,
                scale: 2,
                nullable: true);

            migrationBuilder.AddColumn<DateTimeOffset>(
                name: "price_peak_at",
                schema: "marketplaces",
                table: "published_states",
                type: "timestamp with time zone",
                nullable: true);

            migrationBuilder.AddColumn<DateTimeOffset>(
                name: "price_drop_window_start",
                schema: "marketplaces",
                table: "channel_throttle",
                type: "timestamp with time zone",
                nullable: true);

            migrationBuilder.AddColumn<int>(
                name: "price_drops_in_window",
                schema: "marketplaces",
                table: "channel_throttle",
                type: "integer",
                nullable: false,
                defaultValue: 0);

            migrationBuilder.AddColumn<int>(
                name: "price_drops_prev_window",
                schema: "marketplaces",
                table: "channel_throttle",
                type: "integer",
                nullable: false,
                defaultValue: 0);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropColumn(
                name: "price_peak",
                schema: "marketplaces",
                table: "published_states");

            migrationBuilder.DropColumn(
                name: "price_peak_at",
                schema: "marketplaces",
                table: "published_states");

            migrationBuilder.DropColumn(
                name: "price_drop_window_start",
                schema: "marketplaces",
                table: "channel_throttle");

            migrationBuilder.DropColumn(
                name: "price_drops_in_window",
                schema: "marketplaces",
                table: "channel_throttle");

            migrationBuilder.DropColumn(
                name: "price_drops_prev_window",
                schema: "marketplaces",
                table: "channel_throttle");
        }
    }
}
