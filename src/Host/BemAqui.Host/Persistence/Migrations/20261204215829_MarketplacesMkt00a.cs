using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace BemAqui.Host.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class MarketplacesMkt00a : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.EnsureSchema(
                name: "marketplaces");

            migrationBuilder.CreateTable(
                name: "channel_accounts",
                schema: "marketplaces",
                columns: table => new
                {
                    id = table.Column<Guid>(type: "uuid", nullable: false),
                    channel = table.Column<string>(type: "character varying(32)", maxLength: 32, nullable: false),
                    seller_id = table.Column<string>(type: "character varying(40)", maxLength: 40, nullable: false),
                    nickname = table.Column<string>(type: "character varying(80)", maxLength: 80, nullable: false),
                    label = table.Column<string>(type: "character varying(80)", maxLength: 80, nullable: true),
                    status = table.Column<string>(type: "character varying(16)", maxLength: 16, nullable: false),
                    status_reason = table.Column<string>(type: "character varying(200)", maxLength: 200, nullable: true),
                    import_orders_enabled = table.Column<bool>(type: "boolean", nullable: false),
                    import_orders_enabled_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                    import_orders_enabled_by = table.Column<Guid>(type: "uuid", nullable: true),
                    publish_stock_enabled = table.Column<bool>(type: "boolean", nullable: false),
                    publish_stock_enabled_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                    publish_stock_enabled_by = table.Column<Guid>(type: "uuid", nullable: true),
                    publish_price_enabled = table.Column<bool>(type: "boolean", nullable: false),
                    publish_price_enabled_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                    publish_price_enabled_by = table.Column<Guid>(type: "uuid", nullable: true),
                    store_id = table.Column<Guid>(type: "uuid", nullable: true),
                    stock_location_id = table.Column<Guid>(type: "uuid", nullable: true),
                    connected_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    connected_by = table.Column<Guid>(type: "uuid", nullable: true),
                    paused_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                    paused_by = table.Column<Guid>(type: "uuid", nullable: true),
                    disconnected_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                    disconnected_by = table.Column<Guid>(type: "uuid", nullable: true),
                    created_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    xmin = table.Column<uint>(type: "xid", rowVersion: true, nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_channel_accounts", x => x.id);
                    table.CheckConstraint("ck_channel_accounts_stock_needs_orders", "NOT publish_stock_enabled OR import_orders_enabled");
                });

            migrationBuilder.CreateTable(
                name: "sync_cursors",
                schema: "marketplaces",
                columns: table => new
                {
                    id = table.Column<Guid>(type: "uuid", nullable: false),
                    account_id = table.Column<Guid>(type: "uuid", nullable: false),
                    kind = table.Column<string>(type: "character varying(40)", maxLength: 40, nullable: false),
                    cursor = table.Column<string>(type: "character varying(400)", maxLength: 400, nullable: true),
                    last_run_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_sync_cursors", x => x.id);
                    table.ForeignKey(
                        name: "fk_sync_cursors_channel_accounts_account_id",
                        column: x => x.account_id,
                        principalSchema: "marketplaces",
                        principalTable: "channel_accounts",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateIndex(
                name: "ux_channel_accounts_seller",
                schema: "marketplaces",
                table: "channel_accounts",
                columns: new[] { "channel", "seller_id" },
                unique: true,
                filter: "status <> 'Disconnected'");

            migrationBuilder.CreateIndex(
                name: "ux_sync_cursors_account_kind",
                schema: "marketplaces",
                table: "sync_cursors",
                columns: new[] { "account_id", "kind" },
                unique: true);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "sync_cursors",
                schema: "marketplaces");

            migrationBuilder.DropTable(
                name: "channel_accounts",
                schema: "marketplaces");
        }
    }
}
