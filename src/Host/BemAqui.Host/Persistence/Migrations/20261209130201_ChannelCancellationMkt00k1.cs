using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace BemAqui.Host.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class ChannelCancellationMkt00k1 : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<string>(
                name: "cancel_origin",
                schema: "marketplaces",
                table: "channel_orders",
                type: "character varying(16)",
                maxLength: 16,
                nullable: true);

            migrationBuilder.AddColumn<DateTimeOffset>(
                name: "cancelled_at",
                schema: "marketplaces",
                table: "channel_orders",
                type: "timestamp with time zone",
                nullable: true);

            migrationBuilder.CreateTable(
                name: "channel_order_incidents",
                schema: "marketplaces",
                columns: table => new
                {
                    id = table.Column<Guid>(type: "uuid", nullable: false),
                    channel_order_id = table.Column<Guid>(type: "uuid", nullable: false),
                    account_id = table.Column<Guid>(type: "uuid", nullable: false),
                    kind = table.Column<string>(type: "character varying(24)", maxLength: 24, nullable: false),
                    external_id = table.Column<string>(type: "character varying(40)", maxLength: 40, nullable: false),
                    status = table.Column<string>(type: "character varying(16)", maxLength: 16, nullable: false),
                    outcome = table.Column<string>(type: "character varying(80)", maxLength: 80, nullable: true),
                    amount = table.Column<decimal>(type: "numeric(18,2)", precision: 18, scale: 2, nullable: true),
                    opened_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    closed_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                    respond_by = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                    reason_code = table.Column<string>(type: "character varying(40)", maxLength: 40, nullable: true),
                    task = table.Column<string>(type: "character varying(24)", maxLength: 24, nullable: false),
                    task_done_by = table.Column<Guid>(type: "uuid", nullable: true),
                    task_done_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                    first_seen_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    updated_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    xmin = table.Column<uint>(type: "xid", rowVersion: true, nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_channel_order_incidents", x => x.id);
                    table.ForeignKey(
                        name: "fk_channel_order_incidents_channel_accounts_account_id",
                        column: x => x.account_id,
                        principalSchema: "marketplaces",
                        principalTable: "channel_accounts",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "fk_channel_order_incidents_channel_orders_channel_order_id",
                        column: x => x.channel_order_id,
                        principalSchema: "marketplaces",
                        principalTable: "channel_orders",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateIndex(
                name: "ix_channel_order_incidents_account_status",
                schema: "marketplaces",
                table: "channel_order_incidents",
                columns: new[] { "account_id", "status" });

            migrationBuilder.CreateIndex(
                name: "ix_channel_order_incidents_respond_by",
                schema: "marketplaces",
                table: "channel_order_incidents",
                column: "respond_by",
                filter: "status = 'Open' AND respond_by IS NOT NULL");

            migrationBuilder.CreateIndex(
                name: "ux_channel_order_incidents_order_kind_external",
                schema: "marketplaces",
                table: "channel_order_incidents",
                columns: new[] { "channel_order_id", "kind", "external_id" },
                unique: true);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "channel_order_incidents",
                schema: "marketplaces");

            migrationBuilder.DropColumn(
                name: "cancel_origin",
                schema: "marketplaces",
                table: "channel_orders");

            migrationBuilder.DropColumn(
                name: "cancelled_at",
                schema: "marketplaces",
                table: "channel_orders");
        }
    }
}
