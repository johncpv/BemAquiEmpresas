using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace BemAqui.Host.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class ChannelFeesMkt00l : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<DateOnly>(
                name: "expected_payout_date",
                schema: "marketplaces",
                table: "channel_orders",
                type: "date",
                nullable: true);

            migrationBuilder.AddColumn<decimal>(
                name: "fees_expected",
                schema: "marketplaces",
                table: "channel_orders",
                type: "numeric(18,2)",
                precision: 18,
                scale: 2,
                nullable: true);

            migrationBuilder.AddColumn<DateTimeOffset>(
                name: "fees_fetched_at",
                schema: "marketplaces",
                table: "channel_orders",
                type: "timestamp with time zone",
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "fees_state",
                schema: "marketplaces",
                table: "channel_orders",
                type: "character varying(16)",
                maxLength: 16,
                nullable: false,
                defaultValue: "NotInformed");

            migrationBuilder.AddColumn<decimal>(
                name: "gross_expected",
                schema: "marketplaces",
                table: "channel_orders",
                type: "numeric(18,2)",
                precision: 18,
                scale: 2,
                nullable: true);

            migrationBuilder.AddColumn<bool>(
                name: "payout_date_to_confirm",
                schema: "marketplaces",
                table: "channel_orders",
                type: "boolean",
                nullable: false,
                defaultValue: false);

            migrationBuilder.AddColumn<Guid>(
                name: "receivable_id",
                schema: "marketplaces",
                table: "channel_orders",
                type: "uuid",
                nullable: true);

            migrationBuilder.AddColumn<Guid>(
                name: "cost_center_id",
                schema: "marketplaces",
                table: "channel_accounts",
                type: "uuid",
                nullable: true);

            migrationBuilder.AddColumn<int>(
                name: "payout_days_after_delivery",
                schema: "marketplaces",
                table: "channel_accounts",
                type: "integer",
                nullable: true);

            migrationBuilder.CreateTable(
                name: "channel_fee_accounts",
                schema: "marketplaces",
                columns: table => new
                {
                    id = table.Column<Guid>(type: "uuid", nullable: false),
                    account_id = table.Column<Guid>(type: "uuid", nullable: false),
                    fee_kind = table.Column<string>(type: "character varying(24)", maxLength: 24, nullable: false),
                    ledger_account_id = table.Column<Guid>(type: "uuid", nullable: true),
                    confirmed = table.Column<bool>(type: "boolean", nullable: false),
                    confirmed_by = table.Column<Guid>(type: "uuid", nullable: true),
                    confirmed_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_channel_fee_accounts", x => x.id);
                    table.ForeignKey(
                        name: "fk_channel_fee_accounts_channel_accounts_account_id",
                        column: x => x.account_id,
                        principalSchema: "marketplaces",
                        principalTable: "channel_accounts",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateTable(
                name: "channel_order_fees",
                schema: "marketplaces",
                columns: table => new
                {
                    id = table.Column<Guid>(type: "uuid", nullable: false),
                    channel_order_id = table.Column<Guid>(type: "uuid", nullable: false),
                    kind = table.Column<string>(type: "character varying(24)", maxLength: 24, nullable: false),
                    amount = table.Column<decimal>(type: "numeric(18,2)", precision: 18, scale: 2, nullable: false),
                    direction = table.Column<string>(type: "character varying(16)", maxLength: 16, nullable: false),
                    stage = table.Column<string>(type: "character varying(16)", maxLength: 16, nullable: false),
                    source = table.Column<string>(type: "character varying(24)", maxLength: 24, nullable: false),
                    external_ref = table.Column<string>(type: "character varying(80)", maxLength: 80, nullable: true),
                    noted_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_channel_order_fees", x => x.id);
                    table.CheckConstraint("ck_channel_order_fees_amount", "amount >= 0");
                    table.ForeignKey(
                        name: "fk_channel_order_fees_channel_orders_channel_order_id",
                        column: x => x.channel_order_id,
                        principalSchema: "marketplaces",
                        principalTable: "channel_orders",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateIndex(
                name: "ux_receivables_marketplace_order",
                schema: "finance",
                table: "receivables",
                column: "origin_id",
                unique: true,
                filter: "origin = 'MarketplaceOrder'");

            migrationBuilder.CreateIndex(
                name: "ix_channel_orders_fees_to_confirm",
                schema: "marketplaces",
                table: "channel_orders",
                columns: new[] { "account_id", "fees_state" },
                filter: "fees_state <> 'Informed'");

            migrationBuilder.CreateIndex(
                name: "ux_channel_fee_accounts_kind",
                schema: "marketplaces",
                table: "channel_fee_accounts",
                columns: new[] { "account_id", "fee_kind" },
                unique: true);

            migrationBuilder.CreateIndex(
                name: "ux_channel_order_fees_kind",
                schema: "marketplaces",
                table: "channel_order_fees",
                columns: new[] { "channel_order_id", "kind", "stage", "external_ref" },
                unique: true)
                .Annotation("Npgsql:NullsDistinct", false);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "channel_fee_accounts",
                schema: "marketplaces");

            migrationBuilder.DropTable(
                name: "channel_order_fees",
                schema: "marketplaces");

            migrationBuilder.DropIndex(
                name: "ux_receivables_marketplace_order",
                schema: "finance",
                table: "receivables");

            migrationBuilder.DropIndex(
                name: "ix_channel_orders_fees_to_confirm",
                schema: "marketplaces",
                table: "channel_orders");

            migrationBuilder.DropColumn(
                name: "expected_payout_date",
                schema: "marketplaces",
                table: "channel_orders");

            migrationBuilder.DropColumn(
                name: "fees_expected",
                schema: "marketplaces",
                table: "channel_orders");

            migrationBuilder.DropColumn(
                name: "fees_fetched_at",
                schema: "marketplaces",
                table: "channel_orders");

            migrationBuilder.DropColumn(
                name: "fees_state",
                schema: "marketplaces",
                table: "channel_orders");

            migrationBuilder.DropColumn(
                name: "gross_expected",
                schema: "marketplaces",
                table: "channel_orders");

            migrationBuilder.DropColumn(
                name: "payout_date_to_confirm",
                schema: "marketplaces",
                table: "channel_orders");

            migrationBuilder.DropColumn(
                name: "receivable_id",
                schema: "marketplaces",
                table: "channel_orders");

            migrationBuilder.DropColumn(
                name: "cost_center_id",
                schema: "marketplaces",
                table: "channel_accounts");

            migrationBuilder.DropColumn(
                name: "payout_days_after_delivery",
                schema: "marketplaces",
                table: "channel_accounts");
        }
    }
}
