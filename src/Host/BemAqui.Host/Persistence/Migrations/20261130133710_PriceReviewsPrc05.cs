using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace BemAqui.Host.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class PriceReviewsPrc05 : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.CreateTable(
                name: "price_recalc_queue",
                schema: "pricing",
                columns: table => new
                {
                    item_id = table.Column<Guid>(type: "uuid", nullable: false),
                    requested_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_price_recalc_queue", x => x.item_id);
                });

            migrationBuilder.CreateTable(
                name: "price_recalc_schedule",
                schema: "pricing",
                columns: table => new
                {
                    id = table.Column<int>(type: "integer", nullable: false),
                    scheduled_for = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_price_recalc_schedule", x => x.id);
                    table.CheckConstraint("ck_price_recalc_schedule_singleton", "id = 1");
                });

            migrationBuilder.CreateTable(
                name: "price_reviews",
                schema: "pricing",
                columns: table => new
                {
                    id = table.Column<Guid>(type: "uuid", nullable: false),
                    item_id = table.Column<Guid>(type: "uuid", nullable: false),
                    reason = table.Column<string>(type: "character varying(24)", maxLength: 24, nullable: false),
                    status = table.Column<string>(type: "character varying(16)", maxLength: 16, nullable: false),
                    list_price = table.Column<decimal>(type: "numeric(18,2)", precision: 18, scale: 2, nullable: true),
                    previous_suggested_price = table.Column<decimal>(type: "numeric(18,2)", precision: 18, scale: 2, nullable: true),
                    suggested_price = table.Column<decimal>(type: "numeric(18,2)", precision: 18, scale: 2, nullable: true),
                    minimum_price = table.Column<decimal>(type: "numeric(18,2)", precision: 18, scale: 2, nullable: true),
                    reference_cost = table.Column<decimal>(type: "numeric(18,6)", precision: 18, scale: 6, nullable: true),
                    variable_pct = table.Column<decimal>(type: "numeric(9,4)", precision: 9, scale: 4, nullable: false),
                    applied_price = table.Column<decimal>(type: "numeric(18,2)", precision: 18, scale: 2, nullable: true),
                    opened_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    updated_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    decided_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                    decided_by = table.Column<Guid>(type: "uuid", nullable: true),
                    xmin = table.Column<uint>(type: "xid", rowVersion: true, nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_price_reviews", x => x.id);
                    table.CheckConstraint("ck_price_reviews_prices", "(list_price IS NULL OR list_price >= 0) AND (suggested_price IS NULL OR suggested_price >= 0) AND (minimum_price IS NULL OR minimum_price >= 0) AND (applied_price IS NULL OR applied_price > 0)");
                });

            migrationBuilder.CreateIndex(
                name: "ix_price_recalc_queue_requested_at",
                schema: "pricing",
                table: "price_recalc_queue",
                column: "requested_at");

            migrationBuilder.CreateIndex(
                name: "ix_price_reviews_status_reason",
                schema: "pricing",
                table: "price_reviews",
                columns: new[] { "status", "reason" });

            migrationBuilder.CreateIndex(
                name: "ux_price_reviews_item_open",
                schema: "pricing",
                table: "price_reviews",
                column: "item_id",
                unique: true,
                filter: "status = 'Open'");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "price_recalc_queue",
                schema: "pricing");

            migrationBuilder.DropTable(
                name: "price_recalc_schedule",
                schema: "pricing");

            migrationBuilder.DropTable(
                name: "price_reviews",
                schema: "pricing");
        }
    }
}
