using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace BemAqui.Host.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class PublishedStockMkt00g1 : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<bool>(
                name: "publish_stock",
                schema: "marketplaces",
                table: "listing_links",
                type: "boolean",
                nullable: false,
                defaultValue: true);

            migrationBuilder.AddColumn<string>(
                name: "publish_stock_off_reason",
                schema: "marketplaces",
                table: "listing_links",
                type: "character varying(120)",
                maxLength: 120,
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "other_system_updates_stock",
                schema: "marketplaces",
                table: "channel_accounts",
                type: "character varying(16)",
                maxLength: 16,
                nullable: true);

            migrationBuilder.AddColumn<decimal>(
                name: "safety_stock_units",
                schema: "marketplaces",
                table: "channel_accounts",
                type: "numeric(18,4)",
                precision: 18,
                scale: 4,
                nullable: false,
                defaultValue: 0m);

            migrationBuilder.AddColumn<DateTimeOffset>(
                name: "stock_approval_requested_at",
                schema: "marketplaces",
                table: "channel_accounts",
                type: "timestamp with time zone",
                nullable: true);

            migrationBuilder.AddColumn<Guid>(
                name: "stock_approval_requested_by",
                schema: "marketplaces",
                table: "channel_accounts",
                type: "uuid",
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "stock_approval_zero_decision",
                schema: "marketplaces",
                table: "channel_accounts",
                type: "character varying(8)",
                maxLength: 8,
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "stock_approval_zero_key",
                schema: "marketplaces",
                table: "channel_accounts",
                type: "character varying(64)",
                maxLength: 64,
                nullable: true);

            migrationBuilder.CreateTable(
                name: "published_states",
                schema: "marketplaces",
                columns: table => new
                {
                    id = table.Column<Guid>(type: "uuid", nullable: false),
                    link_id = table.Column<Guid>(type: "uuid", nullable: false),
                    stock_target = table.Column<decimal>(type: "numeric(18,4)", precision: 18, scale: 4, nullable: true),
                    stock_published = table.Column<decimal>(type: "numeric(18,4)", precision: 18, scale: 4, nullable: true),
                    stock_published_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                    stock_status = table.Column<string>(type: "character varying(24)", maxLength: 24, nullable: false),
                    stock_skip_reason = table.Column<string>(type: "character varying(24)", maxLength: 24, nullable: true),
                    stock_calculated_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    sending_since = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_published_states", x => x.id);
                    table.CheckConstraint("ck_published_states_stock_target", "stock_target IS NULL OR stock_target >= 0");
                    table.ForeignKey(
                        name: "fk_published_states_listing_links_link_id",
                        column: x => x.link_id,
                        principalSchema: "marketplaces",
                        principalTable: "listing_links",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateTable(
                name: "safety_stock_overrides",
                schema: "marketplaces",
                columns: table => new
                {
                    id = table.Column<Guid>(type: "uuid", nullable: false),
                    account_id = table.Column<Guid>(type: "uuid", nullable: false),
                    product_id = table.Column<Guid>(type: "uuid", nullable: false),
                    units = table.Column<decimal>(type: "numeric(18,4)", precision: 18, scale: 4, nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_safety_stock_overrides", x => x.id);
                    table.CheckConstraint("ck_safety_stock_overrides_units", "units >= 0 AND units = trunc(units)");
                    table.ForeignKey(
                        name: "fk_safety_stock_overrides_channel_accounts_account_id",
                        column: x => x.account_id,
                        principalSchema: "marketplaces",
                        principalTable: "channel_accounts",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.AddCheckConstraint(
                name: "ck_channel_accounts_safety_stock_units",
                schema: "marketplaces",
                table: "channel_accounts",
                sql: "safety_stock_units >= 0 AND safety_stock_units = trunc(safety_stock_units)");

            migrationBuilder.CreateIndex(
                name: "ux_published_states_link",
                schema: "marketplaces",
                table: "published_states",
                column: "link_id",
                unique: true);

            migrationBuilder.CreateIndex(
                name: "ux_safety_stock_overrides_account_product",
                schema: "marketplaces",
                table: "safety_stock_overrides",
                columns: new[] { "account_id", "product_id" },
                unique: true);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "published_states",
                schema: "marketplaces");

            migrationBuilder.DropTable(
                name: "safety_stock_overrides",
                schema: "marketplaces");

            migrationBuilder.DropCheckConstraint(
                name: "ck_channel_accounts_safety_stock_units",
                schema: "marketplaces",
                table: "channel_accounts");

            migrationBuilder.DropColumn(
                name: "publish_stock",
                schema: "marketplaces",
                table: "listing_links");

            migrationBuilder.DropColumn(
                name: "publish_stock_off_reason",
                schema: "marketplaces",
                table: "listing_links");

            migrationBuilder.DropColumn(
                name: "other_system_updates_stock",
                schema: "marketplaces",
                table: "channel_accounts");

            migrationBuilder.DropColumn(
                name: "safety_stock_units",
                schema: "marketplaces",
                table: "channel_accounts");

            migrationBuilder.DropColumn(
                name: "stock_approval_requested_at",
                schema: "marketplaces",
                table: "channel_accounts");

            migrationBuilder.DropColumn(
                name: "stock_approval_requested_by",
                schema: "marketplaces",
                table: "channel_accounts");

            migrationBuilder.DropColumn(
                name: "stock_approval_zero_decision",
                schema: "marketplaces",
                table: "channel_accounts");

            migrationBuilder.DropColumn(
                name: "stock_approval_zero_key",
                schema: "marketplaces",
                table: "channel_accounts");
        }
    }
}
