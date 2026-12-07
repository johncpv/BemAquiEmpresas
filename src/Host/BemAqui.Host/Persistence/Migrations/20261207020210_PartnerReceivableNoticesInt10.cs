using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace BemAqui.Host.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class PartnerReceivableNoticesInt10 : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.CreateTable(
                name: "partner_receivable_overdue_notices",
                schema: "finance",
                columns: table => new
                {
                    id = table.Column<Guid>(type: "uuid", nullable: false),
                    partner_receivable_id = table.Column<Guid>(type: "uuid", nullable: false),
                    receivable_id = table.Column<Guid>(type: "uuid", nullable: false),
                    due_date = table.Column<DateOnly>(type: "date", nullable: false),
                    cycle = table.Column<int>(type: "integer", nullable: false),
                    created_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_partner_receivable_overdue_notices", x => x.id);
                });

            migrationBuilder.CreateIndex(
                name: "ix_outbound_webhook_events_feed",
                schema: "shared",
                table: "outbound_webhook_events",
                columns: new[] { "created_at", "id" },
                filter: "data IS NOT NULL");

            migrationBuilder.CreateIndex(
                name: "ix_partner_receivable_overdue_notices_receivable_id",
                schema: "finance",
                table: "partner_receivable_overdue_notices",
                column: "receivable_id");

            migrationBuilder.CreateIndex(
                name: "ux_partner_receivable_overdue_notices_cycle",
                schema: "finance",
                table: "partner_receivable_overdue_notices",
                columns: new[] { "partner_receivable_id", "due_date", "cycle" },
                unique: true);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "partner_receivable_overdue_notices",
                schema: "finance");

            migrationBuilder.DropIndex(
                name: "ix_outbound_webhook_events_feed",
                schema: "shared",
                table: "outbound_webhook_events");
        }
    }
}
