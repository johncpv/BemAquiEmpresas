using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace BemAqui.Host.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class PublishedStockSendMkt00g2 : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<DateTimeOffset>(
                name: "stock_approved_at",
                schema: "marketplaces",
                table: "published_states",
                type: "timestamp with time zone",
                nullable: true);

            migrationBuilder.AddColumn<Guid>(
                name: "stock_approved_by",
                schema: "marketplaces",
                table: "published_states",
                type: "uuid",
                nullable: true);

            migrationBuilder.AddColumn<DateTimeOffset>(
                name: "stock_fixed_at",
                schema: "marketplaces",
                table: "published_states",
                type: "timestamp with time zone",
                nullable: true);

            migrationBuilder.AddColumn<decimal>(
                name: "stock_fixed_from",
                schema: "marketplaces",
                table: "published_states",
                type: "numeric(18,4)",
                precision: 18,
                scale: 4,
                nullable: true);

            migrationBuilder.AddColumn<decimal>(
                name: "stock_fixed_to",
                schema: "marketplaces",
                table: "published_states",
                type: "numeric(18,4)",
                precision: 18,
                scale: 4,
                nullable: true);

            migrationBuilder.AddColumn<DateTimeOffset>(
                name: "stock_held_at",
                schema: "marketplaces",
                table: "published_states",
                type: "timestamp with time zone",
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "stock_held_cause",
                schema: "marketplaces",
                table: "published_states",
                type: "character varying(16)",
                maxLength: 16,
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "stock_message",
                schema: "marketplaces",
                table: "published_states",
                type: "character varying(300)",
                maxLength: 300,
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "stock_rejected_hash",
                schema: "marketplaces",
                table: "published_states",
                type: "character varying(128)",
                maxLength: 128,
                nullable: true);

            migrationBuilder.AddColumn<int>(
                name: "publish_batch_limit",
                schema: "marketplaces",
                table: "channel_accounts",
                type: "integer",
                nullable: false,
                defaultValue: 50);

            migrationBuilder.AddColumn<decimal>(
                name: "stock_rise_limit_factor",
                schema: "marketplaces",
                table: "channel_accounts",
                type: "numeric(6,2)",
                precision: 6,
                scale: 2,
                nullable: false,
                defaultValue: 2m);

            migrationBuilder.AddColumn<int>(
                name: "stock_rise_limit_units",
                schema: "marketplaces",
                table: "channel_accounts",
                type: "integer",
                nullable: false,
                defaultValue: 50);

            migrationBuilder.CreateTable(
                name: "link_stock_items",
                schema: "marketplaces",
                columns: table => new
                {
                    link_id = table.Column<Guid>(type: "uuid", nullable: false),
                    item_id = table.Column<Guid>(type: "uuid", nullable: false),
                    account_id = table.Column<Guid>(type: "uuid", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_link_stock_items", x => new { x.link_id, x.item_id });
                    table.ForeignKey(
                        name: "fk_link_stock_items_channel_accounts_account_id",
                        column: x => x.account_id,
                        principalSchema: "marketplaces",
                        principalTable: "channel_accounts",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "fk_link_stock_items_listing_links_link_id",
                        column: x => x.link_id,
                        principalSchema: "marketplaces",
                        principalTable: "listing_links",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateTable(
                name: "stock_send_logs",
                schema: "marketplaces",
                columns: table => new
                {
                    id = table.Column<Guid>(type: "uuid", nullable: false),
                    account_id = table.Column<Guid>(type: "uuid", nullable: false),
                    link_id = table.Column<Guid>(type: "uuid", nullable: false),
                    at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    outcome = table.Column<string>(type: "character varying(16)", maxLength: 16, nullable: false),
                    cause = table.Column<string>(type: "character varying(16)", maxLength: 16, nullable: false),
                    from_quantity = table.Column<decimal>(type: "numeric(18,4)", precision: 18, scale: 4, nullable: true),
                    to_quantity = table.Column<decimal>(type: "numeric(18,4)", precision: 18, scale: 4, nullable: true),
                    user_id = table.Column<Guid>(type: "uuid", nullable: true),
                    latency_ms = table.Column<int>(type: "integer", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_stock_send_logs", x => x.id);
                    table.ForeignKey(
                        name: "fk_stock_send_logs_channel_accounts_account_id",
                        column: x => x.account_id,
                        principalSchema: "marketplaces",
                        principalTable: "channel_accounts",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateIndex(
                name: "ix_published_states_held",
                schema: "marketplaces",
                table: "published_states",
                column: "stock_status",
                filter: "stock_status = 'Held'");

            migrationBuilder.CreateIndex(
                name: "ix_link_stock_items_account",
                schema: "marketplaces",
                table: "link_stock_items",
                column: "account_id");

            migrationBuilder.CreateIndex(
                name: "ix_link_stock_items_item",
                schema: "marketplaces",
                table: "link_stock_items",
                column: "item_id");

            migrationBuilder.CreateIndex(
                name: "ix_stock_send_logs_account_at",
                schema: "marketplaces",
                table: "stock_send_logs",
                columns: new[] { "account_id", "at" });

            migrationBuilder.CreateIndex(
                name: "ix_stock_send_logs_link_at",
                schema: "marketplaces",
                table: "stock_send_logs",
                columns: new[] { "link_id", "at" });
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "link_stock_items",
                schema: "marketplaces");

            migrationBuilder.DropTable(
                name: "stock_send_logs",
                schema: "marketplaces");

            migrationBuilder.DropIndex(
                name: "ix_published_states_held",
                schema: "marketplaces",
                table: "published_states");

            migrationBuilder.DropColumn(
                name: "stock_approved_at",
                schema: "marketplaces",
                table: "published_states");

            migrationBuilder.DropColumn(
                name: "stock_approved_by",
                schema: "marketplaces",
                table: "published_states");

            migrationBuilder.DropColumn(
                name: "stock_fixed_at",
                schema: "marketplaces",
                table: "published_states");

            migrationBuilder.DropColumn(
                name: "stock_fixed_from",
                schema: "marketplaces",
                table: "published_states");

            migrationBuilder.DropColumn(
                name: "stock_fixed_to",
                schema: "marketplaces",
                table: "published_states");

            migrationBuilder.DropColumn(
                name: "stock_held_at",
                schema: "marketplaces",
                table: "published_states");

            migrationBuilder.DropColumn(
                name: "stock_held_cause",
                schema: "marketplaces",
                table: "published_states");

            migrationBuilder.DropColumn(
                name: "stock_message",
                schema: "marketplaces",
                table: "published_states");

            migrationBuilder.DropColumn(
                name: "stock_rejected_hash",
                schema: "marketplaces",
                table: "published_states");

            migrationBuilder.DropColumn(
                name: "publish_batch_limit",
                schema: "marketplaces",
                table: "channel_accounts");

            migrationBuilder.DropColumn(
                name: "stock_rise_limit_factor",
                schema: "marketplaces",
                table: "channel_accounts");

            migrationBuilder.DropColumn(
                name: "stock_rise_limit_units",
                schema: "marketplaces",
                table: "channel_accounts");
        }
    }
}
